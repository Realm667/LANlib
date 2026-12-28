using LANlib;
using System.Net.Http.Json;

static class Features
{
    static void Check(bool success, string label)
    {
        if (!success) throw new Exception(label);
        Console.WriteLine("OK  " + label);
    }

    public static void Filters(Release game)
    {
        var filter = new GameFilter(Players: 8, Genre: "demo", Teams: 1, Storage: 2, Internet: false);
        Check(filter.Matches(game, false, true) && !(filter with { Players = 9 }).Matches(game, false, true)
            && !filter.Matches(game, false, false)
            && !(filter with { Controller = false }).Matches(game, false, true)
            && !new GameFilter(MaxGB: 0.001m).Matches(game, false, true), "Kombinierte Filter, Grenzen und offene Metadaten");
        Check(SystemChecks.Inspect().Length >= 10 && !SystemChecks.Known("unknown"), "Windows-Laufzeitprüfung");
        var setups = SystemChecks.Inspect().Select(c => SystemChecks.SetupId(c.Id, 26100)).ToArray();
        Check(setups.Count(id => id == "runtime-directx") == 6 && setups.Count(id => id == "runtime-openal") == 2 &&
            setups.Contains("runtime-vc14-x64") && setups.Contains("runtime-vc14-x86") && setups.Contains("runtime-physx") &&
            SystemChecks.SetupId("directplay", 28000) == null && SystemChecks.SetupId("net35", 27999) == null &&
            SystemChecks.SetupId("net35", 28000) == "runtime-net35-26h1", "Gemeinsame Setups und Windows-Features nach Build");
        Release? Find(string id) => id is "runtime-directx" or "runtime-openal" or "runtime-physx" or
            "runtime-vc14-x64" or "runtime-vc14-x86" or "runtime-net35-26h1"
            ? game with { Game = game.Game with { Id = id } } : null;
        var missing = SystemChecks.Inspect().Select(c => c with { Present = c.Id is "net35" or "net48" or "directplay" }).ToArray();
        var plan = SystemChecks.MissingSetups(missing, 26100, Find);
        Check(plan.Length == 5 && plan.Sum(s => s.Components.Length) == 11 &&
            plan.Single(s => s.Package.Game.Id == "runtime-directx").Components.Length == 6 &&
            plan.Single(s => s.Package.Game.Id == "runtime-openal").Components.Length == 2,
            "Sammelinstallation gruppiert elf fehlende Komponenten in fünf Setups");
        Check(SystemChecks.IsPhysXRuntime("test", "NVIDIA PhysX-Systemsoftware 9.26.0904", null) &&
            SystemChecks.IsPhysXRuntime("test", "NVIDIA PhysX System Software 9.23.1019", null) &&
            SystemChecks.IsPhysXRuntime("test_Display.PhysX", "NVIDIA PhysX", "NVIDIA Corporation") &&
            !SystemChecks.IsPhysXRuntime("test", "NVIDIA PhysX Legacy System Software", null) &&
            !SystemChecks.IsPhysXRuntime("test", "NVIDIA PhysX SDK", "NVIDIA Corporation"),
            "PhysX-Systemsoftware über deutschen oder englischen Namen und NVIDIA-Kennung erkannt");
        var remaining = SystemChecks.MissingSetups(missing.Select(c => c.Id == "physx" ? c with { Present = true } : c), 26100, Find);
        Check(remaining.Length == 4 && remaining.Sum(s => s.Components.Length) == 10 &&
            remaining.All(s => s.Package.Game.Id != "runtime-physx"), "Vorhandenes PhysX übersprungen, restliche Setups eingeplant");
        Check(SystemChecks.VersionAlreadyInstalled(1638) && SystemChecks.VersionAlreadyInstalled(unchecked((int)0x80070666)) &&
            !SystemChecks.VersionAlreadyInstalled(1602) && !SystemChecks.VersionAlreadyInstalled(1603) &&
            !SystemChecks.VersionAlreadyInstalled(1223), "Versionskonflikt von Abbruch und Installationsfehler unterschieden");
        Component[] mixed = [new("net35", "", false), new("directplay", "", false), new("physx", "", null),
            new("vc14-x64", "", true), new("net48", "", false)];
        Check(SystemChecks.MissingSetups(mixed, 26100, Find).Length == 0 &&
            SystemChecks.MissingSetups(mixed, 28000, Find).Single().Package.Game.Id == "runtime-net35-26h1",
            "Keine Sammelinstallation bei unklarem Status, vorhandenem Systembestand oder fehlendem Setup");
    }

