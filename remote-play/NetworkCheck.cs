using System.Net;
using System.Net.Sockets;

namespace RemotePlay;

internal enum CheckLevel { Ok, Info, Warning, Error }

/// <summary>One finding. Code is safe to export; Text may contain local addresses and stays on screen.</summary>
internal sealed record CheckLine(string Code, CheckLevel Level, string Text)
{
    public override string ToString() => Level switch
    {
        CheckLevel.Ok => "✓ ", CheckLevel.Error => "✗ ", CheckLevel.Warning => "⚠ ", _ => "· "
    } + Text;
}

internal enum FirewallVerdict { Unknown, Off, Allowed, NoRule, Blocked }
internal enum MappingState { Unknown, None, Found }
internal sealed record RouterMapping(IPAddress Client, int Port, bool Enabled);
internal sealed record RouterReading(IPAddress? Wan, MappingState State, RouterMapping? Mapping);

internal sealed record NetworkFacts(IPAddress Local, int Port, bool Sharing, bool PortOpen, FirewallVerdict Firewall,
    RouterReading? Router, IPAddress? Public, IncomingAttempts.Summary Incoming);

/// <summary>Turns what could be read from this PC and its router into plain advice. It never changes anything.</summary>
internal static class NetworkCheck
{
    internal static bool NonPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetwork)
            return IPAddress.IsLoopback(address) || address.IsIPv6LinkLocal || address.IsIPv6UniqueLocal;
        byte[] b = address.GetAddressBytes();
        return b[0] is 0 or 10 or 127 || (b[0] == 172 && b[1] is >= 16 and <= 31) ||
            (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] is >= 64 and <= 127);
    }

    /// <param name="saved">Address stored with the profile, when this PC no longer has it.</param>
    /// <param name="listening">False when the running session was opened on an address that has disappeared.</param>
    internal static string AddressWarning(string? saved, IPAddress current, int port, bool listening)
    {
        if (!listening)
            return $"La IP de este PC cambió durante la sesión: reinicia la sesión (Dejar de compartir y Compartir pantalla) para usar {current}.";
        if (IPAddress.IsLoopback(current))
            return "Con esta IP solo puede entrar este mismo equipo. Elige otra para invitar a alguien.";
        if (string.IsNullOrEmpty(saved) || !IPAddress.TryParse(saved, out var before) ||
            IPAddress.IsLoopback(before) || before.Equals(current))
            return "";
        return $"La IP de este PC cambió de {before} a {current}. Si abriste el puerto UDP {port} en el router, comprueba que apunte a " +
            $"{current} y resérvala en DHCP. Cuando esté, pulsa «Guardar cambios» para quitar este aviso.";
    }

    internal static CheckLine[] Evaluate(NetworkFacts facts)
    {
        var lines = new List<CheckLine>();
        void Add(string code, CheckLevel level, string text) => lines.Add(new(code, level, text));
        int port = facts.Port;
        IPAddress local = facts.Local;

        if (IPAddress.IsLoopback(local))
            Add("ip_solo_equipo", CheckLevel.Error, "Con 127.0.0.1 solo puede entrar este mismo equipo. Elige la IP de tu red.");
        else
            Add("ip_local", CheckLevel.Ok, $"IP de este PC en la red: {local}.");

        if (facts.Sharing)
        {
            if (facts.PortOpen) Add("puerto_escuchando", CheckLevel.Ok, $"El programa escucha en UDP {port}.");
            else Add("puerto_cerrado", CheckLevel.Error, $"El programa no escucha en UDP {port}. Deja de compartir y vuelve a compartir.");
        }
        else if (facts.PortOpen)
            Add("puerto_ocupado", CheckLevel.Error, $"Otro programa ya usa UDP {port}. Ciérralo o elige otro puerto.");
        else
            Add("sin_compartir", CheckLevel.Info, "Aún no compartes la pantalla: nadie puede entrar hasta que lo hagas.");

        switch (facts.Firewall)
        {
            case FirewallVerdict.Allowed:
                Add("firewall_permite", CheckLevel.Ok, "Se encontró una regla de entrada UDP compatible. Comprueba el acceso real con un invitado desde otra red.");
                break;
            case FirewallVerdict.Off:
                Add("firewall_apagado", CheckLevel.Info, "El firewall de Windows está desactivado, así que no bloquea la entrada.");
                break;
            case FirewallVerdict.NoRule:
                Add("firewall_sin_regla", CheckLevel.Error, "No se encontró una regla de entrada UDP para esta instalación en el perfil activo. " +
                    "Revisa la ruta del EXE actual en el firewall, especialmente si cambió la carpeta de versión.");
                break;
            case FirewallVerdict.Blocked:
                Add("firewall_bloquea", CheckLevel.Error, "Una regla del firewall de Windows bloquea este programa o su puerto. " +
                    "Revísala en «Firewall con seguridad avanzada», Reglas de entrada.");
                break;
            default:
                Add("firewall_desconocido", CheckLevel.Info, "No se pudo leer el firewall de Windows.");
                break;
        }

        AddRouter(facts, Add);
        AddIncoming(facts, Add);
        return [.. lines];
    }

    private static void AddRouter(NetworkFacts facts, Action<string, CheckLevel, string> add)
    {
        string target = $"UDP {facts.Port} hacia {facts.Local}";
        if (facts.Router is not { } router)
            add("router_sin_respuesta", CheckLevel.Info, $"El router no deja consultar sus reglas (UPnP). Comprueba a mano que envíe {target}.");
        else if (router.State == MappingState.None)
            add("router_sin_regla", CheckLevel.Warning, $"El router no muestra ninguna regla para UDP {facts.Port}. " +
                $"Si la creaste a mano puede no aparecer: comprueba que envíe {target}.");
        else if (router.Mapping is not { } mapping)
            add("router_desconocido", CheckLevel.Info, $"El router respondió, pero no dejó leer la regla. Comprueba a mano que envíe {target}.");
        else if (!mapping.Client.Equals(facts.Local))
            add("router_otra_ip", CheckLevel.Error, $"El router envía UDP {facts.Port} a {mapping.Client}, pero este PC es {facts.Local}. " +
                $"Cambia el destino de la regla a {facts.Local} y reserva esa IP en DHCP.");
        else if (mapping.Port != facts.Port && mapping.Port != 0) // Some routers answer 0 for a working rule.
            add("router_otro_puerto", CheckLevel.Error, $"El router envía UDP {facts.Port} al puerto {mapping.Port} de este PC. Debe ser {facts.Port}.");
        else if (!mapping.Enabled)
            add("router_regla_apagada", CheckLevel.Error, $"La regla del router para UDP {facts.Port} está desactivada. Actívala.");
        else
            add("router_correcto", CheckLevel.Ok, $"El router envía UDP {facts.Port} a este PC.");

        if (facts.Router?.Wan is not { } wan)
        {
            if (facts.Public is null)
                add("ip_publica_desconocida", CheckLevel.Info, "No se pudo averiguar la IP para Internet.");
        }
        else if (NonPublic(wan))
            add("cgnat_o_doble_nat", CheckLevel.Error, "Tu router no tiene una IP pública: hay otro router delante o tu operador usa CGNAT. " +
                "Abrir el puerto no basta; pide una IP pública al operador o abre el puerto también en el otro router.");
        else if (facts.Public is { } found && !found.Equals(wan))
            add("ip_publica_distinta", CheckLevel.Warning, "La IP del router y la que se ve en Internet son distintas. Puede haber una VPN activa u otro router delante.");
        else if (facts.Public is not null)
            add("ip_publica_correcta", CheckLevel.Ok, "La IP para Internet coincide con la del router: no hay indicios de CGNAT ni de doble router.");
    }

    private static void AddIncoming(NetworkFacts facts, Action<string, CheckLevel, string> add)
    {
        if (!facts.Sharing) return;
        var seen = facts.Incoming;
        if (seen.External > 0)
            add("llegan_de_internet", CheckLevel.Ok, $"Se detectaron {seen.External} intentos QUIC desde Internet en esta sesión. Esto no confirma que el invitado actual haya entrado.");
        else if (seen.Local > 0)
            add("llegan_de_la_red", CheckLevel.Info, $"Han llegado {seen.Local} intentos desde tu red y ninguno desde Internet.");
        else
            add("no_llega_nadie", CheckLevel.Info, "No se detectaron intentos QUIC. Repite desde otra red con la IP para Internet y el código actual. " +
                "Si sigue en cero, revisa el destino UDP y el firewall. Este contador no mide todos los paquetes.");
        if (seen.Failed > 0)
            add("negociacion_fallida", CheckLevel.Warning, $"{seen.Failed} no completaron la conexión segura. Comprueba la versión en ambos equipos y envía el código actual.");
    }
}

/// <summary>Counts connection attempts that reached this PC. Keeps no addresses.</summary>
internal sealed class IncomingAttempts
{
    internal readonly record struct Summary(int External, int Local, int Failed);
    private int external, local, failed;
    internal Summary Current => new(Volatile.Read(ref external), Volatile.Read(ref local), Volatile.Read(ref failed));

    /// <returns>True for the first attempt of its kind, the only one worth a log line.</returns>
    internal bool Arrived(IPAddress origin) =>
        Interlocked.Increment(ref NetworkCheck.NonPublic(origin) ? ref local : ref external) == 1;
    internal void HandshakeFailed() => Interlocked.Increment(ref failed);
}
