using LANlib;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Xml.Linq;
using System.Security.Cryptography;
using System.Windows.Media.Imaging;

static void Check(bool success, string label)
{
    if (!success) throw new Exception(label);
    Console.WriteLine("OK  " + label);
}
var root = Path.GetFullPath(".test/" + Guid.NewGuid().ToString("N"));
if (args.Contains("--profiles"))
{
    ProfileChecks.Run(root, Check);
    return;
}
if (args.Contains("--internet"))
{
    await InternetChecks.Run(root);
    return;
}
if (args.Contains("--window"))
{
    await WindowChecks.Run(root);
    return;
}
if (args.Contains("--copies"))
{
    await CopyChecks.Run(root);
    return;
}
if (args is ["--lancade" or "--lancade-launch", var desktopZip, var desktopVersion])
{
    await LancadeChecks.Run(root, desktopZip, desktopVersion, args[0] == "--lancade-launch");
    return;
}
if (args.Contains("--updates"))
{
    await UpdateChecks.Run(root, args[Array.IndexOf(args, "--updates") + 1], args.Contains("--online"));
    return;
}
if (args.Contains("--names"))
{
    await GameNameChecks.Run(root);
    if (args.Contains("--catalog"))
        GameNameChecks.Catalog(root, args[Array.IndexOf(args, "--catalog") + 1]);
    return;
}
if (args.Contains("--login"))
{
    await DashboardChecks.Run();
    return;
}
if (args.Contains("--games"))
{
    var package = args.Contains("--id") ? args[Array.IndexOf(args, "--id") + 1] :
        args.Contains("--pummel") ? "pummel-party" :
        args.Contains("--diablo") ? "devilutionx" :
        args.Contains("--cdogs") ? "cdogs-sdl" :
        args.Contains("--trackmania") ? "trackmania-united-forever" :
        args.Contains("--openhv") ? "openhv" : "*";
    await Features.Packages(root, package);
    return;
}
await ScriptLaunchChecks.Run(root);
var packages = Directory.CreateDirectory(Path.Combine(root, "packages")).FullName;
var data = Path.Combine(root, "data");
var sample = Directory.CreateDirectory(Path.Combine(root, "sample")).FullName;
var stub = Path.Combine(root, "stub.cs");
File.WriteAllText(stub, "class Stub { static void Main() { System.Threading.Thread.Sleep(90000); } }");
var compiler = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Microsoft.NET/Framework64/v4.0.30319/csc.exe");
using (var processFixture = Process.Start(new ProcessStartInfo(compiler)
{
    UseShellExecute = false, CreateNoWindow = true,
    ArgumentList = { "/nologo", "/target:winexe", "/out:" + Path.Combine(sample, "Signal.exe"), stub }
})!)
{
    await processFixture.WaitForExitAsync();
    Check(processFixture.ExitCode == 0, "Isoliertes Testprogramm erstellt");
}
string Sample(string version)
{
    var dir = Path.Combine(root, version);
    File.WriteAllText(Path.Combine(sample, "options.ini"), "version=" + version + "\ncomputer={Computer}");
    Package.Write(Path.Combine(sample, "lanlib.json"), new Game("signal", "Signal", version, "Signal.exe",
        Saves: ["scores"], Settings: ["options.ini"], Templates: ["options.ini"]));
    Package.Pack(sample, dir);
    return Path.Combine(dir, "signal.lanlib.zip");
}
var first = Sample("1.0.0");
var update = Sample("1.1.0");
File.Copy(first, Path.Combine(packages, Path.GetFileName(first)));
File.Copy(update, Path.Combine(packages, "new.part"));
bool staging = args.Contains("--stage") || args.Contains("--runtime");
string runtime = args.Contains("--runtime") ? Path.GetFullPath(args[Array.IndexOf(args, "--runtime") + 1]) :
    staging ? Path.GetFullPath(".test/publish") : @"G:\LANlib";
var serverExe = Path.Combine(runtime, staging ? "Server" : "", "LANlib.Server.exe");
var clientExe = Path.Combine(runtime, "client", "LANlib.exe");
Check(File.Exists(serverExe) && File.Exists(clientExe), "Beide Testprogramme vorhanden");
var content = Directory.CreateDirectory(Path.Combine(root, "fixture")).FullName;
var profileRoot = Directory.CreateDirectory(Path.Combine(root, "profile")).FullName;
var nextVersion = new Version(Updates.Current.Major, Updates.Current.Minor, Updates.Current.Build + 1);
Check(ClientProfile.For(profileRoot, Updates.Current) == new ClientProfile("", "games") &&
    ClientProfile.For(profileRoot, nextVersion) == new ClientProfile("", "games"), "Normales Profil bleibt bei Updates erhalten");
