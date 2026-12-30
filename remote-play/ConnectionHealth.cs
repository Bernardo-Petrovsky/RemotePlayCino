using System.Net;
using System.Net.Quic;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.Json.Serialization;

namespace RemotePlay;

/// <summary>Aggregate only completed input intervals. Never store input values or peer addresses.</summary>
internal struct InputGapStats
{
    private int pauses;
    private long longestMs;

    internal void Report(TimeSpan gap)
    {
        if (gap.TotalMilliseconds > 400) pauses++;
        longestMs = Math.Max(longestMs, (long)gap.TotalMilliseconds);
    }

    internal readonly string Summary(long packets, TimeSpan silence) =>
        FormattableString.Invariant($"Anfitrión · entrada interrumpida paquetes={packets} pausas={pauses} max_previo_ms={longestMs} silencio_ms={(long)silence.TotalMilliseconds}");
}

/// <summary>The host answered, but both sides could not agree on a secure connection. The access code was not the reason.</summary>
internal sealed class SecureHandshakeException(string message, Exception inner) : IOException(message, inner);
internal sealed class HostFullException(string message) : IOException(message);

/// <summary>Names each failure with a fixed word, so the guest gets a cause and reports never copy raw messages.</summary>
internal static class ConnectionHealth
{
    internal const int InitialRetries = 2;

    internal static string Category(Exception error) => error switch
    {
        GuestAccessRejectedException { Kicked: true } => "expulsada",
        GuestAccessRejectedException => "rechazada",
        HostFullException => "sesion_llena",
        SecureHandshakeException => "negociacion_segura",
        AuthenticationException => "codigo_incorrecto",
        TimeoutException or OperationCanceledException => "sin_respuesta",
        PlatformNotSupportedException => "sin_quic",
        QuicException quic => quic.QuicError switch
        {
            QuicError.ConnectionTimeout or QuicError.ConnectionIdle => "sin_respuesta",
            QuicError.ConnectionRefused => "puerto_cerrado",
            QuicError.VersionNegotiationError => "negociacion_segura",
            QuicError.ConnectionAborted or QuicError.StreamAborted => "cerrada_por_el_anfitrion",
            _ => "error_quic"
        },
        SocketException socket => socket.SocketErrorCode switch
        {
            SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain or SocketError.NoRecovery => "nombre_no_encontrado",
            SocketError.ConnectionRefused or SocketError.ConnectionReset => "puerto_cerrado",
            SocketError.TimedOut => "sin_respuesta",
            _ => "sin_red"
        },
        IOException { InnerException: QuicException inner } => Category(inner),
        IOException => "error_de_conexion",
        _ => "otro"
    };

    // Only silence or a network that is still coming up deserves another try. A refusal never does.
    internal static bool RetryInitial(Exception error, ConnectionStage stage, int attempts) =>
        stage == ConnectionStage.Connecting && attempts < InitialRetries && Category(error) is ("sin_respuesta" or "sin_red");

    internal static string Message(Exception error, ConnectionStage stage, int port, IPAddress? host = null) => Category(error) switch
    {
        "sin_respuesta" when stage == ConnectionStage.Connecting && host is not null && NetworkCheck.NonPublic(host) =>
            $"El anfitrión no responde. {host} es una dirección de red local: solo sirve si están en la misma red o VPN. " +
            "Si juegan por Internet, pide al anfitrión su «IP para Internet».",
        "sin_respuesta" when stage == ConnectionStage.Connecting =>
            $"El anfitrión no responde. Revisa la IP y el puerto. Si son correctos, su router o su firewall no deja pasar UDP {port}. El código no es la causa.",
        "puerto_cerrado" => $"El equipo existe, pero nadie comparte pantalla en el puerto {port}. Pide al anfitrión que comparta y revisa el puerto.",
        "codigo_incorrecto" => "El código no coincide. Cambia cada vez que el anfitrión comparte: pídele el actual.",
        "negociacion_segura" => "El anfitrión respondió, pero no se pudo crear una conexión segura. Actualicen los dos RemotePlayCino a la misma versión.",
        "nombre_no_encontrado" => "No se encontró el nombre del anfitrión. Revísalo o usa su dirección IP.",
        "sin_red" => "Este PC no tiene conexión con esa red. Revisa tu Internet y la IP del anfitrión.",
        "sesion_llena" => "La sesión del anfitrión está completa. Inténtalo cuando salga alguien.",
        "cerrada_por_el_anfitrion" when stage != ConnectionStage.Streaming => "El anfitrión cerró la conexión antes de empezar. Vuelve a intentarlo.",
        _ => error.Message
    };

    internal static (string? Quic, long? Code) Network(Exception? error)
    {
        for (; error is not null; error = error.InnerException)
        {
            if (error is QuicException quic) return (quic.QuicError.ToString(), quic.ApplicationErrorCode);
            if (error is SocketException socket) return (socket.SocketErrorCode.ToString(), null);
        }
        return (null, null);
    }
}

/// <summary>What the exported report says about connecting: fixed words and numbers, without addresses, names, codes or messages.</summary>
internal sealed class ConnectionHistory
{
    internal const int Capacity = 30;
    internal sealed record Attempt(string Utc, bool Reconnecting, string Stage, string Result, long DurationMs,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Network);
    internal sealed record Finding(string Code, string Level);
    internal sealed record Report(string Windows, Attempt[] Attempts, int IncomingInternet, int IncomingLocal,
        int IncomingFailed, Finding[] Check);

    private readonly Queue<Attempt> attempts = new(Capacity);
    internal CheckLine[] LastCheck { get; set; } = [];
    internal IncomingAttempts.Summary Incoming { get; set; }
    internal bool HasData => attempts.Count > 0 || LastCheck.Length > 0;

    internal void Add(DateTime startedUtc, bool reconnecting, ConnectionStage stage, string result, long durationMs, Exception? error)
    {
        if (attempts.Count == Capacity) attempts.Dequeue();
        var (network, _) = ConnectionHealth.Network(error);
        attempts.Enqueue(new(startedUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture),
            reconnecting, stage.ToString(), result, durationMs, network));
    }

    internal Report Build() => new(Environment.OSVersion.Version.ToString(), [.. attempts], Incoming.External, Incoming.Local,
        Incoming.Failed, [.. LastCheck.Select(line => new Finding(line.Code, line.Level.ToString()))]);
}
