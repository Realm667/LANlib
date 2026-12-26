using LANlib;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.Json;

static class GameNameChecks
{
    static void Check(bool success, string label)
    {
        if (!success) throw new Exception(label);
        Console.WriteLine("OK  " + label);
    }

    public static void Catalog(string root, string source)
    {
        var target = Path.Combine(root, "catalog");
        var roaming = Directory.CreateDirectory(Path.Combine(target, "roaming")).FullName;
        var lib = new Library(target) { Names = new GameNames(roaming), GameNickname = "Test_42" };
        int count = 0;
        foreach (var file in Directory.EnumerateFiles(source, "*.lanlib.zip"))
        {
            using var zip = ZipFile.OpenRead(file);
            using var manifest = zip.GetEntry(Package.Manifest)!.Open();
            var game = JsonSerializer.Deserialize<Game>(manifest, Package.Json)!;
            game.Validate();
            var app = new Installed(new Release(game, new string('A', 64), 100, 100, null), Guid.NewGuid());
            var dir = Directory.CreateDirectory(lib.Folder(app)).FullName;
            Package.Write(Path.Combine(Directory.GetParent(dir)!.FullName, "active.json"), app);
            foreach (var f in zip.Entries.Where(e => e.FullName is "SteamConfig.ini" or "SmartSteamEmu.ini" or "css/SmartSteamEmu.ini" or
                "local/SmartSteamEmu.ini" or "css/local/SmartSteamEmu.ini" or "Data/Var/DefaultPlayer.var" or
                "PummelParty_Data/Plugins/local_save.txt" or "PummelParty_Data/Plugins/x86_64/steam_settings/steam_appid.txt" or
                "System/User.ini" or "System/UT2004.ini" or "System/UnrealTournament.ini" or "DINPUT8.dll"))
            {
                var path = Path.Combine(dir, f.FullName);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                f.ExtractToFile(path);
            }
            var mode = lib.NameSupportFor(app).Mode;
            var applied = lib.ApplyNickname(app);
            var starts = (game.Launchers?.Keys.Cast<string?>() ?? []).Prepend(null).Select(p => lib.LaunchInfo(app, p));
            bool argsOk = starts.All(start => start.ArgumentList.Any(a => a.Contains("Test_42")) ==
                (mode == NameMode.Launch && !GameNames.IsTool(start.FileName)));
            Check(argsOk && (game.Id is "rvgl" or "supertuxkart" ? !applied.Success :
                applied.Success == (mode != NameMode.Manual)), game.Id + " · " + applied.Message);
            count++;
        }
        Check(count > 0, count + " Paketmanifeste isoliert geprüft");
    }

