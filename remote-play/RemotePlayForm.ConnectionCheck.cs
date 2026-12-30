using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace RemotePlay;

internal sealed partial class RemotePlayForm
{
    private static readonly TimeSpan NetworkWait = TimeSpan.FromSeconds(90);
    private readonly Label addressWarning = new() { AutoSize = true, Visible = false };
    private readonly Button checkConnection = new() { Text = "Comprobar conexión", Width = 190 };
    private readonly Label checkResult = new() { AutoSize = true, Visible = false };
    private string? savedHostAddress;
    private IPAddress? sharedAddress;
    private IncomingAttempts? incomingAttempts;
    private IPAddress? clientRoute;
    private CancellationTokenSource? clientLink;
    private TaskCompletionSource networkChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private Control BuildConnectionCheckCard()
    {
        TableLayoutPanel card = HostCard();
        card.Controls.Add(Heading("Comprobar conexión"));
        card.Controls.Add(Note("Revisa este PC, el firewall de Windows y el destino del puerto en tu router. Solo lee: no cambia nada.", card));
        StyleButton(checkConnection);
        checkConnection.Margin = Padding.Empty;
        checkConnection.Click += async (_, _) => await CheckConnectionAsync();
        card.Controls.Add(checkConnection);
        card.Controls.Add(StatusLine(checkResult, card, TextColor));
        checkResult.Margin = new Padding(0, 12, 0, 0);
        return card;
    }

    private void WatchNetwork()
    {
        NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
        Disposed += (_, _) => NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        hostAddress.SelectedIndexChanged += (_, _) => RefreshAddressWarning();
        hostPort.ValueChanged += (_, _) => RefreshAddressWarning();
        RefreshAddressWarning();
    }

    // Raised on a system thread.
    private void OnNetworkAddressChanged(object? sender, EventArgs e)
    {
        try { Post(async () => await NetworkAddressChangedAsync()); }
        catch (InvalidOperationException) { /* The window closed at the same time. */ }
    }

    private async Task NetworkAddressChangedAsync()
    {
        if (closing || IsDisposed) return;
        if (hostStop is null && !hostAddress.DroppedDown) RefreshAddresses();
        RefreshAddressWarning();
        Interlocked.Exchange(ref networkChanged, new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
        await Task.WhenAll(RefreshPublicAddressAsync(), RenewLostRouteAsync());
    }

    // If the address this guest was using is gone, its connection cannot recover: open another one now instead of
    // waiting for QUIC to give up. A network that blinks and returns with the same address keeps the session.
    private async Task RenewLostRouteAsync()
    {
        if (!clientConnected || clientLink is not { } link || clientRoute is not { } route || LocalAddresses().Contains(route)) return;
        await Task.Delay(3000);
        if (closing || !ReferenceEquals(clientLink, link) || LocalAddresses().Contains(route)) return;
        ConnectionLog.Note("Cliente · cambió la red de este PC; se abre otra conexión.");
        await link.CancelAsync();
    }

    private void RefreshAddressWarning()
    {
        if (hostAddress.SelectedItem is not BindAddress selected) return;
        IPAddress[] present = LocalAddresses();
        bool listening = sharedAddress is not { } shared || IPAddress.IsLoopback(shared) || present.Contains(shared);
        // During a session the list still shows the address that disappeared.
        IPAddress current = listening ? selected.Address : present.FirstOrDefault() ?? selected.Address;
        // Choosing another adapter on purpose is not a change of address.
        string? missing = IPAddress.TryParse(savedHostAddress, out var saved) && !present.Contains(saved) ? savedHostAddress : null;
        string text = NetworkCheck.AddressWarning(missing, current, (int)hostPort.Value, listening);
        SetText(addressWarning, text);
        addressWarning.Visible = text.Length > 0;
    }

    // Adapters with a gateway first, as in the address list.
    private static IPAddress[] LocalAddresses() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up)
        .Select(adapter => adapter.GetIPProperties())
        .OrderByDescending(properties => properties.GatewayAddresses.Any(gateway => gateway.Address.AddressFamily == AddressFamily.InterNetwork))
        .SelectMany(properties => properties.UnicastAddresses.Select(entry => entry.Address))
        .Where(address => address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address))
        .ToArray();

    // Asks Windows which local address leads to the host. Connecting a UDP socket sends nothing.
    private static IPAddress? RouteTo(IPAddress host, int port)
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect(host, port);
            return (socket.LocalEndPoint as IPEndPoint)?.Address is { } local && !IPAddress.IsLoopback(local) ? local : null;
        }
        catch (SocketException) { return null; }
    }

    private async Task CheckConnectionAsync()
    {
        if (hostAddress.SelectedItem is not BindAddress selected) return;
        checkConnection.Enabled = false;
        checkResult.Visible = true;
        SetText(checkResult, "Comprobando este PC y el router…");
        IPAddress local = selected.Address;
        int port = (int)hostPort.Value;
        try
        {
            CancellationToken stop = publicAddressStop.Token;
            Task<RouterReading?> router = IPAddress.IsLoopback(local) ? Task.FromResult<RouterReading?>(null)
                : Task.Run(() => RouterProbe.ReadAsync(local, port, stop), stop);
            Task<FirewallVerdict> firewall = Task.Run(() => FirewallProbe.Read(Environment.ProcessPath ?? "", port), stop);
            await Task.WhenAll(router, firewall, RefreshPublicAddressAsync());
            if (closing || IsDisposed) return;
            _ = IPAddress.TryParse(detectedPublicAddress, out var found);
            bool open = IPGlobalProperties.GetIPGlobalProperties().GetActiveUdpListeners().Any(entry => entry.Port == port);
            CheckLine[] lines = NetworkCheck.Evaluate(new(local, port, hostStop is not null, open, await firewall, await router,
                found, incomingAttempts?.Current ?? default));
            connectionHistory.LastCheck = lines;
            exportDiagnostics.Enabled = true;
            // What needs action goes first.
            SetText(checkResult, string.Join(Environment.NewLine, lines.OrderByDescending(line => line.Level)));
        }
        catch (Exception ex) when (ex is OperationCanceledException or NetworkInformationException or SocketException)
        {
            if (!closing && !IsDisposed) SetText(checkResult, "No se pudo completar la comprobación. Vuelve a intentarlo.");
        }
        finally
        {
            if (!closing && !IsDisposed) checkConnection.Enabled = true;
        }
    }

    // Without any network an attempt can only fail, so it waits for the network instead of spending the retries.
    private async Task WaitToReconnectAsync(TimeSpan delay, CancellationToken stop)
    {
        Task changed = Volatile.Read(ref networkChanged).Task;
        await Task.WhenAny(Task.Delay(delay, stop), changed);
        stop.ThrowIfCancellationRequested();
        long started = Environment.TickCount64;
        while (!NetworkInterface.GetIsNetworkAvailable() && Environment.TickCount64 - started < NetworkWait.TotalMilliseconds)
        {
            clientStatus.Text = "Este PC no tiene red. Se reconectará en cuanto vuelva.";
            await Task.WhenAny(Task.Delay(1000, stop), Volatile.Read(ref networkChanged).Task);
            stop.ThrowIfCancellationRequested();
        }
    }
}