File.WriteAllText(Path.Combine(profileRoot, "LANlib.test"), "");
var testProfile = ClientProfile.For(profileRoot, Updates.Current);
var nextProfile = ClientProfile.For(profileRoot, nextVersion);
Check(testProfile.Suffix != nextProfile.Suffix && testProfile.Games != nextProfile.Games &&
    testProfile == ClientProfile.For(profileRoot, Updates.Current), "Frisches Testprofil und leere Bibliothek nur bei Versionswechsel");
ProfileChecks.Run(root, Check);
var estimate = new DownloadEstimate();
estimate.Report(5000, 0);
Check(estimate.Remaining(1000, 0).Contains("berechnet"), "Noch keine Geschwindigkeit beim Fortsetzen");
estimate.Report(5200, 2000);
Check(estimate.Remaining(750, 2000) == "Noch ca. 00:00:08", "Restzeit ohne bereits lokal vorhandene Bytes");
Check(estimate.Remaining(9000000, 2000) == "Noch ca. 25:00:00", "Restzeit über 24 Stunden");
estimate.BeginFile();
estimate.Report(0, 22000);
estimate.Report(100, 23000);
Check(estimate.Remaining(600, 23000) == "Noch ca. 00:00:06", "Paketwechsel ohne Prüf- und Installationszeit");
Check(estimate.Remaining(600, 54000).Contains("berechnet"), "Keine veraltete Restzeit bei Stillstand");
Check(estimate.Remaining(0, 54000).Contains("abgeschlossen"), "Keine Restzeit nach Abschluss");
estimate.Reset();
Check(estimate.Remaining(600, 24000).Contains("berechnet"), "Neue Warteschlange startet ohne alte Messwerte");
File.WriteAllBytes(Path.Combine(content, "test.exe"), RandomNumberGenerator.GetBytes(18 * 1024 * 1024));
Package.Write(Path.Combine(content, "lanlib.json"), new Game("probe", "Probe", "1.0.0", "test.exe"));
Package.Pack(content, packages);
string sidecar = Path.Combine(packages, "probe.lanlib", "metadata.xml");
var xml = XElement.Load(sidecar);
var probePath = Path.Combine(packages, "probe.lanlib.zip");
Check(xml.Element("Logo")?.Value == "" && Sidecar.Parse(probePath, xml).Logo == null, "Logo ist anfangs optional");
Check(Sidecar.Parse(probePath, xml).TitleArt == "titleart.png", "Neue Pakete verwenden die Titelgrafik");
var legacyArt = new XElement(xml);
legacyArt.SetElementValue("TitleArt", "titel.png");
Check(Sidecar.Parse(probePath, legacyArt).TitleArt == "titleart.png", "Titelgrafik ersetzt veralteten Cover-Verweis");
legacyArt.SetElementValue("TitleArt", "fehlt.jpg");
legacyArt.SetElementValue("Logo", "altes-logo.jpg");
legacyArt.Element("Screenshots")!.Add(new XElement("Image", "fehlt.png"));
var artworkWithMissingShot = Sidecar.Parse(probePath, legacyArt);
Check(artworkWithMissingShot.TitleArt == "titleart.png" && artworkWithMissingShot.Logo == null &&
    artworkWithMissingShot.Screenshots.Contains("fehlt.png"),
    "Titelgrafik und Logo verwenden nur die vorgesehenen Namen");
var legacyPath = Path.Combine(packages, "legacy-art.lanlib.zip");
Directory.CreateDirectory(Sidecar.Folder(legacyPath));
File.Copy("Client/Assets/Room.png", Path.Combine(Sidecar.Folder(legacyPath), "titel.png"));
Check(Sidecar.Parse(legacyPath, legacyArt).TitleArt == "", "Veraltetes Cover wird nicht als Titelgrafik gelesen");
legacyArt.SetElementValue("Website", "https://example.com/");
legacyArt.Element("ImportantInfo")?.Remove();
var noInfo = Sidecar.Parse(probePath, legacyArt);
Check(noInfo.ImportantInfo == null, "Alte Pakete ohne wichtigen Hinweis");
legacyArt.SetElementValue("ImportantInfo", "  F10\nRaum öffnen & beitreten  ");
var withInfo = Sidecar.Parse(probePath, legacyArt);
Check(withInfo.ImportantInfo == "F10\nRaum öffnen & beitreten" && withInfo.Revision != noInfo.Revision,
    "Mehrzeilige Information und geänderte Katalogrevision");
