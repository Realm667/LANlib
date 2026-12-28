using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace LANlib;

public static class SessionFolder
{
    static readonly string User = CurrentUser();
    static string CurrentUser()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User?.Value ?? throw new InvalidOperationException("Windows-Konto nicht ermittelbar.");
    }

    public static string For(string directory, Version? test = null)
    {
        string folder = Path.Combine(directory, "profile", User);
        return test == null ? folder : Path.Combine(folder, "test-" + test);
    }
}

public sealed record ClientProfile(string Suffix, string Games)
{
    public static readonly ClientProfile Current = For(AppContext.BaseDirectory, Updates.Current);
    public static string Sessions => SessionFolder.For(AppContext.BaseDirectory,
        Current.Suffix.Length == 0 ? null : Updates.Current);

    internal static ClientProfile For(string folder, Version version)
    {
        if (!File.Exists(Path.Combine(folder, "LANlib.test"))) return new("", "games");

        return new($"{TestPrefix(folder)}{version}", Path.Combine("games", version.ToString()));
    }

    static string TestPrefix(string folder)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(folder.ToUpperInvariant()));
        return $"-Test-{Convert.ToHexString(hash.AsSpan(0, 8))}-";
    }

    public static void CleanPreviousTests()
    {
        if (Current.Suffix.Length == 0) return;
        CleanPreviousTests(AppContext.BaseDirectory, PortableData.Root, Updates.Current, portable: true);
        CleanPreviousTests(AppContext.BaseDirectory, PortableData.Legacy, Updates.Current);
    }

    internal static void CleanPreviousTests(string folder, string data, Version current, bool portable = false)
    {
        var marker = new FileInfo(Path.Combine(folder, "LANlib.test"));
        var profiles = new DirectoryInfo(data);
        if (!marker.Exists || marker.Length > 64 || marker.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            !profiles.Exists || !DirectPath(profiles) || !DirectPath(marker.Directory!) ||
            File.ReadAllText(marker.FullName).Trim() != "cleanup-previous-versions") return;

        // Only a matching profile identifies an old test library. Never read a configured install path.
        var prefix = portable ? "client-test-" : "Client" + TestPrefix(folder);
        foreach (var profile in profiles.GetDirectories(prefix + "*"))
        {
            if (!profile.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var name = profile.Name[prefix.Length..];
            if (!Version.TryParse(name, out var old) || old.Build < 0 || old.Revision >= 0 ||
                old.ToString() != name || old >= current) continue;

            var games = new DirectoryInfo(Path.Combine(folder, "games", name));
            if (!DirectPath(profile) || (games.Parent!.Exists && !DirectPath(games.Parent))) continue;
            if (Mutex.TryOpenExisting(@"Local\LANlib.Desktop" + TestPrefix(folder) + name, out var active))
            {
                active.Dispose();
                continue;
            }
            // Keep the profile until its games are gone so locked files are retried on next start.
            if (games.Exists)
            {
                if (!DirectPath(games) || InUse(games.FullName)) continue;
                games.Delete(recursive: true);
            }
            var sessions = new DirectoryInfo(SessionFolder.For(folder, old));
            if (sessions.Exists && DirectPath(sessions))
            {
                foreach (string sessionFile in new[] { "landash.bin", "internet.bin" })
                    File.Delete(Path.Combine(sessions.FullName, sessionFile));
                if (!sessions.EnumerateFileSystemInfos().Any()) sessions.Delete();
            }
            foreach (var suffix in new[] { ".json", ".window.json" })
            {
                var file = new FileInfo(Path.Combine(folder, PortableSettings.TestName(old) + suffix));
                if (file.Exists && !file.Attributes.HasFlag(FileAttributes.ReparsePoint)) file.Delete();
            }
            profile.Delete(recursive: true);
        }
    }

    static bool DirectPath(DirectoryInfo directory)
    {
        for (DirectoryInfo? part = directory; part != null; part = part.Parent)
            if (part.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        return true;
    }

    static bool InUse(string directory)
    {
        bool busy = false;
        foreach (var process in System.Diagnostics.Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (!busy && process.MainModule?.FileName.StartsWith(directory + Path.DirectorySeparatorChar,
                        StringComparison.OrdinalIgnoreCase) == true) busy = true;
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
        return busy;
    }
}
