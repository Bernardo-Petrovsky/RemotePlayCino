using System.Net;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Threading.Channels;
using NAudio.CoreAudioApi;

namespace RemotePlay;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (NetworkPriority.IsHelper(args))
        {
            Environment.ExitCode = NetworkPriority.RunHelper(args);
            return;
        }
        ApplicationConfiguration.Initialize();
        bool checkPortable = args is ["--portable-check"];
        try
        {
            PortableFiles.Prepare();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Environment.ExitCode = 1;
            if (checkPortable) Console.Error.WriteLine(ex.Message);
            else MessageBox.Show("No se pudieron preparar los archivos de RemotePlayCino. " +
                "Guarda el EXE en una carpeta donde puedas escribir y vuelve a abrirlo.\n\n" + ex.Message,
                AppBrand.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        if (checkPortable) return;
        Application.Run(new RemotePlayForm());
    }
}

internal sealed partial class RemotePlayForm : Form
{
    private const int DefaultPort = 48123;
    private readonly ComboBox hostAddress = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 245 };
    private readonly NumericUpDown hostPort = PortField();
    private readonly TextBox hostCode = new() { ReadOnly = true, UseSystemPasswordChar = true };
    private readonly Button copy = new() { Text = "Copiar", AutoSize = true, Enabled = false };
    private readonly Button revealCode = new() { Text = "Mostrar", Enabled = false };
    private readonly Label copyFeedback = new() { AutoSize = true, Visible = false };
    private readonly Button hostButton = new() { Text = "Compartir pantalla", AutoSize = true };
    private readonly Label hostStatus = new() { Text = "Pantalla sin compartir", AutoSize = true };
    private readonly Label hostPad = new() { Text = "Sin mando remoto", AutoSize = true };
    private readonly TextBox clientAddress = new() { PlaceholderText = "IP del anfitrión", Width = 150 };
    private readonly TextBox clientName = new() { PlaceholderText = "Invitado", MaxLength = 32 };
    private readonly NumericUpDown clientPort = PortField();
    private readonly TextBox clientCode = new() { PlaceholderText = "Pega el código", UseSystemPasswordChar = true };
    private readonly Button clientButton = new() { Text = "Conectar", AutoSize = true };
    private readonly ComboBox clientPad = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 115, DropDownWidth = 480 };
    private readonly Label clientStatus = new() { Text = "Desconectado", AutoSize = true };
    private readonly Label padReadout = new() { AutoSize = true };
    private readonly Label hostVideo = new() { AutoSize = true };
    private readonly Label clientVideo = new() { AutoSize = true, Text = "Video sin señal" };
    private readonly CheckBox hostAudio = new() { Text = "Compartir audio con invitados" };
    private readonly CheckBox hostInput = new() { Text = "Permitir mouse y teclado del invitado" };
    private readonly Label hostExtras = new() { AutoSize = true };
    private readonly CheckBox clientAudio = new() { Text = "Escuchar el audio del anfitrión" };
    private readonly CheckBox clientInput = new() { Text = "Enviar mi mouse y teclado" };
    private readonly Label clientExtras = new() { AutoSize = true };
    private readonly ComboBox clientResolution = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 115 };
    private readonly ComboBox clientFps = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 115 };
    private readonly ComboBox clientDecoder = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 115 };
    private readonly ComboBox hostBandwidth = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 115 };
    private readonly ComboBox hostMaxFps = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 115 };
    private readonly ComboBox hostDisplay = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 115 };
    private readonly ComboBox hostAudioDevice = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 115 };
    private readonly NumericUpDown hostIdle = new() { Minimum = 0, Maximum = 240, Value = 0, Width = 80 };
    private readonly CheckBox hostLock = new() { Text = "Bloquear el equipo al desconectarse el invitado" };
    private readonly CheckBox hostApprove = new() { Text = "Pedir aprobación a cada invitado (no aplica a este mismo PC)", Checked = true };
    private readonly CheckBox hostLocal1440 = new() { Text = "Limitar 1440p a 60 FPS con 4 invitados en este PC" };
    private readonly List<string?> audioDeviceIds = [];
    private readonly ComboBox hostEncoder = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 115 };
    private readonly ComboBox hostCapture = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private Channel<byte[]>? inputQueue;
    private readonly VideoSurface video = new() { Dock = DockStyle.Fill };
    private readonly System.Windows.Forms.Timer updateUi = new() { Interval = 125 };
    private CancellationTokenSource? hostStop;
    private CancellationTokenSource? clientStop;
    private const int MaxReconnects = RecoveryPolicy.Limit;
    private int reconnectAttempts;
    private int initialRetries;
    private CancellationTokenSource? reconnectDelay;
    private bool reconnectPending => reconnectDelay is not null;
    private GuestResumeState resumeState = new();
    private Task hostTask = Task.CompletedTask;
    private Task clientTask = Task.CompletedTask;
    private VideoFrame? pendingFrame;
    private Action<VideoFrame, long>? decodedFrameObserver;

    // Explicitly enabled by the local diagnostic. Normal sessions do no timestamp or pixel inspection here.
    internal void ObserveFrameTiming(Action<VideoFrame, long>? decoded, Action<VideoFrame, long>? drawn)
    {
        Volatile.Write(ref decodedFrameObserver, decoded);
        video.DrawnObserver = drawn;
    }
    private readonly ClientAudioLevel clientAudioLevel = new();
    private int renderQueued;
    private int framesPresented;
    private string clientCodec = "";
    private sealed record NetworkSample(double Milliseconds, bool PadActive, long ReceivedAt);
    private NetworkSample? networkSample;
    private GuestPerformance? outboundPerformance;
    private GuestDevices hostDesktopPermissions;
    private bool liveDesktopPermissions;
    private readonly Stopwatch fpsInterval = Stopwatch.StartNew();
    private bool closing;
    private bool readyToClose;

    private readonly Action<HostNotice> playHostNotice;

    internal RemotePlayForm(string? preferencesPath = null, Action<HostNotice>? hostNotice = null)
    {
        playHostNotice = hostNotice ?? HostNotificationAudio.Play;
        settingsPath = preferencesPath ?? AppSettings.DefaultPath;
        string version = Application.ProductVersion;
        string displayVersion = version.Contains("+diagnostico.", StringComparison.Ordinal)
            ? version.Replace("+diagnostico.", " · prueba QUIC ", StringComparison.Ordinal)
            : version.Split('+')[0];
        Text = $"{AppBrand.Name} · {displayVersion}";
        AppBrand.ApplyIcon(this);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 11);
        ClientSize = new Size(1160, 710);
        MinimumSize = new Size(900, 540);
        StartPosition = FormStartPosition.CenterScreen;

        // Built in one pass: the tree is attached at the end of BuildLayout, so adding each control no longer re-lays out the window.
        SuspendLayout();
        BuildLayout();
        ResumeLayout(true);
        StartUpdateCheck();
        ConfigurePublicAddress();
        video.InputSink = packet => Volatile.Read(ref inputQueue)?.Writer.TryWrite(packet);

        clientResolution.Items.AddRange(Qualities.Resolutions.Select(item => (object)item.Name).ToArray());
        clientResolution.SelectedIndex = 1;
        clientFps.Items.AddRange(Qualities.FpsOptions.Select(item => (object)$"{item} FPS").ToArray());
        clientFps.SelectedIndex = Qualities.FpsOptions.Length - 1;
        clientDecoder.Items.AddRange(["Software", "Hardware (D3D11)", "Hardware (NVIDIA CUDA)", "Automático"]);
        clientDecoder.SelectedIndex = (int)VideoDecoder.Automatic;
        hostBandwidth.Items.AddRange(Qualities.BandwidthOptions.Select(item => (object)$"{item} Mbps").ToArray());
        hostBandwidth.SelectedIndex = 3;
        hostMaxFps.Items.AddRange(Qualities.FpsOptions.Select(item => (object)$"{item} FPS").ToArray());
        hostMaxFps.SelectedIndex = Qualities.FpsOptions.Length - 1;
        hostEncoder.Items.AddRange(["Automático", "NVIDIA NVENC", "CPU (x264)", "AMD AMF"]);
        hostEncoder.SelectedIndex = 0;
        hostCapture.Items.AddRange(["Automática", "Windows Graphics Capture (gfxcapture)", "Desktop Duplication (ddagrab)"]);
        hostCapture.SelectedIndex = 0;
        FillDisplayAndAudioLists();
        InitializeAudioSelection();
        hostButton.Click += (_, _) =>
        {
            if (hostStop is not null)
                hostStop.Cancel();
            else
                hostTask = StartHostAsync();
        };
        clientButton.Click += async (_, _) =>
        {
            if (reconnectPending)
            {
                CancelReconnect();
                CloseViewer();
            }
            else if (clientStop is { } stop)
            {
                reconnectAttempts = MaxReconnects;
                await StopClientAsync(stop);
            }
            else
            {
                reconnectAttempts = initialRetries = 0;
                resumeState = new GuestResumeState();
                clientTask = StartClientAsync();
            }
        };
        copy.Click += (_, _) => CopyAccessCode();
        clientInput.CheckedChanged += (_, _) => RefreshDesktopInput();
        revealCode.Click += (_, _) =>
        {
            hostCode.UseSystemPasswordChar = !hostCode.UseSystemPasswordChar;
            revealCode.Text = hostCode.UseSystemPasswordChar ? "Mostrar" : "Ocultar";
        };
        hostAddress.DropDown += (_, _) =>
        {
            if (hostStop is null)
                RefreshAddresses();
        };
        RefreshAddresses();
        AppSettings? settings = AppSettings.Load(settingsPath);
        if (settings is not null)
            RestoreSettings(settings);
        InitializeControllers(settings);
        ConfigurePriorities();
        InitializeLiveSettings();
        InitializeClientSettings();
        WatchNetwork();
        updateUi.Tick += (_, _) => RefreshStatus();
        updateUi.Start();
    }

    private void FillDisplayAndAudioLists()
    {
        Screen[] screens = VideoFeed.ScreenList();
        for (int index = 0; index < screens.Length; index++)
        {
            displayIds.Add(screens[index].DeviceName);
            hostDisplay.Items.Add($"Pantalla {index + 1}{(screens[index].Primary ? " (principal)" : "")} · " +
                $"{screens[index].Bounds.Width}×{screens[index].Bounds.Height}");
        }
        if (screens.Length > 0)
            hostDisplay.SelectedIndex = 0;

        hostAudioDevice.Items.Add("Predeterminado del sistema");
        audioDeviceIds.Add(null);
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (MMDevice device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                using (device)
                {
                    hostAudioDevice.Items.Add(device.FriendlyName);
                    audioDeviceIds.Add(device.ID);
                }
            }
        }
        catch (COMException ex) { Trace.Note($"No se pudieron enumerar las salidas de audio: {ex.Message}"); }
        hostAudioDevice.SelectedIndex = 0;
    }

    private static NumericUpDown PortField() =>
        new() { Minimum = 1, Maximum = 65535, Value = DefaultPort, Width = 80 };

    private void RefreshAddresses()
    {
        var previous = (hostAddress.SelectedItem as BindAddress)?.Address;
        var addresses = NetworkInterface.GetAllNetworkInterfaces()
            .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up)
            .Select(adapter => (adapter.Name, Properties: adapter.GetIPProperties()))
            .OrderByDescending(adapter => adapter.Properties.GatewayAddresses
                .Any(gateway => gateway.Address.AddressFamily == AddressFamily.InterNetwork))
            .SelectMany(adapter => adapter.Properties.UnicastAddresses
                .Where(address => address.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !IPAddress.IsLoopback(address.Address))
                .Select(address => new BindAddress(address.Address, adapter.Name)))
            .DistinctBy(entry => entry.Address)
            .Append(new BindAddress(IPAddress.Loopback, "Este equipo"))
            .ToArray();
        hostAddress.Items.Clear();
        hostAddress.Items.AddRange(addresses);
        hostAddress.SelectedIndex = Math.Max(0, Array.FindIndex(addresses, item => item.Address.Equals(previous)));
    }

    private sealed record BindAddress(IPAddress Address, string Adapter)
    {
        public override string ToString() => $"{Address} · {Adapter}";
    }

    private void CopyAccessCode()
    {
        try
        {
            Clipboard.SetDataObject(hostCode.Text, copy: true, retryTimes: 5, retryDelay: 60);
            copyFeedback.Text = "Código copiado";
        }
        catch (ExternalException)
        {
            copyFeedback.Text = "Portapapeles ocupado. Reintenta o pulsa Mostrar.";
        }
        copyFeedback.Visible = true;
    }

    private void CopyHostAddress()
    {
        if (hostAddress.SelectedItem is not BindAddress bind)
            return;
        try
        {
            Clipboard.SetDataObject(bind.Address.ToString(), copy: true, retryTimes: 5, retryDelay: 60);
            copyFeedback.Text = bind.Address.Equals(IPAddress.Loopback) ? "Copiada · solo este equipo" : "IP local copiada · para otra red usa Copiar Internet";
        }
        catch (ExternalException) { copyFeedback.Text = "Portapapeles ocupado. Reintenta."; }
        copyFeedback.Visible = true;
    }

    private async Task StartHostAsync()
    {
        if (hostAddress.SelectedItem is not BindAddress bind)
            return;
        int port = (int)hostPort.Value;
        if (RemoteSession.IsReservedPort(port))
        {
            hostStatus.Text = RemoteSession.ReservedPortMessage;
            return;
        }
        if (!ValidateAudioSelection()) return;
        using var stop = new CancellationTokenSource();
        hostStop = stop;
        hostMousePriority = new HostMousePriority();
        UpdateLocalPriority();
        liveHostSettings = new LiveHostSettings(ReadHostOptions());
        HostOptions options = liveHostSettings.Current.Options;
        Func<string, string, CancellationToken, Task<bool>> approve = AskApprovalAsync;
        hostAddress.Enabled = false;
        hostPort.ReadOnly = true;
        hostPort.Increment = 0;
        RefreshAudioControls();
        hostButton.Text = "Dejar de compartir";
        sharedAddress = bind.Address;
        var incoming = incomingAttempts = new IncomingAttempts();
        RefreshAddressWarning();
        hostStatus.Text = "Preparando sesión…";
        try
        {
            using var mouseMonitor = new HostMouseMonitor(hostMousePriority, point =>
                clientStop is not null && video.Visible && clientInput.Checked &&
                video.IsHandleCreated && video.RectangleToScreen(video.ClientRectangle).Contains(point));
            using var cert = await Task.Run(RemoteSession.CreateCertificate, stop.Token);
            AccessCode code = AccessCode.Create(cert);
            hostCode.Text = code.ToString();
            copy.Enabled = revealCode.Enabled = true;
            await Task.Run(() => RemoteSession.HostAsync(bind.Address, port, cert, code,
                status => Post(() => hostStatus.Text = status), status => Post(() => hostPad.Text = status),
                stop.Token, status => Post(() => hostVideo.Text = status), options,
                text => Post(() => hostExtras.Text = text), (guest, connected) => Post(() =>
                {
                    if (ReferenceEquals(hostStop, stop))
                        SetGuest(guest, connected);
                }), approve, incoming), stop.Token);
        }
        catch (Exception) when (stop.IsCancellationRequested)
        {
            hostStatus.Text = "Pantalla sin compartir";
        }
        catch (Exception ex)
        {
            hostStatus.Text = ex.Message;
        }
        finally
        {
            hostStop = null;
            sharedAddress = null;
            hostMousePriority = null;
            liveHostSettings = null;
            applyHostChanges.Enabled = false;
            liveSettingsStatus.Text = "Durante una sesión puedes editar estos ajustes y aplicarlos sin cambiar el código.";
            UpdateLocalPriority();
            ClearGuests();
            hostCode.Clear();
            copy.Enabled = revealCode.Enabled = false;
            hostCode.UseSystemPasswordChar = true;
            revealCode.Text = "Mostrar";
            copyFeedback.Visible = false;
            hostAddress.Enabled = hostPort.Enabled = hostAudio.Enabled = hostInput.Enabled = true;
            hostPort.ReadOnly = false;
            hostPort.Increment = 1;
            hostBandwidth.Enabled = hostMaxFps.Enabled = hostEncoder.Enabled = true;
            hostDisplay.Enabled = hostAudioDevice.Enabled = hostIdle.Enabled = hostLock.Enabled = hostLocal1440.Enabled = hostApprove.Enabled = true;
            RefreshAudioControls();
            hostButton.Text = "Compartir pantalla";
            hostPad.Text = "Sin mando remoto";
            hostVideo.Text = "";
            hostExtras.Text = "";
            RefreshAddresses();
            RefreshAddressWarning();
        }
    }

    private async Task StartClientAsync(bool automatic = false)
    {
        if (clientStop is not null)
            return;
        int port = (int)clientPort.Value;
        if (RemoteSession.IsReservedPort(port))
        {
            clientStatus.Text = RemoteSession.ReservedPortMessage;
            return;
        }
        string target = clientAddress.Text.Trim();
        IPAddress.TryParse(target, out var address);
        if (target.Length is 0 or > 253 ||
            (address is not null && address.AddressFamily != AddressFamily.InterNetwork))
        {
            clientStatus.Text = "Ingresa la IPv4 o el nombre del anfitrión";
            return;
        }
        AccessCode code;
        try { code = AccessCode.Parse(clientCode.Text); }
        catch (FormatException)
        {
            clientStatus.Text = "Código de acceso inválido";
            return;
        }

        using var stop = new CancellationTokenSource();
        clientStop = stop;
        var input = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(512)
            { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
        var options = new ClientOptions(clientAudio.Checked, input,
            Qualities.Encode(clientResolution.SelectedIndex, clientFps.SelectedIndex), (VideoDecoder)clientDecoder.SelectedIndex,
            (milliseconds, padActive, devices) =>
            {
                Volatile.Write(ref networkSample,
                    double.IsFinite(milliseconds) ? new NetworkSample(milliseconds, padActive, Stopwatch.GetTimestamp()) : null);
                Post(() =>
                {
                    if (!ReferenceEquals(clientStop, stop))
                        return;
                    if (devices is { } granted)
                    {
                        liveDesktopPermissions = true;
                        hostDesktopPermissions = granted;
                        clientInput.Enabled = !closing;
                    }
                    else if (liveDesktopPermissions)
                        hostDesktopPermissions = GuestDevices.None;
                    RefreshDesktopInput();
                });
            },
            allowed => Post(() =>
            {
                if (ReferenceEquals(clientStop, stop))
                    video.CaptureInput = allowed;
            }), GuestSession.CleanName(clientName.Text), clientInput.Checked, () => Volatile.Read(ref outboundPerformance),
            Path.Combine(AppStorage.ProfileDirectory, "DiagnosticoQUIC"),
            PollMotion: () => controllers?.PollMotion(), Rumble: (left, right) => controllers?.Rumble(left, right), Resume: resumeState, AudioLevel: clientAudioLevel,
            PollIdentity: () => controllers?.PollIdentity());
        Volatile.Write(ref inputQueue, input);
        bool lostConnection = automatic;
        bool retry = false;
        long connectedAt = 0;
        bool firstTry = false;
        Exception? failure = null;
        int stageReached = (int)ConnectionStage.Connecting;
        DateTime startedUtc = DateTime.UtcNow;
        long startedAt = Environment.TickCount64;
        // Ends only this connection, so the session comes back by itself. The Disconnect button cancels stop instead.
        using var link = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        clientLink = link;
        var recovery = new RecoveryPolicy();
        video.CaptureInput = false;
        activeClientProfile = ReadClientProfile();
        clientConnected = false;
        SetClientConnectionFields(readOnly: true);
        clientInput.Enabled = false;
        MarkClientChanges();
        clientButton.Text = "Desconectar";
        clientStatus.Text = VideoFeed.HasFFmpeg ? "Conectando…" : "Conectando… (falta la carpeta ffmpeg)";
        video.SetPlaceholder("Conectando…");
        try
        {
            if (address is null)
            {
                clientStatus.Text = "Buscando el anfitrión…";
                address = (await Dns.GetHostAddressesAsync(target, stop.Token))
                    .FirstOrDefault(found => found.AddressFamily == AddressFamily.InterNetwork);
                if (address is null)
                    throw new IOException("El anfitrión no tiene una dirección IPv4.");
            }
            clientRoute = RouteTo(address, port);
            await Task.Run(() => RemoteSession.ConnectAsync(address, port, code,
                () => Post(() =>
                {
                    if (!ReferenceEquals(clientStop, stop)) return;
                    clientConnected = true;
                    exportClientDiagnostics.Visible = clientExportStatus.Visible = false;
                    if (connectedAt == 0)
                    {
                        connectedAt = Environment.TickCount64;
                        ConnectionLog.Note(automatic ? "Cliente · conexión recuperada; visor abierto." : "Cliente · sesión conectada.");
                    }
                    MarkClientChanges();
                    clientStatus.Text = "Conectado";
                    OpenViewer();
                }),
                frame =>
                {
                    recovery.Frame(Environment.TickCount64);
                    QueueFrame(frame);
                }, () => controllers?.Poll(), link.Token,
                codec => Post(() => clientCodec = codec), options,
                text => Post(() => clientExtras.Text = text),
                stage =>
                {
                    Volatile.Write(ref stageReached, (int)stage);
                    Post(() =>
                    {
                        if (!ReferenceEquals(clientStop, stop) || stage == ConnectionStage.Streaming)
                            return;
                        clientStatus.Text = stage switch
                        {
                            ConnectionStage.Connecting => "Contactando con el anfitrión por UDP…",
                            ConnectionStage.SendingRequest => "Enviando solicitud de acceso…",
                            ConnectionStage.AwaitingApproval => "Esperando que el anfitrión pulse Admitir (30 segundos)…",
                            _ => "Acceso autorizado. Esperando video…"
                        };
                    });
                }), link.Token);
            lostConnection |= clientConnected;
            clientStatus.Text = stop.IsCancellationRequested ? "Desconectado" : "Terminó el video del anfitrión";
        }
        catch (Exception) when (stop.IsCancellationRequested)
        {
            clientStatus.Text = "Desconectado";
        }
        catch (Exception ex) when (ex is AuthenticationException or GuestAccessRejectedException)
        {
            // The host answered no. Trying again by itself would only insist.
            failure = ex;
            lostConnection = false;
            clientStatus.Text = ConnectionHealth.Message(ex, (ConnectionStage)Volatile.Read(ref stageReached), port);
        }
        catch (Exception ex)
        {
            failure = ex;
            ConnectionLog.Note(RecoveryPolicy.Describe(ex, connectedAt == 0 ? 0 : Environment.TickCount64 - connectedAt));
            clientStatus.Text = ConnectionHealth.Message(ex, (ConnectionStage)Volatile.Read(ref stageReached), port, address);
            lostConnection |= clientConnected;
        }
        finally
        {
            if (recovery.Stable)
                reconnectAttempts = 0;
            var lastStage = (ConnectionStage)Volatile.Read(ref stageReached);
            string result = stop.IsCancellationRequested ? "desconectada" : link.IsCancellationRequested ? "cambio_de_red"
                : failure is null ? "finalizada" : ConnectionHealth.Category(failure);
            connectionHistory.Add(startedUtc, automatic, lastStage, result, Environment.TickCount64 - startedAt, failure);
            exportDiagnostics.Enabled = true;
            exportClientDiagnostics.Visible = !stop.IsCancellationRequested && failure is not null;
            clientExportStatus.Visible = false;
            retry = RecoveryPolicy.CanRetry(lostConnection, stop.IsCancellationRequested, closing, reconnectAttempts);
            firstTry = !retry && !lostConnection && failure is not null && !stop.IsCancellationRequested && !closing &&
                ConnectionHealth.RetryInitial(failure, lastStage, initialRetries);
            if (lostConnection && !retry && !closing && !stop.IsCancellationRequested)
            {
                clientStatus.Text = "No se pudo recuperar la conexión. Pulsa Conectar para volver a intentarlo.";
                ConnectionLog.Note("Cliente · se agotaron los reintentos de conexión.");
            }
            retry |= firstTry;
            clientStop = null;
            clientLink = null;
            clientRoute = null;
            clientConnected = false;
            liveDesktopPermissions = false;
            hostDesktopPermissions = GuestDevices.None;
            if (!retry) CloseViewer();
            Interlocked.Exchange(ref pendingFrame, null)?.Dispose();
            video.SetFrame(null);
            video.SetPlaceholder(retry && !firstTry ? "Conexión interrumpida. Reconectando…" : "Conecta con el anfitrión para ver su pantalla");
            clientCodec = "";
            Volatile.Write(ref networkSample, null);
            Volatile.Write(ref outboundPerformance, null);
            framesPresented = 0;
            clientVideo.Text = "Video sin señal";
            video.CaptureInput = false;
            Volatile.Write(ref inputQueue, null);
            input.Writer.TryComplete();
            SetClientConnectionFields(readOnly: false);
            clientAudio.Enabled = clientInput.Enabled = true;
            clientResolution.Enabled = clientFps.Enabled = clientDecoder.Enabled = true;
            clientExtras.Text = "";
            clientButton.Text = "Conectar";
            MarkClientChanges();
        }

        if (!retry) return;
        using var delay = new CancellationTokenSource();
        reconnectDelay = delay;
        int attempt = firstTry ? ++initialRetries : ++reconnectAttempts;
        string message = firstTry
            ? $"El anfitrión no responde. Nuevo intento ({attempt}/{ConnectionHealth.InitialRetries})…"
            : $"Conexión perdida. Reconectando ({attempt}/{MaxReconnects})…";
        ConnectionLog.Note($"Cliente · {message}");
        clientButton.Text = "Cancelar";
        clientStatus.Text = message;
        viewer?.SetStatus(message, GuestDevices.None, false);
        SetClientConnectionFields(readOnly: true);
        try
        {
            await WaitToReconnectAsync(RecoveryPolicy.Delay(attempt), delay.Token);
            if (!closing && ReferenceEquals(reconnectDelay, delay))
            {
                reconnectDelay = null;
                clientTask = StartClientAsync(automatic: !firstTry);
            }
        }
        catch (OperationCanceledException) when (delay.IsCancellationRequested) { /* The guest stopped reconnecting. */ }
    }

    private void CancelReconnect()
    {
        var pending = reconnectDelay;
        reconnectDelay = null;
        pending?.Cancel();
        SetClientConnectionFields(readOnly: false);
        clientStatus.Text = "Desconectado";
        clientButton.Text = "Conectar";
    }

    private void RefreshDesktopInput()
    {
        if (!liveDesktopPermissions)
            return;
        if (!clientInput.Checked && video.CaptureInput)
            Volatile.Read(ref inputQueue)?.Writer.TryWrite(InputFeed.Packet(InputFeed.ReleaseAll));
        video.DesktopDevices = clientInput.Checked ? hostDesktopPermissions : GuestDevices.None;
    }

    private async Task StopClientAsync(CancellationTokenSource stop)
    {
        if (stop.IsCancellationRequested)
            return;
        clientStatus.Text = "Desconectando…";
        try { await stop.CancelAsync(); }
        catch (AggregateException ex) { Trace.Note($"Error al desconectar el cliente: {ex.Message}"); }
    }

    // Asks the host owner to admit or deny a guest who already knows the access code.
    private async Task<bool> AskApprovalAsync(string name, string endpoint, CancellationToken token)
    {
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = token.Register(() => result.TrySetResult(false));
        Form? dialog = null;
        try
        {
            Post(() =>
            {
                if (result.Task.IsCompleted || closing || IsDisposed)
                {
                    result.TrySetResult(false);
                    return;
                }
                dialog = CreateApprovalDialog(name, endpoint);
                dialog.FormClosed += (_, _) => result.TrySetResult(dialog.DialogResult == DialogResult.Yes);
                bool needsAttention = WindowState == FormWindowState.Minimized || !ContainsFocus;
                dialog.Show(this);
                if (needsAttention) FlashApprovalRequest();
                playHostNotice(HostNotice.JoinRequest);
            });
            return await result.Task && !token.IsCancellationRequested;
        }
        finally
        {
            Post(() =>
            {
                if (dialog is not null && !dialog.IsDisposed)
                    dialog.Close();
            });
        }
    }

    private void Post(Action update)
    {
        if (IsHandleCreated && !IsDisposed)
            BeginInvoke(update);
    }

    private void QueueFrame(VideoFrame frame)
    {
        if (Volatile.Read(ref decodedFrameObserver) is { } observer)
            observer(frame, Stopwatch.GetTimestamp());
        if (Interlocked.Exchange(ref pendingFrame, frame) is { } replaced)
        {
            PerformanceMetrics.ViewerDrop();
            replaced.Dispose();
            if (Trace.Enabled) Trace.Log("client_frame_dropped", 1);
        }
        ScheduleFrame();
    }

    // WinForms drains BeginInvoke callbacks in one dispatch. Give each frame a
    // separate message so painting cannot keep later callbacks in that queue.
    private const int PresentFrameMessage = 0x8015;
    private IntPtr frameWindow;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Volatile.Write(ref frameWindow, Handle);
        if (Volatile.Read(ref pendingFrame) is not null)
            ScheduleFrame();
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        Volatile.Write(ref frameWindow, IntPtr.Zero);
        Volatile.Write(ref renderQueued, 0);
        base.OnHandleDestroyed(e);
    }

    private static void SetText(Control control, string text)
    {
        if (!string.Equals(control.Text, text, StringComparison.Ordinal))
            control.Text = text;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == PresentFrameMessage)
            PresentLatestFrame();
        else
            base.WndProc(ref m);
    }

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostWindowMessage(IntPtr window, int message, IntPtr data, IntPtr extra);

    private void ScheduleFrame()
    {
        IntPtr handle = Volatile.Read(ref frameWindow);
        if (handle == IntPtr.Zero || Interlocked.Exchange(ref renderQueued, 1) != 0)
            return;
        if (!PostWindowMessage(handle, PresentFrameMessage, IntPtr.Zero, IntPtr.Zero))
            Volatile.Write(ref renderQueued, 0);
    }

    private void PresentLatestFrame()
    {
        if (Interlocked.Exchange(ref pendingFrame, null) is { } next)
        {
            video.SetFrame(next);
            video.Update();
        }
        Volatile.Write(ref renderQueued, 0);
        if (Volatile.Read(ref pendingFrame) is not null)
            ScheduleFrame();
    }

    private void RefreshStatus()
    {
        // Labels change only when their text does: each change re-measures the card that holds them.
        SetText(mousePriorityStatus, hostMousePriority?.Active == true
            ? "Tu mouse está al mando. El mouse de los invitados queda en pausa hasta un segundo después de soltarlo."
            : "Tu mouse tiene prioridad. Los invitados pueden moverlo mientras tú no lo uses.");
        UpdateActionBar();
        if (fpsInterval.Elapsed.TotalSeconds >= 1)
        {
            NetworkSample? sample = Volatile.Read(ref networkSample);
            if (sample is not null && Stopwatch.GetElapsedTime(sample.ReceivedAt) > TimeSpan.FromSeconds(3))
                sample = null;
            RefreshPerformance((int)fpsInterval.ElapsedMilliseconds, video.FrameSize, sample?.Milliseconds);
            RefreshGuestPerformance();
            double displayedFps = framesPresented / fpsInterval.Elapsed.TotalSeconds;
            if (clientConnected)
                Volatile.Write(ref outboundPerformance, new GuestPerformance(displayedFps, sample?.Milliseconds, Stopwatch.GetTimestamp()));
            if (video.FrameSize is { } size)
            {
                string videoLine = $"{clientCodec}  ·  {size.Width} × {size.Height}  ·  {displayedFps:0} FPS";
                if (sample is not null)
                    videoLine += $"  ·  Red {sample.Milliseconds:0.0} ms";
                if (clientCodec == "JPEG" && !VideoFeed.HasFFmpeg)
                    videoLine += "  ·  Falta la carpeta ffmpeg junto al programa";
                SetText(clientVideo, videoLine);
                bool? padActive = clientPad.SelectedIndex == 0 ? false : sample?.PadActive;
                viewer?.SetStatus(clientVideo.Text, video.DesktopDevices, padActive);
            }
            framesPresented = 0;
            fpsInterval.Restart();
        }
        RefreshControllerReadout();
    }

    protected override async void OnFormClosing(FormClosingEventArgs e)
    {
        if (!readyToClose && (controllers is not null || !hostTask.IsCompleted || !clientTask.IsCompleted || !clientApplyTask.IsCompleted || !networkPriorityTask.IsCompleted))
        {
            e.Cancel = true;
            if (!closing)
            {
                closing = true;
                using Form notice = ShowClosingNotice();
                Enabled = false;
                await Task.Yield();
                if (reconnectDelay is { } delay) await delay.CancelAsync();
                Task stopHost = hostStop?.CancelAsync() ?? Task.CompletedTask;
                Task stopClient = clientStop?.CancelAsync() ?? Task.CompletedTask;
                Task stopControllers = controllers?.StopAsync() ?? Task.CompletedTask;
                await Task.WhenAll(stopHost, stopClient, stopControllers, hostTask, clientTask, clientApplyTask, networkPriorityTask)
                    .ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
                readyToClose = true;
                notice.Close();
                Close();
            }
            return;
        }
        updateUi.Dispose();
        Interlocked.Exchange(ref pendingFrame, null)?.Dispose();
        base.OnFormClosing(e);
    }
}