    public static async Task Run(string root)
    {
        Directory.CreateDirectory(root);
        string PathOf(string relative) => Path.Combine(root, relative);
        void Put(string relative, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PathOf(relative))!);
            File.WriteAllText(PathOf(relative), text);
        }
        string Get(string relative) => File.ReadAllText(PathOf(relative));
        string name = "Alpha_42";
        var names = new GameNames(root);
        bool Apply(string game) => names.Apply(game, root, name).Success;
        var lib = new Library(root) { Names = names, GameNickname = name };
        Check(GameNames.Valid(name) && new[] { "", "a+b", "a;quit", "N\n", "a\\", "a\"", "Open", "Closed",
            "12345678901234567", "../", "..." }.All(n => !GameNames.Valid(n)), "Namensregeln und Startparameter");

        const string duck = "SteamConfig.ini";
        const string profile = "[Settings]\r\nPlayerName = OldName ; Test\r\nSaveType = 0\r\n[Option]\r\nPlayerName = Other\r\n";
        Put(duck, profile);
        Check(GameNames.Describe("duck-game").Mode == NameMode.File && Apply("duck-game") &&
            Get(duck) == profile.Replace("OldName", name), "Duck Game aktualisiert nur den Spielernamen unter Settings");
        Put(duck, profile + "[Settings]\r\nPlayerName = Second\r\n");
        var duplicate = Get(duck);
        Check(!Apply("duck-game") && Get(duck) == duplicate, "Duck Game lehnt doppelte Namensfelder ab");
        Put(duck, "[Option]\nPlayerName = Other\n");
        Check(!Apply("duck-game") && Get(duck) == "[Option]\nPlayerName = Other\n", "Duck Game lässt fremde Profile unverändert");

        string[] Args(string id, string exe)
        {
            var game = new Game(id, id, "1.0.0", "normal.exe", Arguments: ["first"],
                Launchers: new() { ["profile"] = exe }, ProfileArguments: new() { ["profile"] = ["second"] });
            var app = new Installed(new Release(game, new string('A', 64), 100, 100, null), Guid.NewGuid());
            return lib.LaunchInfo(app, "profile").ArgumentList.ToArray();
        }
        Check(Args("openra", "Dune2000.exe").SequenceEqual(["first", "second", "Player.Name=" + name]) &&
            Args("openhv", "OpenHV.exe").Last() == "Player.Name=" + name &&
            Args("et-legacy", "etl.exe").SequenceEqual(["first", "second", "+set", "name", name]) &&
            Args("left-4-dead-2", "SteamLaunch.exe").SequenceEqual(["first", "second", "--lanlib-nickname", name]) &&
            Args("quake3-ioquake3", "ioquake3.x86_64.exe").SequenceEqual(["first", "second", "+set", "name", name]) &&
            Args("quake3-ioquake3", "ioq3ded.x86_64.exe").Length == 2 &&
            Args("et-legacy", "etlded.exe").Length == 2 && Args("openhv", "OpenRA.Server.exe").Length == 2,
            "Startprofile und dedizierte Server");
        lib.GameNickname = null;
        Check(Args("openra", "RedAlert.exe").Length == 2 && Args("left-4-dead-2", "SteamLaunch.exe").Length == 2 && !Apply("devilutionx") &&
            !Apply("counter-strike-source") && !Apply("trackmania-united-forever") && !Apply("unknown"), "Manuelle Titel und deaktivierte Automatik");
        lib.GameNickname = name;

        const string css = "counter-strike-source";
        var cssGame = new Game(css, css, "1.0.0", "SteamLaunch.exe");
        var cssApp = new Installed(new Release(cssGame, new string('A', 64), 100, 100, null), Guid.NewGuid());
        var cssRoot = Directory.CreateDirectory(lib.Folder(cssApp)).FullName;
        Package.Write(Path.Combine(Directory.GetParent(cssRoot)!.FullName, "active.json"), cssApp);
        Check(lib.NameSupportFor(cssApp).Mode == NameMode.Manual && !lib.ApplyNickname(cssApp).Success &&
            !Directory.EnumerateFiles(cssRoot).Any(), "CS:S ohne INI bleibt bei Steam");
        var cssIni = Path.Combine(cssRoot, "css", "SmartSteamEmu.ini");
        Directory.CreateDirectory(Path.GetDirectoryName(cssIni)!);
        var beforeName = "[SmartSteamEmu]\r\n" + string.Concat(Enumerable.Repeat("; Größe\r\n", 104));
        var afterName = "  ; behalten\r\n[Other]\r\nPersonaName=Guest\r\n";
        var original = beforeName + "PersonaName = Old" + afterName;
        File.WriteAllBytes(cssIni, Encoding.Latin1.GetBytes(original));
        Check(lib.NameSupportFor(cssApp).Mode == NameMode.File && lib.ApplyNickname(cssApp).Success &&
            File.ReadAllText(cssIni, Encoding.Latin1) == original.Replace("Old", name) &&
            File.ReadAllText(cssIni + ".lanlib.bak", Encoding.Latin1) == original,
            "CS:S Zeile 106, ANSI, Kommentar, andere Sektion und Sicherung");
        File.WriteAllText(cssIni, "[SmartSteamEmu]\n;PersonaName=Sample\nPersonaName=Actual\n");
        Check(lib.ApplyNickname(cssApp).Success && File.ReadAllText(cssIni).EndsWith("PersonaName=Alpha_42\n"),
            "CS:S verschobenes Namensfeld");
        const string unrelated = "[Other]\nPersonaName=Other\n[SmartSteamEmu]\n;PersonaName=Sample\n";
        File.WriteAllText(cssIni, unrelated);
        Check(!lib.ApplyNickname(cssApp).Success && File.ReadAllText(cssIni) == unrelated,
            "CS:S fehlendes Namensfeld unverändert");

        Put("Open1602/settings.cfg", "player_id = 1234\nplayer_name = old\nresolution = 1280\n");
        Check(Apply("open1602") && Get("Open1602/settings.cfg") == "player_id = 1234\nplayer_name = Alpha_42\nresolution = 1280\n", "Open1602 behält die Spieler-ID");
        Check(Apply("reticulating-splines") && Get("data/multiplayer-client.cfg").Contains("[client]\r\nname=\"Alpha_42\""), "Neue Godot-Konfiguration");
        Put("data/multiplayer-client.cfg", "[client]\ntoken=\"test\"\nname=\"alt\"\n[other]\nname=\"alt\"");
        Check(Apply("reticulating-splines") && Get("data/multiplayer-client.cfg") == "[client]\ntoken=\"test\"\nname=\"Alpha_42\"\n[other]\nname=\"alt\"", "Godot erhält Token und andere Abschnitte");
        Check(!Apply("pummel-party"), "Pummel Party ohne lokalen Modus unberührt");
        Put("PummelParty_Data/Plugins/local_save.txt", "");
        Check(Apply("pummel-party") && Get("PummelParty_Data/Plugins/settings/account_name.txt") == name, "Pummel Party lokal");
        const string currentPummel = "PummelParty_Data/Plugins/x86_64/steam_settings/settings/";
        Put(currentPummel + "language.txt", "test");
        name = "Player_2";
        Check(Apply("pummel-party") && Get(currentPummel + "account_name.txt") == name &&
            Get(currentPummel + "language.txt") == "test" && Get("PummelParty_Data/Plugins/settings/account_name.txt") == "Alpha_42",
            "Pummel Party 1.12.1j verwendet den neuen Profilordner");
        name = "Alpha_42";
        Check(!Apply("blur") && !File.Exists(PathOf("Driver")), "Blur ohne Namensmodul");
        Put("DINPUT8.dll", "probe");
        Check(Apply("blur") && File.ReadAllBytes(PathOf("Driver")).SequenceEqual(Encoding.ASCII.GetBytes(name)),
            "Blur schreibt den Fahrernamen ohne Zeilenumbruch");
        const string dogs = "C-Dogs SDL/players.cnf";
        Check(Apply("cdogs-sdl") && JsonNode.Parse(Get(dogs))!["PlayerTemplates"]![0]!["Face"]!.ToString() == "Jones", "C-Dogs erste Vorlage");
        Put(dogs, """{"Version":4,"PlayerTemplates":[{"Name":"Jones","Hair":"Red"},{"Name":"Ice"}]}""");
        Check(Apply("cdogs-sdl") && Get(dogs).Contains("""{"Name":"Alpha_42","Hair":"Red"},{"Name":"Ice"}"""), "C-Dogs Zweitspieler und Aussehen unverändert");
        const string kart = "supertuxkart/config-0.10/players.xml";
        var xml = """<players version="1"><current player="old"/><player name="old" unique-id="2"><story/></player><player name="other"/></players>""";
        Put(kart, xml);
        Check(Apply("supertuxkart") && Get(kart) == xml.Replace("old", name), "SuperTuxKart aktuelle Auswahl und Fortschritt");
        Put(kart, xml.Replace("unique-id", "saved-session=\"true\" unique-id"));
        Check(!Apply("supertuxkart") && Get(kart).Contains("name=\"old\""), "Online-Profil unberührt");
        Put("profiles/one/profile.ini", "[Game]\nPlayerName1 = \"Foo\"\nPlayerName2 = \"Bar\"");
        Put("profiles/two/profile.ini", "[Game]\nPlayerName1 = \"Other\"");
        Check(!Apply("rvgl"), "RVGL bei mehrdeutiger Auswahl übersprungen");
        Put("rvgl.ini", "[Frontend]\nDefaultProfile = \"ONE\"");
        Check(Apply("rvgl") && Get("profiles/one/profile.ini").EndsWith("PlayerName1 = \"Alpha_42\"\nPlayerName2 = \"Bar\"")
            && Get("profiles/two/profile.ini").EndsWith("\"Other\""), "RVGL nur Spieler 1 im Standardprofil");
        Put("profiles/one/profile.ini", "[Game]\nPlayerName1 = \"Foo\"\nPlayerName2 = \"Bar\"");
        Put("profiles/rvgl.ini", "[Frontend]\nDefaultProfile = \"TWO\"");
        Check(Apply("rvgl") && Get("profiles/two/profile.ini").EndsWith("\"Alpha_42\"")
            && Get("profiles/one/profile.ini").Contains("\"Foo\""), "RVGL bevorzugt den tatsächlichen Konfigurationspfad");

        Put("Data/Var/DefaultPlayer.var", "Serious Sam");
        Check(Apply("serious-sam-first-encounter") && Get("Data/Var/DefaultPlayer.var") == name, "Serious Sam Standardname");
        const string sam = "Players/Player0.plr";
        Put(sam, "invalid");
        Check(!Apply("serious-sam-second-encounter") && Get(sam) == "invalid", "Unbekanntes Binärprofil bleibt unverändert");
        byte[] tail = [..BitConverter.GetBytes(2), .."AB"u8, ..Enumerable.Range(1, 48).Select(i => (byte)i)];
        File.WriteAllBytes(PathOf(sam), [.."PLC4"u8, ..BitConverter.GetBytes(3), .."old"u8, ..tail]);
        Check(Apply("serious-sam-second-encounter") && File.ReadAllBytes(PathOf(sam)).SequenceEqual(
            new byte[] { 80, 76, 67, 52 }.Concat(BitConverter.GetBytes(name.Length)).Concat(Encoding.ASCII.GetBytes(name)).Concat(tail)),
            "PLC4 erhält Team, GUID und Aussehen");

        foreach (var id in new[] { "ut99", "ut2004" })
        {
            var system = id == "ut99" ? "UnrealTournament.ini" : "UT2004.ini";
            var ini = "System/" + system;
            string[] templates = ["System/User.ini", ini];
            var game = new Game(id, id, "1.0.0", "Game.exe", Settings: templates, Templates: templates);
            Put("source/Game.exe", "dummy");
            Put("source/System/User.ini", "[DefaultPlayer]\r\nName={Player}\r\n");
            Put("source/" + ini, "[URL]\nName={Player}\n");
            Package.Write(PathOf("source/lanlib.json"), game);
            var file = PathOf(id + ".zip");
            ZipFile.CreateFromDirectory(PathOf("source"), file);
            Release item;
            using (var stream = File.OpenRead(file)) item = Package.Inspect(stream);
            Directory.CreateDirectory(Path.GetDirectoryName(lib.Archive(item))!);
            File.Move(file, lib.Archive(item));
            lib.GameNickname = "Old";
            await lib.Install(item, null, false, _ => {}, default);
            var app = lib.List()[id];
            string User() => Path.Combine(lib.Folder(app), "System/User.ini");
            Check(File.ReadAllText(User()).Contains("Name=Old"), id + " Erstinstallation");
            File.WriteAllBytes(User(), Encoding.Latin1.GetBytes("[DefaultPlayer]\r\nName=Old\r\nSkin=Grün\r\n"));
            lib.GameNickname = name;
            Check(lib.ApplyNickname(app).Success && File.ReadAllText(User(), Encoding.Latin1).Contains("Name=Alpha_42\r\nSkin=Grün")
                && File.ReadAllText(Path.Combine(lib.Folder(app), ini)).Contains("Name=Alpha_42"), id + " beide INIs und ANSI");
            var before = File.GetLastWriteTimeUtc(User());
            Check(lib.ApplyNickname(app).Success && File.GetLastWriteTimeUtc(User()) == before &&
                File.ReadAllText(User() + ".lanlib.bak", Encoding.Latin1).Contains("Name=Old"), id + " idempotent mit Sicherung");
            lib.GameNickname = "NewName";
            await lib.Install(item, null, false, _ => {}, default);
            Check(!lib.ApplyNickname(app).Success, id + " veraltete Installation abgelehnt");
            app = lib.List()[id];
            Check(File.ReadAllText(User(), Encoding.Latin1).Contains("Name=NewName\r\nSkin=Grün"), id + " Reparatur nach Übernahme der Einstellungen");
        }
    }
}
