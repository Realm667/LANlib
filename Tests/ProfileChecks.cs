using LANlib;

static class ProfileChecks
{
    internal static void Run(string root, Action<bool, string> check)
    {
        var test = Directory.CreateDirectory(Path.Combine(root, "cleanup")).FullName;
        var data = Directory.CreateDirectory(Path.Combine(root, "profiles")).FullName;
        var marker = Path.Combine(test, "LANlib.test");
        var current = new Version(1, 2, 3);
        File.WriteAllText(marker, "");
        string Touch(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "test");
            return path;
        }

        string Profile(Version v) => Path.Combine(data, "Client" + ClientProfile.For(test, v).Suffix);
        var previous = new Version(1, 2, 2);
        var old = Profile(previous);
        var oldLibrary = Path.Combine(test, "games", previous.ToString());
        var settings = Touch(Path.Combine(old, "settings.json"));
        var archive = Touch(Path.Combine(oldLibrary, "sample", "package.zip"));
        var installed = Touch(Path.Combine(oldLibrary, "sample", "slot", "game.exe"));
        var preserved = new[]
        {
            Touch(Path.Combine(data, "Client", "settings.json")),
            Touch(Path.Combine(data, "Client-Test-0000000000000000-1.2.2", "settings.json")),
            Touch(Path.Combine(Profile(current), "settings.json")),
            Touch(Path.Combine(Profile(new Version(1, 2, 4)), "settings.json")),
            Touch(Path.Combine(old + "-backup", "settings.json")),
            Touch(Path.Combine(test, "games", current.ToString(), "sample", "active.json")),
            Touch(Path.Combine(test, "games", "1.2.1", "unrelated.txt")),
            Touch(Path.Combine(test, "other", "custom.zip"))
        };
        File.WriteAllText(settings, System.Text.Json.JsonSerializer.Serialize(new { location = Path.Combine(test, "other") }));
        void Cleanup() => ClientProfile.CleanPreviousTests(test, data, current);
        Cleanup();
        check(File.Exists(settings) && File.Exists(archive), "Leere Testmarkierung behält alte Daten");
        File.WriteAllText(marker, "cleanup-previous-versions");
        using (var running = new Mutex(false, @"Local\LANlib.Desktop" + ClientProfile.For(test, previous).Suffix))
        {
            Cleanup();
            check(File.Exists(settings) && File.Exists(installed), "Laufender Testclient bleibt erhalten");
        }
        Cleanup();
        check(!Directory.Exists(old) && !Directory.Exists(oldLibrary), "Altes Testprofil mit Download und Installation entfernt");
        Cleanup();
        check(preserved.All(File.Exists), "Aktuelle, neuere und fremde Profile sowie andere Spieleordner bleiben erhalten");
    }
}
