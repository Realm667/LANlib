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
        var oldConfig = Touch(Path.Combine(test, PortableSettings.TestName(previous) + ".json"));
        var oldWindow = Touch(Path.Combine(test, PortableSettings.TestName(previous) + ".window.json"));
        var oldLogin = Touch(Path.Combine(SessionFolder.For(test, previous), "landash.bin"));
        var oldAccess = Touch(Path.Combine(SessionFolder.For(test, previous), "internet.bin"));
        var oldLibrary = Path.Combine(test, "games", previous.ToString());
        var settings = Touch(Path.Combine(old, "settings.json"));
        var archive = Touch(Path.Combine(oldLibrary, "sample", "package.zip"));
        var installed = Touch(Path.Combine(oldLibrary, "sample", "slot", "game.exe"));
        var preserved = new[]
        {
            Touch(Path.Combine(test, "LANlib.Client.json")),
            Touch(Path.Combine(SessionFolder.For(test), "landash.bin")),
            Touch(Path.Combine(SessionFolder.For(test, current), "internet.bin")),
            Touch(Path.Combine(SessionFolder.For(test, previous), "other.txt")),
            Touch(Path.Combine(test, PortableSettings.TestName(current) + ".json")),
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
        check(!File.Exists(oldConfig) && !File.Exists(oldWindow), "Nur veraltete portable Testeinstellungen entfernt");
        check(!File.Exists(oldLogin) && !File.Exists(oldAccess), "Alte Testsitzungen entfernt");
        Cleanup();
        check(preserved.All(File.Exists), "Aktuelle, neuere und fremde Profile sowie andere Spieleordner bleiben erhalten");
        Portable(root, check);
    }

    static void Portable(string root, Action<bool, string> check)
    {
        var first = Directory.CreateDirectory(Path.Combine(root,"portable")).FullName;
        var moved = Directory.CreateDirectory(Path.Combine(root,"moved")).FullName;
        var legacy = Directory.CreateDirectory(Path.Combine(root,"legacy")).FullName;
        string Account(string path) => Path.Combine(SessionFolder.For(path), "landash.bin");
        SessionStore.Write(Account(first), "test-account-token");
        check(SessionStore.Read<string>(Account(first)) == "test-account-token" &&
            !File.ReadAllText(Account(first)).Contains("test-account-token"), "Sitzung verschlüsselt neben dem Programm");
        check(SessionStore.Read<string>(Account(moved)) == null, "Neue EXE-Kopie ohne Profil bleibt abgemeldet");
        var different = Path.Combine(SessionFolder.For(first), "internet.bin");
        File.Copy(Account(first), different);
        check(SessionStore.Read<string>(different) == null, "Sitzungen sind an ihren Verwendungszweck gebunden");
        var games = Directory.CreateDirectory(Path.Combine(first,"games")).FullName;
        var file = Path.Combine(first,"LANlib.Client.json");
        var address = new Connection("https://example.test:8745/",new string('A',64),"secret-token");
        Package.Write(Path.Combine(legacy,"settings.json"),new Preferences(games,address,new Sharing(Upload:4),"Probe"));
        File.WriteAllText(Path.Combine(legacy,"library.json"),"""{"list":true,"games":{"privateHistory":true}}""");
        PortableSettings.InitializeClient(file,legacy,"games");
        var prefs = Package.Read<Preferences>(file);
        check(prefs.Location=="games" && prefs.GameNickname=="Probe" && prefs.Network?.Upload==4 && prefs.List &&
            !File.ReadAllText(file).Contains("secret-token") && !File.ReadAllText(file).Contains("privateHistory"),
            "Client übernimmt Einstellungen ohne Zugangsdaten und Spielverlauf");
        Package.Write(file,prefs with { GameNickname="Geändert" });
        PortableSettings.InitializeClient(file,legacy,"games");
        check(Package.Read<Preferences>(file).GameNickname=="Geändert" && PortableSettings.Relative(moved,first)==moved,
            "Portable Werte haben Vorrang, Fremdordner bleiben absolut");
        File.WriteAllText(Path.Combine(legacy,"folder.txt"),games);
        Package.Write(Path.Combine(legacy,"network.json"),new Policy(false,7));
        File.WriteAllText(Path.Combine(legacy,"internet.json"),"""{"enabled":true}""");
        Package.Write(Path.Combine(legacy,"internet-link.json"),new LinkSetting("example.test",9443));
        Package.Write(Path.Combine(legacy,"hidden-games.json"),Array.Empty<string>());
        var server = ServerSettings.Open(first,legacy);
        check(server.Current is { PackageRoot:"games", Network.ServerLimit:7, Network.Enabled:false, InternetEnabled:true,
            ExternalLink.Port:9443, HiddenGames.Count:0 }, "Server übernimmt Paketordner, Internet, P2P, Link und Sichtbarkeit");
        Parallel.Invoke(() => server.Change(s => s with { InternetEnabled=false }),
            () => server.Change(s => s with { Network=new Policy(true,12) }));
        File.Copy(Path.Combine(first,ServerSettings.Name),Path.Combine(moved,ServerSettings.Name));
        var copy = ServerSettings.Open(moved,legacy);
        check(copy.Folder==Path.Combine(moved,"games") && !copy.Current.InternetEnabled && copy.Current.Network.ServerLimit==12,
            "Verschobene Serverkonfiguration behält parallele Änderungen und relativen Pfad");
        var invalid = Path.Combine(moved,ServerSettings.Name);
        File.WriteAllText(invalid,"{");
        try { ServerSettings.Open(moved,legacy); throw new Exception("Ungültige Einstellungen akzeptiert"); }
        catch (IOException) { check(File.ReadAllText(invalid)=="{","Defekte JSON-Datei bleibt unangetastet"); }
    }
}
