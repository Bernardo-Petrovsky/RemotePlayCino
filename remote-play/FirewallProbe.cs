using System.Runtime.InteropServices;

namespace RemotePlay;

/// <summary>Reads Windows Firewall inbound rules. Reading needs no administrator rights and changes nothing.</summary>
internal static class FirewallProbe
{
    private const int Inbound = 1, Udp = 17, AnyProtocol = 256;
    internal sealed record Rule(bool Allow, string? Application, string? Ports, int Profiles, string? RemoteAddresses, string? Service, string? PackageId = null);

    internal static FirewallVerdict Read(string executable, int port)
    {
        object? policyObject = null;
        try
        {
            if (Type.GetTypeFromProgID("HNetCfg.FwPolicy2") is not { } type) return FirewallVerdict.Unknown;
            policyObject = Activator.CreateInstance(type);
            dynamic policy = policyObject!;
            int active = (int)policy.CurrentProfileTypes;
            bool anyEnabled = false;
            foreach (int profile in new[] { 1, 2, 4 })
                anyEnabled |= (active & profile) != 0 && (bool)policy.FirewallEnabled[profile];
            if (!anyEnabled) return FirewallVerdict.Off;

            var rules = new List<Rule>();
            foreach (dynamic rule in policy.Rules)
            {
                if ((int)rule.Direction != Inbound || !(bool)rule.Enabled || (int)rule.Protocol is not (Udp or AnyProtocol)) continue;
                rules.Add(new((int)rule.Action == 1, (string?)rule.ApplicationName,
                    (int)rule.Protocol == Udp ? (string?)rule.LocalPorts : null, (int)rule.Profiles,
                    (string?)rule.RemoteAddresses, (string?)rule.serviceName, (string?)rule.LocalAppPackageId));
            }
            return Judge(rules, active, executable, port);
        }
        catch (Exception ex)
        {
            // Windows maps its firewall errors to many exception types. None of them should hide the other checks.
            ConnectionLog.Note($"Anfitrión · no se pudo leer el firewall ({ex.GetType().Name}).");
            return FirewallVerdict.Unknown;
        }
        finally
        {
            if (policyObject is not null && Marshal.IsComObject(policyObject)) Marshal.FinalReleaseComObject(policyObject);
        }
    }

    // As in Windows, a matching block wins over any allow. Rules limited to some remote addresses say nothing about the Internet.
    internal static FirewallVerdict Judge(IEnumerable<Rule> rules, int activeProfiles, string executable, int port)
    {
        bool allowed = false;
        foreach (Rule rule in rules)
        {
            // Rules for packaged apps may have an empty ApplicationName. This portable runs unpackaged.
            if (!string.IsNullOrWhiteSpace(rule.PackageId)) continue;
            if (!string.IsNullOrEmpty(rule.Service) && rule.Service != "*") continue;
            if (!string.IsNullOrEmpty(rule.RemoteAddresses) && rule.RemoteAddresses != "*") continue;
            if (!string.IsNullOrEmpty(rule.Application) && !string.Equals(
                Environment.ExpandEnvironmentVariables(rule.Application), executable, StringComparison.OrdinalIgnoreCase)) continue;
            if (!CoversPort(rule.Ports, port)) continue;
            if (!rule.Allow && (rule.Profiles & activeProfiles) != 0) return FirewallVerdict.Blocked;
            allowed |= rule.Allow && (rule.Profiles & activeProfiles) == activeProfiles;
        }
        return allowed ? FirewallVerdict.Allowed : FirewallVerdict.NoRule;
    }

    private static bool CoversPort(string? ports, int port) => string.IsNullOrEmpty(ports) || ports == "*" ||
        ports.Split(',', StringSplitOptions.TrimEntries).Any(part =>
        {
            string[] ends = part.Split('-');
            return int.TryParse(ends[0], out int from) && int.TryParse(ends[^1], out int to) && port >= from && port <= to;
        });
}
