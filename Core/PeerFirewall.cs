using System.Diagnostics;

namespace LANlib;

public enum PeerRule { Unknown, Block, Allowed, Missing, Inactive }
public readonly record struct PeerFirewallStatus(PeerRule Rule, bool PrivateActive);

public static class PeerFirewall
{
    const string Name = "LANlib Client · P2P im LAN (TCP 8744)";
    const int PrivateProfile = 2;

    internal static bool MatchesPort(int protocol, string? ports)
    {
        if (protocol == 256) return true; // NET_FW_IP_PROTOCOL_ANY
        if (protocol != 6) return false;
        if (string.IsNullOrEmpty(ports) || ports == "*") return true;
        foreach (var range in ports.Split(','))
        {
            var pair = range.Split('-');
            if (pair.Length == 1 && int.TryParse(pair[0], out int port) && port == PeerSession.LanPort) return true;
            if (pair.Length == 2 && int.TryParse(pair[0], out int min) && int.TryParse(pair[1], out int max) &&
                min <= PeerSession.LanPort && max >= PeerSession.LanPort) return true;
        }
        return false;
    }

    public static PeerFirewallStatus Inspect(string exe)
    {
        try
        {
            dynamic policy = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2", true)!)!;
            bool active = (policy.CurrentProfileTypes & PrivateProfile) != 0;
            bool allowed = false, existing = false;
            foreach (dynamic rule in policy.Rules)
            {
                string? app = rule.ApplicationName;
                if (app == null || !string.Equals(Environment.ExpandEnvironmentVariables(app), exe,
                    StringComparison.OrdinalIgnoreCase)) continue;
                if (rule.Name == Name) existing = true;
                if (!rule.Enabled || rule.Direction != 1 || (rule.Profiles & PrivateProfile) == 0) continue;
                int protocol = rule.Protocol;
                if (!MatchesPort(protocol, protocol == 6 ? (string?)rule.LocalPorts : null)) continue;
                string? scope = rule.RemoteAddresses;
                if (scope != "*" && !string.Equals(scope, "LocalSubnet", StringComparison.OrdinalIgnoreCase)) continue;
                if (rule.Action == 0) return new(PeerRule.Block, active);
                allowed = true;
            }
            return new(allowed ? PeerRule.Allowed : existing ? PeerRule.Inactive : PeerRule.Missing, active);
        }
        catch (Exception) { return new(PeerRule.Unknown, false); }
    }

    // Only the Windows utility receives elevation. No shell, user-entered arguments or router changes.
    internal static ProcessStartInfo Command(string exe) => new(Path.Combine(Environment.SystemDirectory, "netsh.exe"))
    {
        UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
        WorkingDirectory = Environment.SystemDirectory,
        ArgumentList = { "advfirewall", "firewall", "add", "rule", "name=" + Name, "dir=in",
            "action=allow", "program=" + exe, "protocol=TCP", "localport=" + PeerSession.LanPort,
            "remoteip=LocalSubnet", "profile=private", "enable=yes", "edge=no" }
    };

    public static async Task<PeerRule> Configure()
    {
        string exe = Environment.ProcessPath ?? throw new IOException("Clientpfad fehlt.");
        if (!string.Equals(Path.GetFileName(exe), Updates.Client, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Bitte starte den Client als LANlib.exe.");
        var state = Inspect(exe).Rule;
        if (state != PeerRule.Missing) return state;
        using var process = Process.Start(Command(exe)) ?? throw new IOException("Windows-Firewall nicht verfügbar.");
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new IOException("Windows konnte die Regel nicht anlegen. Prüfe die Firewallrichtlinien.");
        return Inspect(exe).Rule;
    }
}