    public static async Task Storage(Library lib, Release item)
    {
        DiskGame Row() => lib.Storage([item]).Single();
        var original = Row();
        lib.Remove(original, Removal.Installation);
        Check(lib.List().Count == 0 && File.Exists(lib.Archive(item)) && Row().Saved != null, "Installation entfernt, Archiv und Sicherung erhalten");
        await lib.Install(item, null, false, _ => {}, default);
        var app = lib.List().Single().Value;
        Check(File.ReadAllText(Path.Combine(lib.Folder(app),"scores/best.txt")) == "230", "Spielstand nach Neuinstallation");
        bool blocked = false;
        try { lib.Remove(original, Removal.Everything, true); } catch (IOException) { blocked = true; }
        Check(blocked, "Veraltete Löschanfrage abgewiesen");
        var archive = lib.Archive(item);
        var other = Path.Combine(Path.GetDirectoryName(archive)!, new string('b', 64) + ".zip");
        File.Copy(archive, other);
        lib.Remove(Row(), Removal.InstallationAndArchive);
        Check(lib.List().Count == 0 && !File.Exists(archive) && !File.Exists(archive + ".json") &&
            File.Exists(other) && Row().Saved != null, "Deinstallation löscht nur das gewählte Versionspaket");
        File.Move(other, archive);
        await lib.Install(item, null, false, _ => {}, default);
        app = lib.List().Single().Value;
        Check(File.ReadAllText(Path.Combine(lib.Folder(app),"scores/best.txt")) == "230",
            "Gesicherter Spielstand nach Deinstallation mit Paketlöschung");
        lib.Remove(Row(), Removal.Archive, hash: item.Hash);
        Check(!File.Exists(lib.Archive(item)) && File.Exists(Path.Combine(lib.Folder(app), item.Game.Exe)), "Archiv separat entfernt");
        lib.Remove(Row(), Removal.Everything);
        Check(Row().Saved != null && Row().App == null, "Vollständig entfernen mit Datenerhalt");
        lib.Remove(Row(), Removal.Everything, true);
        Check(lib.Storage([item]).Length == 0, "Explizites Löschen der Sicherung");
    }