legacyArt.SetElementValue("ImportantInfo", " \n  ");
Check(Sidecar.Parse(probePath, legacyArt).ImportantInfo == null, "Leere Hinweise ausblenden");
Check(Sidecar.Parse(probePath, legacyArt).Website == "https://example.com/", "Offizielle Website in den Spieldetails");
xml.Element("Logo")!.Remove();
Check(Sidecar.Parse(probePath, xml).Logo == null, "Alte Pakete ohne Logo bleiben lesbar");
xml.SetElementValue("Logo", "../fremd.png");
try { Sidecar.Parse(probePath, xml); throw new Exception("Fremder Logopfad akzeptiert"); }
catch (InvalidDataException) { }
var logoFile = Path.Combine(Sidecar.Folder(probePath), "logo.png");
File.Copy("Client/Assets/Room.png", logoFile);
xml.SetElementValue("Logo", "logo.png");
var withLogo = Sidecar.Parse(probePath, xml);
using (var previews = new TilePreviews())
{
    var jpeg = await previews.Get(probePath, "test", withLogo, default);
    Check(jpeg != null && ReferenceEquals(jpeg, await previews.Get(probePath, "test", withLogo, default)),
        "Unveränderte Vorschau im Servercache");
    var changed = withLogo with { Revision = "new", Logo = null };
    var background = await previews.Get(probePath, "test", changed, default);
    Check(background != null && !background.SequenceEqual(jpeg!), "Neue Bildrevision ersetzt Vorschau mit Logo");
    Check(await previews.Get(probePath, "test", changed with { Revision = "empty", TitleArt = "" }, default) == null,
        "Keine Kachel ohne Bilddateien");
}
File.SetLastWriteTimeUtc(logoFile, File.GetLastWriteTimeUtc(logoFile).AddMinutes(-1));
Check(withLogo.Revision != Sidecar.Parse(probePath, xml).Revision, "Geändertes Logo erneuert den Bildcache");
Check((string?)xml.Element("Status") == "Offen", "Neue Spiele starten mit Status Offen");
xml.Element("Status")!.Remove();
Check(Sidecar.ReadStatus(xml) == GameStatus.Offen, "Bestehende Pakete ohne Status sind offen");
xml.SetElementValue("Status", "Defekt");
Check(Sidecar.ReadStatus(xml) == GameStatus.Defekt, "Status Defekt wird gelesen");
xml.SetElementValue("Status", "Funktioniert");
xml.SetElementValue("Genre", "Demo");
xml.SetElementValue("ImportantInfo", "F10\nRaum öffnen & beitreten");
xml.SetElementValue("PlayersMin", 2);
xml.SetElementValue("PlayersMax", 8);
xml.SetElementValue("Team", true);
xml.SetElementValue("Internet", false);
xml.SetElementValue("Favorite", true);
xml.Save(sidecar);
Package.Write(Path.Combine(content, "lanlib.json"), new Game("probe", "Probe", "1.1.0", "test.exe"));
Package.Pack(content, packages);
Check((string?)XElement.Load(sidecar).Element("Version") == "1.1.0", "Stabiler Ordner beim Update");
var process = new ProcessStartInfo(serverExe)
{
    UseShellExecute = false, CreateNoWindow = true,
    ArgumentList = { packages, "--local", data }
};
using var server = Process.Start(process)!;
try
{
    var pin = Path.Combine(data, "Fingerprint.txt");
    var endpoint = Path.Combine(data, "endpoint.json");
    for (int i = 0; i < 240 && !File.Exists(endpoint) && !server.HasExited; i++) await Task.Delay(500);
    Check(File.Exists(endpoint), "Eigener lokaler Testport");
    var connection = await Connection.Discover(Package.Read<string>(endpoint));
    Check(connection.Fingerprint == File.ReadAllText(pin), "TLS-Fingerabdruck");
    Release[] releases = [];
    for (int i = 0; i < 50; i++)
    {
        try { releases = await connection.Catalog(); break; }
        catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable) { await Task.Delay(200); }
    }
    var baseline = CatalogCache.Refresh(null, releases);
    Check(baseline.Unread.Count == 0 && baseline.Changed.Count == 0, "Erstverbindung ohne falsche Neu-Markierungen");
    var initial = releases.Single(r => r.Game.Id == "signal");
    var probe = releases.Single(r => r.Game.Id == "probe");
    Release Setup(string id) => probe with { Game = probe.Game with { Id = "runtime-" + id } };
    var nameGames = ClientCatalog.PlayerGames([initial, Setup("openal")],
        [initial, Setup("physx"), Setup("directx")], [probe, Setup("vc14-x64"), Setup("future")]).ToArray();
    Check(nameGames.Length == 2 && nameGames.Contains(initial) && nameGames.Contains(probe),
        "Spielername zeigt jedes Spiel einmal und keine Komponenten aus Installation, Katalog oder Archiv");
    var lancade = initial with { Game = initial.Game with { Id = "lancade", Title = "LANcade" } };
    var full = CatalogCache.Refresh(baseline, [.. releases, lancade]);
    var filtered = ClientCatalog.Refresh(full, await connection.Listing());
    Check(!filtered.Visible("lancade") && filtered.Visible("signal"), "LANcade initial ausgeblendet, normales Spiel sichtbar");
    Check(full.Unread.Contains("lancade") && filtered.Games.Select(g=>g.Hash).SequenceEqual(releases.Select(g=>g.Hash)) &&
        !filtered.Unread.Contains("lancade") && !filtered.Changed.Contains("lancade") &&
        filtered.Visible("runtime-directx"), "LANcade nur im Client ausgeblendet, keine Neu- oder Updateanzeige");
    var localTest = new Library(Path.Combine(root, "visibility"));
    var localFolder = Directory.CreateDirectory(Path.Combine(localTest.Root, "lancade")).FullName;
    Package.Write(Path.Combine(localFolder,"active.json"), new Installed(lancade,Guid.NewGuid()));
    Package.Write(Path.Combine(root,"offline.json"), filtered);
    Check(ClientCatalog.InstalledGames(localTest, Package.Read<CatalogCache>(Path.Combine(root,"offline.json"))).Count == 0 &&
        localTest.List().ContainsKey("lancade"),
        "Lokales LANcade bleibt unverändert installiert und unsichtbar");
    Check(probe.Details?.ImportantInfo == "F10\nRaum öffnen & beitreten" && initial.Details?.ImportantInfo == null,
        "Katalog liefert den optionalen Hinweis nach einem Paketupdate");
    using (var artClient = connection.Open())
    {
        var tile = await artClient.GetByteArrayAsync($"art/{probe.Hash}/tile");
        var decoded = new JpegBitmapDecoder(new MemoryStream(tile), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var originalBytes = new FileInfo(logoFile).Length + new FileInfo(Sidecar.Asset(probePath, "titleart.png")).Length;
        Check(decoded.Frames[0] is { PixelWidth: 630, PixelHeight: 345 } && tile.Length < originalBytes / 4,
            $"Kachel mit Logo als JPEG, 630 × 345, {tile.Length} statt {originalBytes} Bytes");
        Check(probe.Details?.Logo == "logo.png" && (await artClient.GetByteArrayAsync($"art/{probe.Hash}/logo"))
            .SequenceEqual(File.ReadAllBytes(logoFile)), "Logo bleibt bei Paketupdate erhalten und wird separat geladen");
        Check((await artClient.GetAsync($"art/{initial.Hash}/logo")).StatusCode == System.Net.HttpStatusCode.NotFound &&
            (await artClient.GetAsync($"art/{probe.Hash}/1")).StatusCode == System.Net.HttpStatusCode.NotFound,
            "Kein Logo als Screenshot und keine Ersatzdatei bei leerem Logo");
    }
    Check(initial.Status == GameStatus.Offen && probe.Status == GameStatus.Funktioniert,
        "Client erhält Standardstatus und gesetzten Status nach Paketupdate");
    Features.Filters(probe);
    Check(probe.Details is { Genre: "Demo", Favorite: true } && probe.Blocks?.Length == 3, "Metadaten und drei Blöcke");
    Check(initial.Game.Version == "1.0.0", "Temporäre Datei ausgeblendet");
    var one = new Library(Path.Combine(root, "A"));
    var two = new Library(Path.Combine(root, "B"));
    var partial = Path.Combine(root, "A", "LANlib", "signal", initial.Hash + ".zip.part");
    Directory.CreateDirectory(Path.GetDirectoryName(partial)!);
    File.WriteAllBytes(partial, File.ReadAllBytes(first)[..300]);
    bool resumed = false;
    await Task.WhenAll(one.Install(initial, connection, false, t => resumed |= t.Done == 300, default),
        two.Install(initial, connection, false, _ => {}, default));
    Check(resumed && two.List().Count == 1, "Zwei Installationen und Range-Fortsetzung ab Byte 300");
    var old = one.List()["signal"];
    var oldDir = one.Folder(old);
    Directory.CreateDirectory(Path.Combine(oldDir, "scores"));
    File.WriteAllText(Path.Combine(oldDir, "scores/best.txt"), "230");
    File.WriteAllText(Path.Combine(oldDir, "options.ini"), "custom");
    Check(File.ReadAllText(Path.Combine(two.Folder(two.List()["signal"]), "options.ini")).Contains(Environment.MachineName),
        "Lokale Konfigurationsvorlage");
    File.Move(Path.Combine(packages, "new.part"), Path.Combine(packages, Path.GetFileName(first)), true);
    var latest = initial;
    for (int i = 0; i < 22 && latest.Game.Version == "1.0.0"; i++)
    {
        await Task.Delay(1000);
        latest = (await connection.Catalog()).Single(r => r.Game.Id == "signal");
    }
    Check(latest.Game.Version == "1.1.0", "Server erkennt neue Version");
    var changes = CatalogCache.Refresh(CatalogCache.Refresh(null, [initial]), [latest, probe]);
    var news = Path.Combine(root, "badges.json");
    Package.Write(news, changes);
    changes = CatalogCache.Refresh(Package.Read<CatalogCache>(news), [latest, probe]);
    Check(changes.Unread.SetEquals(["probe"]) && changes.Changed.SetEquals(["signal"]), "Neu und Update überstehen den Neustart");
    Check(changes.Open("probe") && changes.Open("signal") &&
        CatalogCache.Refresh(changes, [latest, probe]).Unread.Count == 0, "Neu beim Öffnen quittiert");
    try { CatalogCache.CheckLaunch(old, old, changes.Games); throw new Exception("Veralteter Spielstart erlaubt"); }
    catch (InvalidOperationException) { Check(true, "Pflichtupdate bleibt nach Öffnen und offline aktiv"); }
    using var game = one.Play(old);
    try
    {
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var install = one.Install(latest, connection, false, value =>
        {
            if (value.Stage == "Wartet auf Spielende") waiting.TrySetResult();
        }, default);
        await Task.WhenAny(waiting.Task, install).WaitAsync(TimeSpan.FromSeconds(8));
        Check(!install.IsCompleted && one.List()["signal"].Slot == old.Slot, "Spiel läuft, Wechsel wartet");
        game.Kill();
        await game.WaitForExitAsync();
        await install;
    }
    finally { if (!game.HasExited) game.Kill(); }
    using (var anonymous = connection.Open())
    {
        Check((await anonymous.GetAsync("/")).Headers.Location?.OriginalString == "/login" &&
            (await anonymous.GetStringAsync("/login")).Contains("Admin-Anmeldung") &&
            (await anonymous.GetAsync("/status")).StatusCode == System.Net.HttpStatusCode.Unauthorized,
            "Veröffentlichte Webansicht und Status erfordern eine Anmeldung");
    }
    server.Kill();
    await server.WaitForExitAsync();
    await TestAdministration(packages, root, probe);
    var installed = one.List()["signal"];
    CatalogCache.CheckLaunch(installed, installed, changes.Games);
    Check(installed.Release.Game.Version == "1.1.0", "Versionswechsel hebt Startsperre auf");
    File.Delete(Path.Combine(one.Folder(installed), "Signal.exe"));
    File.WriteAllText(Path.Combine(one.Folder(installed), "extra.txt"), "keep");
    await one.Install(installed.Release, null, false, _ => {}, default);
    string folder = one.Folder(one.List()["signal"]);
    Check(File.Exists(Path.Combine(folder, "Signal.exe")) && File.Exists(Path.Combine(folder, "extra.txt")) &&
        File.ReadAllText(Path.Combine(folder, "options.ini")) == "custom",
        "Offline-Reparatur mit Einstellungen");
    await one.Install(installed.Release, null, true, _ => {}, default);
    folder = one.Folder(one.List()["signal"]);
    Check(File.ReadAllText(Path.Combine(folder, "scores/best.txt")) == "230" &&
        !File.Exists(Path.Combine(folder, "extra.txt")) &&
        File.ReadAllText(Path.Combine(folder, "options.ini")).StartsWith("version=1.1.0"), "Setup zurückgesetzt, Spielstand erhalten");
    await Features.Storage(one, installed.Release);
}
finally { if (!server.HasExited) server.Kill(); }

