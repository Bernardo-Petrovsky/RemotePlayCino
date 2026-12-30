using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace RemotePlay;

/// <summary>
/// Asks the router over UPnP where it sends a UDP port. Read-only: it never creates or removes a rule.
/// Everything received is untrusted, so only the default gateway is heard and followed.
/// </summary>
internal static class RouterProbe
{
    private const int MaxResponse = 256 * 1024;

    internal static async Task<RouterReading?> ReadAsync(IPAddress local, int port, CancellationToken stop)
    {
        IPAddress[] gateways = Gateways(local);
        if (gateways.Length == 0) return null;
        try
        {
            if (await FindAsync(local, gateways, stop).ConfigureAwait(false) is not { } location) return null;
            using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false };
            return await QueryAsync(location, port, handler, stop).ConfigureAwait(false);
        }
        catch (Exception ex) when (!stop.IsCancellationRequested &&
            ex is SocketException or HttpRequestException or IOException or XmlException or OperationCanceledException)
        { return null; }
    }

    private static IPAddress[] Gateways(IPAddress local) => NetworkInterface.GetAllNetworkInterfaces()
        .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up)
        .Select(adapter => adapter.GetIPProperties())
        .Where(properties => properties.UnicastAddresses.Any(entry => entry.Address.Equals(local)))
        .SelectMany(properties => properties.GatewayAddresses.Select(entry => entry.Address))
        .Where(address => address.AddressFamily == AddressFamily.InterNetwork && !address.Equals(IPAddress.Any))
        .Distinct().ToArray();

    private static async Task<Uri?> FindAsync(IPAddress local, IPAddress[] gateways, CancellationToken stop)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(local, 0));
        foreach (string type in new[] { "InternetGatewayDevice:1", "InternetGatewayDevice:2" })
        {
            byte[] search = Encoding.ASCII.GetBytes("M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\n" +
                $"MX: 2\r\nST: urn:schemas-upnp-org:device:{type}\r\n\r\n");
            foreach (IPAddress target in gateways.Prepend(IPAddress.Parse("239.255.255.250")))
                await socket.SendToAsync(search, SocketFlags.None, new IPEndPoint(target, 1900), stop).ConfigureAwait(false);
        }
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(4));
        var buffer = new byte[4096];
        while (true)
        {
            SocketReceiveFromResult received;
            try { received = await socket.ReceiveFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), limit.Token).ConfigureAwait(false); }
            // Windows reports a closed unicast port, or an oversized reply, on the next receive.
            catch (SocketException ex) when (ex.SocketErrorCode is SocketError.ConnectionReset or SocketError.MessageSize) { continue; }
            if (received.RemoteEndPoint is IPEndPoint sender && gateways.Contains(sender.Address) &&
                Location(Encoding.ASCII.GetString(buffer, 0, received.ReceivedBytes), sender.Address) is { } location)
                return location;
        }
    }

    // The description must live in the device that answered, never in an address it names.
    internal static Uri? Location(string reply, IPAddress sender)
    {
        foreach (string line in reply.Split('\n'))
        {
            if (!line.StartsWith("LOCATION:", StringComparison.OrdinalIgnoreCase)) continue;
            return Uri.TryCreate(line["LOCATION:".Length..].Trim(), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttp &&
                IPAddress.TryParse(uri.Host, out var host) && host.Equals(sender) ? uri : null;
        }
        return null;
    }

    internal static async Task<RouterReading?> QueryAsync(Uri location, int port, HttpMessageHandler handler, CancellationToken stop)
    {
        using var client = new HttpClient(handler, disposeHandler: false)
            { Timeout = TimeSpan.FromSeconds(4), MaxResponseContentBufferSize = MaxResponse };
        XDocument description = Parse(await client.GetStringAsync(location, stop).ConfigureAwait(false));
        foreach (XElement service in description.Descendants().Where(item => item.Name.LocalName == "service"))
        {
            string type = Value(service, "serviceType");
            if (!type.StartsWith("urn:schemas-upnp-org:service:WANIPConnection:", StringComparison.Ordinal) &&
                !type.StartsWith("urn:schemas-upnp-org:service:WANPPPConnection:", StringComparison.Ordinal)) continue;
            if (!Uri.TryCreate(location, Value(service, "controlURL"), out var control) ||
                control.Scheme != Uri.UriSchemeHttp || control.Host != location.Host) continue;

            XDocument? external = await CallAsync(client, control, type, "GetExternalIPAddress", "", stop).ConfigureAwait(false);
            _ = IPAddress.TryParse(external is null ? "" : Value(external.Root!, "NewExternalIPAddress"), out var wan);
            if (wan is not null && wan.Equals(IPAddress.Any)) wan = null;
            XDocument? entry = await CallAsync(client, control, type, "GetSpecificPortMappingEntry",
                $"<NewRemoteHost></NewRemoteHost><NewExternalPort>{port}</NewExternalPort><NewProtocol>UDP</NewProtocol>", stop).ConfigureAwait(false);
            if (wan is null && entry is null) continue; // An unused connection; the router may offer another one.
            return Reading(wan, entry);
        }
        return null;
    }

    private static RouterReading Reading(IPAddress? wan, XDocument? entry)
    {
        if (entry is null) return new(wan, MappingState.Unknown, null);
        if (Value(entry.Root!, "errorCode") == "714") return new(wan, MappingState.None, null);
        return IPAddress.TryParse(Value(entry.Root!, "NewInternalClient"), out var target) &&
            int.TryParse(Value(entry.Root!, "NewInternalPort"), out int inner)
            ? new(wan, MappingState.Found, new(target, inner, Value(entry.Root!, "NewEnabled") is not ("0" or "false")))
            : new(wan, MappingState.Unknown, null);
    }

    private static async Task<XDocument?> CallAsync(HttpClient client, Uri control, string type, string action, string arguments, CancellationToken stop)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, control)
        {
            Content = new StringContent("<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" " +
                "s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body>" +
                $"<u:{action} xmlns:u=\"{System.Security.SecurityElement.Escape(type)}\">{arguments}</u:{action}></s:Body></s:Envelope>", Encoding.UTF8, "text/xml")
        };
        // The type comes from the router; a line break in it must not become another header.
        if (!request.Headers.TryAddWithoutValidation("SOAPAction", $"\"{type}#{action}\"") || type.Any(char.IsControl)) return null;
        try
        {
            using HttpResponseMessage response = await client.SendAsync(request, stop).ConfigureAwait(false);
            // A missing rule is reported as HTTP 500 with a UPnP error inside.
            return Parse(await response.Content.ReadAsStringAsync(stop).ConfigureAwait(false));
        }
        catch (Exception ex) when (!stop.IsCancellationRequested && ex is HttpRequestException or XmlException or OperationCanceledException) { return null; }
    }

    private static XDocument Parse(string text)
    {
        using var reader = XmlReader.Create(new StringReader(text.TrimStart('\uFEFF', ' ', '\r', '\n', '\t')),
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxResponse });
        return XDocument.Load(reader);
    }

    private static string Value(XElement root, string name) =>
        root.Descendants().FirstOrDefault(item => item.Name.LocalName == name)?.Value.Trim() ?? "";
}