    public static async Task Packages(string root, string id)
    {
        var lib = new Library(root);
        var files = Directory.GetFiles("dist/Spiele", id + ".lanlib.zip");
        foreach (var file in files.Order())
        {
            using var stream = File.OpenRead(file);
            var item = Package.Inspect(stream);
            var details = Sidecar.Read(file, item);
            item = item with { Details = details };
            var local = lib.Archive(item);
            Directory.CreateDirectory(Path.GetDirectoryName(local)!);
            File.Copy(file, local);
            await lib.Install(item, null, false, _ => {}, default);
            var folder = lib.Folder(lib.List()[item.Game.Id]);
            Check(details.Screenshots.Length >= 2 && item.Game.Executables.All(e => File.Exists(Path.Combine(folder, e))), item.Label + " · Prüfung, Galerie, Installation und EXE · " + folder);
            bool Exists(string path) => File.Exists(Path.Combine(folder, path));
            if (item.Game.Id is "serious-sam-first-encounter" or "serious-sam-second-encounter")
                Check(Exists("Bin/SeriousSam.exe") && Exists("Bin/DedicatedServer.exe")
                    && Exists("LICENSE-SeriousSamClassic-VK.txt") && item.Game.Launchers?.Count == 2,
                    "Serious Sam mit Spiel, Server und Lizenz");
            if (item.Game.Id == "goldeneye-source")
                Check(Exists("SteamLaunch.exe") && Exists("steam-launch.json") && Exists("gesource/gameinfo.txt")
                    && Exists("gesource/maps/ge_archives.bsp") && item.Game.ProfileArguments?["Dedicated Server"].Single() == "server",
                    "GoldenEye: Source mit Karten und Serverprofil");
            if (item.Game.Id == "counter-strike-source")
                Check(Exists("SteamLaunch.exe") && Exists("steam-launch.json") && Exists("cstrike/gameinfo.txt")
                    && Directory.EnumerateFiles(Path.Combine(folder, "cstrike/custom"), "*.bsp", SearchOption.AllDirectories).Any(),
                    "Counter-Strike: Source mit Custom Maps");
            if (item.Game.Id == "supertuxkart")
                Check(Exists("build-x86_64/bin/supertuxkart.exe") && Directory.Exists(Path.Combine(folder, "data")),
                    "SuperTuxKart mit Spieldaten");
            if (item.Game.Id == "devilutionx")
            {
                var game = item.Game;
                Check(game.ProfileArguments?["Diablo"].Single() == "--diablo" &&
                    game.ProfileArguments["Diablo: Hellfire"].Single() == "--hellfire" &&
                    new[] { "devilutionx", "diabdat", "hellfire", "hfmonk", "hfmusic", "hfvoice" }.All(n => Exists(n + ".mpq"))
                    && !Exists("version.ini") && Directory.Exists(Path.Combine(folder, "saves")), "Diablo und Hellfire mit getrennten Startparametern");
            }
            if (item.Game.Id == "pummel-party")
            {
                var profile = item.Game.Preferences.Single();
                Check(Exists("PummelParty_Data/globalgamemanagers") && Exists("UnityPlayer.dll") &&
                    !Exists("version.ini") && !Directory.EnumerateFiles(Path.Combine(folder, profile)).Any(),
                    "Pummel Party ohne fremde Konto- oder Netzwerkeinstellungen");
                lib.GameNickname = "Test_42";
                Check(lib.ApplyNickname(lib.List()[item.Game.Id]).Success &&
                    File.ReadAllText(Path.Combine(folder, profile, "account_name.txt")) == "Test_42",
                    "Pummel Party übernimmt den LANlib-Spielernamen");
                lib.GameNickname = null;
            }
            if (item.Game.Id == "openhv")
                Check(Exists("OpenHV.exe") && Exists("OpenRA.Server.exe") && Exists("mods/hv/mod.yaml")
                    && item.Game.ProfileArguments?["Dedicated Server (LAN)"].Contains("Server.AdvertiseOnline=False") == true,
                    "OpenHV mit LAN-Serverprofil und Spieldaten");
            if (item.Game.Id == "q3rally")
            {
                var game = item.Game;
                var cfg = File.ReadAllText(Path.Combine(folder, "baseq3r/lanlib_racing.cfg"));
                Check(game.Inbound && game.Launchers?["Dedicated Server (LAN)"] == "q3rally-server.x86_64.exe" &&
                    game.ProfileArguments?["Spielen"].Contains("UserData") == true &&
                    game.ProfileArguments["Dedicated Server (LAN)"].SequenceEqual(
                        ["+set", "fs_homepath", "ServerData", "+set", "dedicated", "1", "+set", "net_port", "27960", "+exec", "lanlib_racing.cfg"]) &&
                    Exists("baseq3r/pak0.pk3") && Exists("baseq3r/qvms.pk3") && Exists("COPYING-engine.txt") &&
                    Exists("ServerData/baseq3r/q3config_server.cfg") && !Exists("UserData/qkey") &&
                    !File.ReadAllText(Path.Combine(folder, "UserData/baseq3r/q3config.cfg")).Contains("{Player}") &&
                    cfg.Contains("q3r_country01") && cfg.Contains("set sv_ladderEnabled 0") && cfg.Contains("sv_maxClients 8"),
                    "Q3Rally mit getrennten Profilen, LAN-Rennen und lokaler Spielerkonfiguration");
            }
            if (item.Game.Id == "jazz-jackrabbit-2")
            {
                var game = item.Game;
                var cfg = File.ReadAllText(Path.Combine(folder, "Jazz2.Server.config"));
                using var server = System.Text.Json.JsonDocument.Parse(cfg);
                var options = server.RootElement;
                Check(game.Inbound && game.Launchers?["LAN beitreten"] == "JazzJoin.exe" &&
                    game.Launchers["Dedicated Server (LAN)"] == "Jazz2.Server.exe" &&
                    game.ProfileArguments?["Spielen"].SequenceEqual(["/config", "Jazz2.config"]) == true &&
                    game.ProfileArguments["Dedicated Server (LAN)"].SequenceEqual(["Jazz2.Server.config", "/config", "Host.config"]) &&
                    options.GetProperty("IsPrivate").GetBoolean() && options.GetProperty("ServerPort").GetInt32() == 7438 &&
                    options.GetProperty("Playlist").EnumerateArray().All(level => Exists($"Source/{level.GetProperty("LevelName").GetString()}.j2l")) &&
                    Exists("Source/Anims.j2a") && Exists("Source/Secretf.j2e") && Exists("Source/Xmas99.j2e") &&
                    !Exists("Jazz2.config") && !Exists("Host.config") && !Exists("Cache/Source.idx"),
                    "Jazz² mit beiden Erweiterungen, lokalem Profil und privater LAN-Playlist");
            }
            if (item.Game.Id == "speedrunners")
            {
                var lan = File.ReadAllText(Path.Combine(folder, "steam_settings/configs.main.ini"));
                var user = File.ReadAllText(Path.Combine(folder, "steam_settings/configs.user.ini"));
                Check(item.Game.Inbound && Exists("SpeedRunners.exe") && Exists("Content/Localisation/german.txt") &&
                    Exists("Microsoft.Xna.Framework.Game.dll") && Exists("steam_api.dll") && Exists("GBE-LICENSE.txt") &&
                    File.ReadAllText(Path.Combine(folder, "steam_appid.txt")).Trim() == "207140" &&
                    lan.Contains("disable_lan_only=0") && lan.Contains("disable_networking=0") &&
                    lan.Contains("listen_port=47584") && user.Contains("local_save_path=./UserData") &&
                    !user.Contains("{Player}") && !user.Contains("account_steamid=") &&
                    !Exists("UserData/settings/configs.user.ini") && !Exists("steam_emu.ini") && !Exists("unins000.exe"),
                    "SpeedRunners mit LAN-Suche und eigenem Profil pro Installation");
            }
            if (item.Game.Id == "minecraft")
            {
                var game = item.Game;
                var args = File.ReadAllText(Path.Combine(folder, "Minecraft.args"));
                Check(game.Inbound && game.Exe == "runtime/bin/javaw.exe" &&
                    game.Arguments?.SequenceEqual(["@Minecraft.args"]) == true &&
                    Exists("versions/1.19.1/1.19.1.jar") && Exists("assets/indexes/1.19.json") &&
                    Exists("start/lanlib/LANlibMinecraft.class") && args.Contains("lanlib.LANlibMinecraft") &&
                    args.Split('"')[1].Split(';').Skip(1).All(Exists) &&
                    !File.ReadAllText(Path.Combine(folder, "Spieler.txt")).Contains("{Player}") &&
                    !Exists("TLauncher.exe") && !Exists("launcher_accounts.json") && !Exists("servers.dat"),
                    "Minecraft 1.19.1 mit lokaler Java-Laufzeit und ohne fremde Konten oder Serverlisten");
            }
            if (item.Game.Id == "duck-game")
            {
                var path = Path.Combine(folder, "SteamConfig.ini");
                var original = File.ReadAllText(path);
                var previous = lib.GameNickname;
                try
                {
                    lib.GameNickname = "Duck_42";
                    Check(lib.ApplyNickname(lib.List()[item.Game.Id]).Success &&
                        File.ReadAllText(path).Contains("PlayerName = Duck_42") && original.Contains("SaveType = 0") &&
                        !original.Contains("{Player}") && Exists("Microsoft.Xna.Framework.Game.dll") && Exists("DGSteam.dll") &&
                        !Directory.Exists(Path.Combine(folder, "Profile")), "Duck Game mit LANlib-Namen und lokalem XNA");
                }
                finally { lib.GameNickname = previous; }
            }
            if (item.Game.Id == "trackmania-united-forever")
            {
                var game = item.Game;
                Check(game.Exe == "TmForever.exe" && game.Inbound && game.Launchers?.Count == 2 &&
                    game.Launchers["Spielen"] == game.Exe && game.Launchers["Einstellungen"] == "TmForeverLauncher.exe" &&
                    game.Arguments?.SequenceEqual(["/useexedir", "/userdir=UserData/Platz1"]) == true &&
                    game.ProfileArguments?.Count == 1 && game.ProfileArguments["Spielen"].SequenceEqual(["/silent"]) &&
                    game.UserData.Contains("UserData"), "United Forever mit gemeinsamem Profilpfad für Spiel und Launcher");
                Check(new[] { "Alpine", "Bay", "Coast", "Island", "Rally", "Speed", "Stadium" }
                    .All(name => Exists($"Packs/{name}.pak")) &&
                    Directory.EnumerateFiles(Path.Combine(folder, "GameData/Tracks/Campaigns/United"),
                        "*.Challenge.Gbx", SearchOption.AllDirectories).Any(),
                    "United Forever mit sieben Umgebungen und United-Kampagne");
                Check(Exists("UserData/Platz1/Config/Default.SystemConfig.Gbx") &&
                    Directory.EnumerateFiles(Path.Combine(folder, "UserData"),
                        "*", SearchOption.AllDirectories).Count() == 1 &&
                    File.ReadAllLines(Path.Combine(folder, "Nadeo.ini")).Any(line => line.Equals("Key=ask", StringComparison.OrdinalIgnoreCase)) &&
                    !Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Any(path =>
                        Path.GetFileName(path).ToLowerInvariant() is "serial-key.txt" or "key.txt" or "pkey.dat") &&
                    !Exists("version.ini"), "Keine Spielerprofile oder separaten Schlüsseldateien");
            }
            if (item.Game.Id == "cdogs-sdl")
                Check(item.Game.Launchers?.Count == 2 && Exists("bin/cdogs-sdl.exe") && Exists("bin/cdogs-sdl-editor.exe")
                    && item.Game.WorkingDirectory == "bin" && Exists("graphics/font.json")
                    && Exists("bin/SDL2.dll") && Exists("data/guns.json") && Exists("doc/COPYING.GPL")
                    && Directory.EnumerateFiles(Path.Combine(folder, "missions"), "*", SearchOption.AllDirectories).Any()
                    && !Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Any(f =>
                        Path.GetExtension(f) is ".eti" or ".ps1" or ".cmd" || Path.GetFileName(f) == "version.ini"),
                    "C-Dogs SDL mit Editor, Kampagnen und Lizenz ohne Hilfsskripte oder ETI-Dateien");
            if (item.Game.Id == "openra")
                Check(item.Game.Launchers?.Count == 3 && !Exists("Support/settings.yaml") && !Exists("version.ini")
                    && Exists("Support/Content/ra/v2/hires.mix") && Exists("Support/Content/cnc/conquer.mix")
                    && Exists("Support/Content/d2k/DATA.R8"), "Drei OpenRA-Profile und Spieldaten");
            if (item.Game.Id == "reticulating-splines")
                Check(Exists("data/settings.cfg") && Exists("data/pack/sc2000/Windows/graphics/pack.json"), "Originalgrafik und Konfiguration");
            if (item.Game.Id == "open1602")
                Check(Exists("gamefiles/figuren.cod") && !Exists("gamefiles/Game.dat") && !Exists("gamefiles/unins000.exe"), "Spielinhalte ohne benutzerspezifische Konfiguration");
        }
        Check(files.Length > 0 && lib.List().Count == files.Length, "Alle ausgewählten Spiele installiert");
    }
}