static async Task TestAdministration(string packages, string root, Release item)
{
    var data = Path.Combine(root, "admin-tests");
    using var stop = new CancellationTokenSource();
    var started = new TaskCompletionSource<Catalog>(TaskCreationOptions.RunContinuationsAsynchronously);
    var host = Hosting.Run([packages, "--local", data], (catalog, _, _) => started.SetResult(catalog),
        stop.Token, () => new TestAdminHandler());
    try
    {
        var catalog = await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var connection = await Connection.Discover(Package.Read<string>(Path.Combine(data, "endpoint.json")));
        for (int i = 0; i < 100 && !catalog.Ready; i++) await Task.Delay(100);
        string? revision = null;
        var list = await connection.Catalog(value => revision = value);
        await using (var observer = new PeerSession(connection, new Library(Path.Combine(root, "observer")), new(Enabled: false)))
        {
            await observer.Start(list, true);
            Check(revision != null && observer.CatalogRevision == revision, "Katalogstand über Heartbeat ohne P2P");
            var original = catalog.Files[item.Hash].Path;
            using (var download = connection.Open())
            using (File.Open(original, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
            {
                download.DefaultRequestHeaders.Add("X-LANlib", "1");
                using var response = await download.GetAsync("packages/" + item.Hash, HttpCompletionOption.ResponseHeadersRead);
                Check(response.StatusCode == System.Net.HttpStatusCode.Conflict,
                    "Server sperrt Downloads während eines Schreibzugriffs");
            }
            var hidden = original + ".part";
            File.Move(original, hidden);
            try
            {
                for (int i = 0; i < 80 && catalog.Revision == revision; i++) await Task.Delay(100);
                await observer.Announce();
                Check(observer.CatalogRevision == catalog.Revision && observer.CatalogRevision != revision && !(await connection.Catalog()).Any(r => r.Hash == item.Hash),
                    "Paketänderung wird an verbundenen Client gemeldet");
            }
            finally { File.Move(hidden, original); }
            for (int i = 0; i < 80 && !catalog.Files.ContainsKey(item.Hash); i++) await Task.Delay(100);
            Check(catalog.Files.ContainsKey(item.Hash), "Umbenanntes Paket wird automatisch erkannt");
        }
        await TestNetwork(connection, item, root, packages);
        var target = catalog.Files[item.Hash];
        var versions = catalog.VersionsOf(target);
        using (File.Open(Sidecar.Xml(target.Path), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            try { catalog.DeleteGame(target, versions); throw new Exception("Gesperrte Metadaten gelöscht"); }
            catch (IOException) { }
            Check(File.Exists(target.Path) && File.Exists(Sidecar.Xml(target.Path)), "Gesperrte Metadaten schützen das Paket");
        }
        using (File.Open(target.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            try { catalog.DeleteGame(target, versions); throw new Exception("Gesperrtes Paket gelöscht"); }
            catch (IOException) { }
            Check(File.Exists(target.Path) && File.Exists(Sidecar.Xml(target.Path)), "Gesperrtes Paket bleibt vollständig");
        }
        catalog.DeleteGame(target, versions);
        Check(!File.Exists(target.Path) && !Directory.Exists(Sidecar.Folder(target.Path)) &&
            (await connection.Catalog()).Single().Game.Id == "signal", "Spiel und Side-Ordner gezielt gelöscht");
    }
    finally { stop.Cancel(); await host; }
}

static async Task TestNetwork(Connection connection, Release item, string root, string packages)
{
    using var http = connection.Open();
    http.DefaultRequestHeaders.Add("X-LANlib", "1");
    async Task<HttpResponseMessage> Login(string login) =>
        await http.PostAsJsonAsync("login", new { login, password = "test" });
    Check(!(await Login("spieler")).IsSuccessStatusCode && !(await Login("unbekannt")).IsSuccessStatusCode &&
        !(await http.GetAsync("status")).IsSuccessStatusCode, "Spieler und falsche Zugangsdaten abgewiesen");
    Check((await http.GetAsync("imports")).StatusCode == System.Net.HttpStatusCode.Unauthorized,
        "Paketfortschritt ist ohne Anmeldung gesperrt");
    Check((await Login("intern")).IsSuccessStatusCode && (await http.GetStringAsync("/")).Contains("Verteilung im LAN"),
        "Lokale LANdash-Adminantwort akzeptiert");
    Check((await http.GetAsync("login")).Headers.Location?.OriginalString == "/",
        "Gespeicherte Login-Adresse öffnet eine vorhandene Sitzung direkt");
    Check((await http.GetFromJsonAsync<PackageProgress[]>("imports"))?.Length == 0,
        "Angemeldeter Admin sieht die leere Importliste");
    var pending = Path.Combine(packages, "web-test.lanlib.zip");
    using (var writer = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite))
    {
        writer.Write("partial"u8);
        writer.Flush();
        var shown = false;
        for (int i = 0; i < 60 && !shown; i++)
        {
            await Task.Delay(100);
            var json = await http.GetFromJsonAsync<System.Text.Json.JsonElement>("imports");
            shown = json.EnumerateArray().Any(row => row.GetProperty("fileName").GetString() == Path.GetFileName(pending)
                && row.GetProperty("bytes").GetInt64() == writer.Length && row.GetProperty("indeterminate").GetBoolean()
                && row.GetProperty("amount").GetString()!.Contains("7 B"));
        }
        Check(shown, "Webansicht zeigt die aktive Kopie mit Dateiname und Größe ohne lokalen Pfad");
    }
    File.Move(pending, pending + ".part");
    (await http.PostAsync("logout", null)).EnsureSuccessStatusCode();
    Check(!(await http.GetAsync("status")).IsSuccessStatusCode, "Abmeldung sperrt Statuszugriff");
    var loginResponse = await Login("extern");
    Check(loginResponse.IsSuccessStatusCode && loginResponse.Headers.GetValues("Set-Cookie").Any(s =>
        s.Contains("secure") && s.Contains("httponly") && s.Contains("samesite=strict")), "Remote-Anmeldung mit Rollenprüfung und Sitzungscookie");
    var seed = new Library(Path.Combine(root, "seed"));
    var client = new Library(Path.Combine(root, "consumer"));
    await using var a = new PeerSession(connection, seed, new());
    await using var b = new PeerSession(connection, client, new());
    var avatar = new PlayerAvatar(Guid.NewGuid(), new byte[PlayerAvatar.ByteCount]);
    a.SetPlayer("TestNick", "Testperson LANlib", "#78ffd1", avatar, landashSignedIn: true);
    b.SetPlayer("Test-Empfänger", null);
    await a.Start([item], true);
    await b.Start([item], true);
    Check(a.UploadError == "" && b.UploadError == "", "HTTPS-Listener " + a.UploadError + b.UploadError);
    var status = await http.GetFromJsonAsync<ServerInfo>("status");
    var publicStatus = await http.GetStringAsync("status");
    Check(status!.Network.Clients.Single(c => c.Name == "TestNick").LandashSignedIn == true &&
        status.Network.Clients.Any(c => c.LandashSignedIn == false), "LAN-Clients melden Profilstatus und Gastzugang getrennt");
    Check(status!.Network.Clients.Single(c => c.Name == "TestNick") is { UpdateVersion: null } pc &&
        pc.ClientVersion == Updates.Current.ToString(), "Heartbeat meldet die laufende Clientversion");
    Check(status!.Network.Clients.Any(c => c.Name == "TestNick") && !publicStatus.Contains("Testperson LANlib") &&
        !publicStatus.Contains("#78ffd1") && !publicStatus.Contains(avatar.Id.ToString()),
        "Nickname im Status, Name, Farbe und Avatar bleiben in der lokalen Serveransicht");
    using var guest = connection.Open();
    guest.DefaultRequestHeaders.Add("X-Admin", "alter-code");
    Check(!(await guest.PostAsJsonAsync("lancade/retry", new { })).IsSuccessStatusCode &&
        !(await guest.PostAsJsonAsync("policy", new Policy(false))).IsSuccessStatusCode,
        "Verwaltung ohne Sitzung gesperrt");
    http.DefaultRequestHeaders.Remove("X-LANlib");
    Check((int)(await http.PostAsJsonAsync("policy", new Policy(false))).StatusCode == 403, "POST ohne CSRF-Schutz abgewiesen");
    http.DefaultRequestHeaders.Add("X-LANlib", "1");
    Check((int)(await http.PostAsJsonAsync("round", new { action = "open" })).StatusCode == 404 && !publicStatus.Contains("\"poll\""), "Runden-API entfernt");
    Check((int)(await http.PostAsJsonAsync("lancade", new { enabled = false })).StatusCode == 404,
        "Frühere Web-Option kann den automatischen LANcade-Import nicht deaktivieren");
    var feed = (await http.GetFromJsonAsync<System.Text.Json.JsonElement>("status")).GetProperty("lancade");
    Check(feed.TryGetProperty("message", out _) && !feed.TryGetProperty("enabled", out _),
        "LANcade-Status ohne Umschalter");
    Check((int)(await http.PostAsJsonAsync("prepare", new { })).StatusCode == 404, "Vorladeaufträge entfernt");
    await a.Announce();
    await seed.Install(item, connection, false, _ => {}, default, a, true);
    Check(seed.List().Count == 0 && File.Exists(seed.Archive(item)), "Vorladen ohne Installation");
    await client.Install(item, connection, false, _ => {}, default, b, true);
    Check(b.FromPeers == item.Bytes && b.FromServer == 0, $"P2P {b.FromPeers} / {item.Bytes}");
    var seedId = status.Network.Clients.Single(x => x.Name == "TestNick").Id;
    var consumerId = status.Network.Clients.Single(x => x.Name == "Test-Empfänger").Id;
    async Task<TransferSources?> Contributions(Guid receiver) =>
        (await http.GetFromJsonAsync<ServerInfo>("status"))!.Network.Clients.Single(x=>x.Id==receiver).Sources;
    Check(await Contributions(consumerId) is { ServerBytes:0, Peers:[var fromSeed] } &&
        fromSeed.Id==seedId && fromSeed.Bytes==item.Bytes && !fromSeed.Active, "LAN-Quelle und bestätigte Bytes pro Empfänger");
    Check((await http.GetFromJsonAsync<ServerInfo>("status"))!.Network.Saved >= item.Bytes, "Ersparnis auf Server");
    var title = await http.GetByteArrayAsync($"art/{item.Hash}/0");
    Check(title.Length > 0, "Titelgrafik aus Begleitordner");
    var resumed = new Library(Path.Combine(root, "resume"));
    string path = resumed.Archive(item) + ".blocks";
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    using (var stream = File.OpenRead(client.Archive(item)))
    {
        var buffer = new byte[Release.BlockSize];
        stream.ReadExactly(buffer);
        File.WriteAllBytes(path, buffer);
    }
    await using var c = new PeerSession(connection, resumed, new(ServerOnly: true));
    c.SetPlayer("Test-Fortsetzung", null);
    await c.Start([item], true);
    (await http.PostAsJsonAsync("policy", new Policy(true, 4))).EnsureSuccessStatusCode();
    var clock = Stopwatch.StartNew();
    await resumed.Install(item, connection, false, _ => {}, default, c, true);
    Check(c.FromServer == item.Bytes - Release.BlockSize && c.FromPeers == 0, "Blockfortsetzung und Nur-Server-Modus");
    Check((await http.GetFromJsonAsync<ServerInfo>("status"))!.Network.Clients.Single(x=>x.Name=="Test-Fortsetzung" && x.ServerOnly).Sources
        is { Peers:[], ServerBytes:var serverPart } && serverPart==item.Bytes-Release.BlockSize,
        "Quellenanteile zählen vorhandene Blöcke bei Fortsetzung nicht mit");
    Check(clock.Elapsed.TotalSeconds > 1.8, "Globales Serverlimit");
    File.Delete(resumed.Archive(item));
    await c.Announce();
    (await http.PostAsJsonAsync("policy", new Policy(true))).EnsureSuccessStatusCode();
    File.Delete(client.Archive(item));
    using (var file = File.OpenWrite(seed.Archive(item))) file.Write(new byte[24]);
    await client.Install(item, connection, false, _ => {}, default, b, true);
    Check(b.FromServer >= Release.BlockSize, "Server-Fallback bei defektem Peer");
    Check(await Contributions(consumerId) is {} mixed && mixed.ServerBytes>=Release.BlockSize &&
        mixed.Peers.Sum(x=>x.Bytes)+mixed.ServerBytes==item.Bytes, "Defekter Block zählt nur für die erfolgreiche Ersatzquelle");
    (await http.PostAsJsonAsync("policy", new Policy(false))).EnsureSuccessStatusCode();
    await b.Announce();
    Check(!b.Enabled, "P2P zentral abgeschaltet");

    async Task<Guid?> AnnounceAvatar(Presence info)
    {
        using var response = await http.PostAsJsonAsync("presence", info);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<DirectoryReply>())!.AvatarId;
    }
    var user = new Presence(Guid.NewGuid(), "Avatar-Test", 0, "", [], null, 0, 0, 0, "",
        PlayerColor: "#78ffd1", Avatar: avatar);
    Check(await AnnounceAvatar(user) == avatar.Id &&
        await AnnounceAvatar(user with { Avatar = avatar with { Pixels = null } }) == avatar.Id,
        "Avatar wird übertragen und beim nächsten Kontakt anhand der Kennung erkannt");
    async Task<ClientInfo> VersionStatus(string? running, string? pending)
    {
        await AnnounceAvatar(user with { ClientVersion = running, UpdateVersion = pending });
        return (await http.GetFromJsonAsync<ServerInfo>("status"))!.Network.Clients.Single(c => c.Id == user.Id);
    }
    Check(await VersionStatus(null, null) is { ClientVersion: null, UpdateVersion: null } &&
        await VersionStatus("<b>test</b>", "1.0.0") is { ClientVersion: null, UpdateVersion: null },
        "Alte oder ungültige Versionsmeldungen bleiben unbekannt");
    Check((await VersionStatus("0.4.2", null)).UpdateVersion == Updates.Current.ToString() &&
        (await VersionStatus("0.4.2", "0.4.3")).UpdateVersion == Updates.Current.ToString(),
        "Ältere Clients erkennen die höhere LAN-Version numerisch");
    Check((await VersionStatus(Updates.Current.ToString(), "99.1.0")).UpdateVersion == "99.1.0" &&
        (await VersionStatus("99.1.0", "99.0.0")).UpdateVersion == null,
        "Bekanntes GitHub-Update und keine Rückstufung nach Aktualisierung");
    Check(await AnnounceAvatar(user with { Avatar = null }) == null &&
        await AnnounceAvatar(user with { Avatar = avatar with { Pixels = null } }) == null &&
        await AnnounceAvatar(user with { Avatar = new(Guid.NewGuid(), new byte[5]) }) == null,
        "Avatar nach Abmeldung entfernt, unvollständiges Bild verworfen");
    await Login("unbekannt");
    await Login("unbekannt");
    Check((int)(await Login("unbekannt")).StatusCode == 429, "Anmeldeversuche begrenzt");
}

record ServerInfo(Snapshot Network);

sealed class TestAdminHandler : HttpMessageHandler
{
    bool signedIn;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.RequestUri?.AbsoluteUri != "https://landash.dg-media.com/?api&admin") throw new Exception("LANdash-Ziel");
        static HttpResponseMessage Reply(object data) => new(System.Net.HttpStatusCode.OK) { Content = JsonContent.Create(data) };
        if (request.Method == HttpMethod.Get)
            return signedIn ? Reply(new { me = new { admin = "1" } }) : Reply(new { csrf = "probe" });
        var body = await request.Content!.ReadFromJsonAsync<Dictionary<string,string>>(token);
        if (request.Headers.GetValues("X-CSRF").Single() != "probe" || body!["action"] != "login" || body["password"] != "test")
            throw new Exception("LANdash-Protokoll");
        return body["login"] switch
        {
            "intern" => Reply(new { me = new { admin = 1 } }),
            "extern" => Reply(new { signedIn = signedIn = true }),
            "spieler" => Reply(new { me = new { admin = 0 } }),
            _ => new(System.Net.HttpStatusCode.Unauthorized)
        };
    }
}
