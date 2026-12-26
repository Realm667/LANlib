using Microsoft.Win32;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace LANlib;

public record Component(string Id, string Name, bool? Present);

public static class SystemChecks
{
    static bool RegistryMatch(string path, string value, int minimum)
    {
        foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var key = machine.OpenSubKey(@"SOFTWARE\" + path);
            if (key?.GetValue(value) is int installed && installed >= minimum) return true;
        }
        return false;
    }

    static bool PhysX()
    {
        foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var apps = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
            if (apps == null) continue;
            foreach (var id in apps.GetSubKeyNames())
            {
                using var key = apps.OpenSubKey(id);
                if (key?.GetValue("DisplayName") is string name && name.Contains("PhysX System Software", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        return false;
    }

    static readonly Dictionary<string, (string Name, Func<bool> Detect)> checks = Build();
    static Dictionary<string, (string, Func<bool>)> Build()
    {
        var list = new Dictionary<string, (string, Func<bool>)>
        {
            ["net48"] = (".NET Framework 4.8", () => RegistryMatch(@"Microsoft\NET Framework Setup\NDP\v4\Full", "Release", 528040)),
            ["net35"] = (".NET Framework 3.5", () => RegistryMatch(@"Microsoft\NET Framework Setup\NDP\v3.5", "Install", 1)),
            ["physx"] = ("NVIDIA PhysX System Software", PhysX),
            ["directplay"] = ("Windows DirectPlay", () => File.Exists(Path.Combine(Environment.SystemDirectory, "dplayx.dll")) ||
                File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SystemX86), "dplayx.dll")))
        };
        foreach (var arch in new[] { "x86", "x64" })
        {
            var dir = arch == "x86" ? Environment.GetFolderPath(Environment.SpecialFolder.SystemX86) : Environment.SystemDirectory;
            list["vc14-" + arch] = ("Visual C++ v14 " + arch, () =>
                RegistryMatch(@"Microsoft\VisualStudio\14.0\VC\Runtimes\" + arch, "Installed", 1));
            foreach (var (id, name, dll) in new[] { ("openal", "OpenAL", "OpenAL32.dll"),
                ("d3dx9", "DirectX D3DX9_43", "d3dx9_43.dll"), ("xinput", "DirectX XInput 1.3", "xinput1_3.dll"),
                ("xaudio", "DirectX XAudio 2.7", "XAudio2_7.dll") })
                list[id + "-" + arch] = (name + " " + arch, () => File.Exists(Path.Combine(dir, dll)));
        }
        return list;
    }

    public static bool Known(string id) => id != null && checks.ContainsKey(id);

    // One redistributable can provide several DLLs for both architectures.
    public static string? SetupId(string id, int windowsBuild) => id switch
    {
        "directplay" => null,
        "net35" => windowsBuild >= 28000 ? "runtime-net35-26h1" : null,
        "d3dx9-x86" or "d3dx9-x64" or "xinput-x86" or "xinput-x64" or
            "xaudio-x86" or "xaudio-x64" => "runtime-directx",
        "openal-x86" or "openal-x64" => "runtime-openal",
        _ => "runtime-" + id
    };

    public static Release? FindSetup(string id, int windowsBuild, Func<string, Release?> find)
    {
        var key = SetupId(id, windowsBuild);
        var package = key == null ? null : find(key);
        if (package == null && key != "runtime-net35-26h1" && key != "runtime-" + id)
            package = find("runtime-" + id);
        return package;
    }

    public record SetupStep(Release Package, string[] Components);

    public static SetupStep[] MissingSetups(IEnumerable<Component> components, int windowsBuild, Func<string, Release?> find) =>
        components.Where(c => c.Present == false)
            .Select(c => (c.Id, Package: FindSetup(c.Id, windowsBuild, find)))
            .Where(x => x.Package != null)
            .GroupBy(x => x.Package!.Game.Id)
            .Select(group => new SetupStep(group.First().Package!, group.Select(x => x.Id).ToArray()))
            .ToArray();

    public static Component[] Inspect(IEnumerable<string>? ids = null) =>
        (ids ?? checks.Keys).Distinct().Select(id =>
        {
            var check = checks[id];
            try { return new Component(id, check.Name, check.Detect()); }
            catch (Exception) { return new Component(id, check.Name, null); }
        }).ToArray();

    public static string Addresses() => string.Join(", ", NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
        .SelectMany(n => n.GetIPProperties().UnicastAddresses)
        .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork).Select(a => a.Address.ToString()));

    public static string Firewall(string exe)
    {
        try
        {
            dynamic policy = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2", true)!)!;
            int profiles = policy.CurrentProfileTypes;
            bool allow = false;
            foreach (dynamic rule in policy.Rules)
            {
                if (!rule.Enabled || rule.Direction != 1 || (rule.Profiles & profiles) == 0) continue;
                string? app = rule.ApplicationName;
                if (app == null || !string.Equals(Environment.ExpandEnvironmentVariables(app), exe, StringComparison.OrdinalIgnoreCase)) continue;
                if (rule.Action == 0) return "Aktive Blockregel für die EXE";
                allow = true;
            }
            return allow ? "Eingehende Programmregel vorhanden" : "Keine aktive eingehende Programmfreigabe gefunden";
        }
        catch (Exception) { return "Regeln konnten nicht gelesen werden"; }
    }
}
