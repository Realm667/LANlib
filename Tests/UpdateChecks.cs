using LANlib;
using System.Net;
using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;

static class UpdateChecks
{
    static void Check(bool success, string label)
    {
        if (!success) throw new Exception(label);
        Console.WriteLine("OK  " + label);
    }

    sealed class Source(Func<Uri, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => Task.FromResult(handler(request.RequestUri!));
    }

    static void MigrateService(string root, string server, UpdateInfo signed)
    {
        const string account = @"NT AUTHORITY\LocalService";
        const string legacy = "\"E:\\LANlib\\Server\\LANlib.Server.exe\" \"E:\\LANlib\\games\" --service";
        var folder = Directory.CreateDirectory(Path.Combine(root, "legacy server")).FullName;
        var starter = Path.Combine(folder, "LANlib.Service.exe");
        var old = ServiceRegistration.Parse(legacy, account, starter);
        Check(old.Legacy && old.Games == @"E:\LANlib\games" && old.Executable == @"E:\LANlib\Server\LANlib.Server.exe",
            "Bisherige direkte Registrierung mit getrenntem Spielordner erkannt");
        var spaced = ServiceRegistration.Parse(legacy.Replace("games", "LAN Spiele"), account, starter);
        Check(spaced.Games == @"E:\LANlib\LAN Spiele", "Leerzeichen im Dienstpfad erhalten");
        foreach (var (command, user) in new[] { (legacy, "LocalSystem"), (legacy + " --local", account),
            (legacy.Replace("LANlib.Server.exe", "other.exe"), account), (legacy.Replace(@"E:\LANlib\games", @"..\games"), account) })
        {
            try { ServiceRegistration.Parse(command, user, starter); throw new Exception("Fremde Registrierung akzeptiert"); }
            catch (InvalidOperationException) { }
        }
        Check(true, "Fremde Programme, Konten, Zusatzargumente und relative Pfade abgewiesen");
        var actions = new List<string>();
        string current = legacy;
        void Change(string value) { current = value; actions.Add("change"); }
        void Stop() => actions.Add("stop");
        void Start() => actions.Add("start");
        try { ServiceMaintenance.Migrate(old, starter, server, signed with { Size = 1 }, Stop, Start, Change); }
        catch (InvalidDataException) { }
        Check(actions.Count == 0 && !File.Exists(starter), "Keine Umstellung mit ungültiger Signatur");
        File.WriteAllText(starter, "previous");
        try
        {
            ServiceMaintenance.Migrate(old, starter, server, signed, Stop, () =>
            {
                Start();
                if (current != legacy) throw new IOException("Startfehler");
            }, Change);
            throw new Exception("Startfehler übergangen");
        }
        catch (IOException e) when (e.Message == "Startfehler") { }
        Check(current == legacy && File.ReadAllText(starter) == "previous" &&
            actions.SequenceEqual(["stop", "change", "start", "change", "start"]), "Startfehler stellt Registrierung und Datei wieder her");
        actions.Clear();
        File.Delete(starter);
        ServiceMaintenance.Migrate(old, starter, server, signed, Stop, Start, Change);
        var updated = ServiceRegistration.Parse(current, account, starter);
        Check(actions.SequenceEqual(["stop", "change", "start"]) && !updated.Legacy && updated.Executable == starter &&
            updated.Games == old.Games && signed.Matches(starter), "Separater signierter Starter erhält den Paketpfad");
    }

    static void LancadePermissions(string root)
    {
        var games = Directory.CreateDirectory(Path.Combine(root, "LAN Spiele"));
        var other = games.CreateSubdirectory("anderes-spiel.lanlib");
        var feed = games.CreateSubdirectory("lancade-github");
        var side = feed.CreateSubdirectory("lancade.lanlib");
        var acl = side.GetAccessControl();
        acl.SetAccessRuleProtection(true, true);
        side.SetAccessControl(acl);
        var metadata = new FileInfo(Path.Combine(side.FullName, "metadata.xml"));
        File.WriteAllText(metadata.FullName, "Test");
        var service = new SecurityIdentifier(WellKnownSidType.LocalServiceSid, null);
        static string Access(DirectoryInfo dir) => dir.GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access);
        bool AllowsModify(FileSystemSecurity rights) => rights.GetAccessRules(true, true, typeof(SecurityIdentifier))
            .OfType<FileSystemAccessRule>().Any(r => r.IdentityReference.Equals(service) &&
                r.AccessControlType == AccessControlType.Allow && r.FileSystemRights.HasFlag(FileSystemRights.Modify));
        string before = Access(games), sibling = Access(other);
        LancadeAccess.Repair(games.FullName);
        Check(AllowsModify(feed.GetAccessControl()) && AllowsModify(side.GetAccessControl()) &&
            side.GetAccessControl().AreAccessRulesProtected && AllowsModify(metadata.GetAccessControl()),
            "LocalService erhält Änderungsrechte im LANcade-Ordner und geschützten Side-Ordner");
        Check(Access(games) == before && Access(other) == sibling && File.ReadAllText(metadata.FullName) == "Test",
            "Paketwurzel, andere Spiele und Metadaten bleiben unverändert");
        string granted = Access(feed), protectedSide = Access(side);
        LancadeAccess.Repair(games.FullName);
        Check(granted == Access(feed) && protectedSide == Access(side), "Wiederholte Reparatur dupliziert keine Rechte");
        var fresh = Directory.CreateDirectory(Path.Combine(root, "neuer Paketordner"));
        LancadeAccess.Repair(fresh.FullName);
        Check(AllowsModify(fresh.CreateSubdirectory(@"lancade-github\lancade.lanlib").GetAccessControl()),
            "Neu angelegter Side-Ordner erbt LANcade-Rechte");
    }

    public static async Task Run(string root, string release, bool online)
    {
        Directory.CreateDirectory(root);
        LancadePermissions(root);
        var client = Path.GetFullPath(Path.Combine(release, "Client", Updates.Client));
        var server = Path.GetFullPath(Path.Combine(release, "Server", Updates.Server));
        var previous = new Version(0, 3, 0);
        Check(ServiceStatus.From(System.ServiceProcess.ServiceControllerStatus.Running)?.Running == true &&
            ServiceStatus.From(System.ServiceProcess.ServiceControllerStatus.StartPending)?.Running == false &&
            ServiceStatus.From(System.ServiceProcess.ServiceControllerStatus.StopPending)?.Running == false &&
            ServiceStatus.From(System.ServiceProcess.ServiceControllerStatus.Stopped) == null, "Dienstzustände und Einzelbetrieb");
        Console.WriteLine("Dienstprüfung auf diesem PC · " + (ServiceStatus.Read()?.Label ?? "Einzelbetrieb"));
        static HttpClient Offline() => new(new Source(_ => throw new HttpRequestException("offline")));
        static HttpClient Broken() => new(new Source(_ => new(HttpStatusCode.OK) { Content = new StringContent("invalid") }));
        UpdateInfo Manifest(string path, string name)
        {
            using var file = File.OpenRead(path + ".json");
            var item = Updates.Read(file, name);
            Check(item.Matches(path), "Signatur und SHA-256 · " + name);
            return item;
        }
        var c = Manifest(client, Updates.Client);
        var s = Manifest(server, Updates.Server);
        MigrateService(root, server, s);
        var serviceCache = Directory.CreateDirectory(Path.Combine(root, "service-cache")).FullName;
        var calls = new List<string>();
        void Stop() => calls.Add("stop");
        void Start() => calls.Add("start");
        try { ServiceMaintenance.Install(serviceCache, client, s, Stop, Start); throw new Exception("Falsche Datei akzeptiert"); }
        catch (InvalidDataException) { }
        try { ServiceMaintenance.Install(serviceCache, server, c, Stop, Start); throw new Exception("Falsches Manifest akzeptiert"); }
        catch (InvalidDataException) { }
        Check(calls.Count == 0, "Ungültige Dienstupdates stoppen den Dienst nicht");
        ServiceMaintenance.Install(serviceCache, server, s, Stop, Start);
        var offlineService = new Updates(Updates.Server, serviceCache, new Version(0, 4, 5), Offline, null);
        Check(calls.SequenceEqual(["stop", "start"]) && await offlineService.Prepare() == s &&
            s.Matches(offlineService.Download), "Dienst übernimmt die signierte Version beim Neustart ohne GitHub");
        calls.Clear();
        using (var locked = File.OpenRead(offlineService.Download))
        {
            try { ServiceMaintenance.Install(serviceCache, server, s, Stop, Start); throw new Exception("Dateisperre ignoriert"); }
            catch (IOException) { }
        }
        Check(calls.SequenceEqual(["stop", "start"]) && !Directory.EnumerateFiles(serviceCache, "*.part*").Any(),
            "Neustart auch bei Dateisperre und temporäre Dateien entfernt");
        calls.Clear();
        File.WriteAllText(offlineService.Download, "previous");
        using (var locked = File.OpenRead(Path.Combine(serviceCache, Updates.Server + ".required.json")))
        {
            try { ServiceMaintenance.Install(serviceCache, server, s, Stop, Start); throw new Exception("Manifest-Sperre ignoriert"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        Check(calls.SequenceEqual(["stop", "start"]) && File.ReadAllText(offlineService.Download) == "previous",
            "Bisherige Dienstdatei nach fehlgeschlagenem Manifestwechsel wiederhergestellt");
        async Task<string> ManualResult(Func<HttpClient> github, Func<HttpClient>? lan = null)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var trigger = new UpdateCheck();
            var done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            trigger.Changed += () => { if (!trigger.Status.Busy) done.TrySetResult(trigger.Status.Message); };
            if (!trigger.Request() || trigger.Request()) throw new Exception("Doppelte Prüfung");
            var loop = Updates.Watch(() => new Updates(Updates.Client, root, Updates.Current, github, lan),
                () => false, (_, _) => throw new Exception("Unerwarteter Neustart"), (_, _) => { }, timeout.Token, check: trigger);
            var message = await done.Task.WaitAsync(timeout.Token);
            timeout.Cancel();
            await loop;
            return message;
        }
        HttpClient CurrentSource() => new(new Source(_ => new(HttpStatusCode.OK)
        {
            Content = new StreamContent(File.OpenRead(client + ".json"))
        })) { BaseAddress = new Uri("https://localhost/") };
        Check((await ManualResult(CurrentSource)).Contains("ist aktuell"), "Manuelle Versionsprüfung ohne Update");
        Check((await ManualResult(Offline)).Contains("Keine Updatequelle"), "Offline liefert keine falsche Aktualitätsmeldung");
        Check((await ManualResult(Offline, CurrentSource)).Contains("Im LAN aktuell"), "Erreichbare LAN-Quelle ohne GitHub");
        Check((await ManualResult(Broken)).Contains("fehlgeschlagen"), "Fehlerhafte Updateinformationen sichtbar");
        foreach (var bad in new[] { c with { Version = "99.0.0" }, c with { Size = 2 }, c with { Sha256 = new string('A', 64) }, s })
        {
            try { bad.Check(Updates.Client); throw new Exception("Signaturprüfung fehlt"); }
            catch (InvalidDataException) { }
        }
        Check(await new Updates(Updates.Client, root, previous, Offline, null).Prepare() == null, "Offline-Start ohne Pflichtversion");
        var data = Path.Combine(root, "data");
        var games = Directory.CreateDirectory(Path.Combine(root, "empty")).FullName;
        var endpoint = Path.Combine(data, "endpoint.json");
        using var host = Process.Start(new ProcessStartInfo(server)
        {
            UseShellExecute = false, CreateNoWindow = true, ArgumentList = { games, "--local", data }
        })!;
        try
        {
            for (int i = 0; i < 240 && !host.HasExited && !File.Exists(endpoint); i++) await Task.Delay(250);
            var connection = await Connection.Discover(Package.Read<string>(endpoint));
            Check(connection.Fingerprint == File.ReadAllText(Path.Combine(data, "Fingerprint.txt")), "TLS-Pin des Testservers");
            using (var listener = new System.Net.Sockets.UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                int port = ((IPEndPoint)listener.Client.LocalEndPoint!).Port;
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                var answering = LanDiscovery.Answer(listener, connection.Fingerprint, stop.Token);
                var servers = await LanDiscovery.Search(IPAddress.Loopback, IPAddress.Loopback, port, stop.Token);
                try { await answering; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
                var found = servers.Single();
                Check(found.Name == Environment.MachineName && found.Server.Fingerprint == connection.Fingerprint &&
                    found.Server.Address == $"https://127.0.0.1:{port}/", "Lokale UDP-Suche erkennt LANlib und den TLS-Fingerabdruck");
                try
                {
                    await (connection with { Fingerprint = new string('0', 64) }).Catalog();
                    throw new Exception("Falscher Server akzeptiert");
                }
                catch (HttpRequestException) { Check(true, "Adresswechsel mit fremdem Zertifikat gesperrt"); }
            }
            var updates = new Updates(Updates.Client, root, previous, Offline, () => connection.Open());
            Check(await updates.Resolve() == c, "Signiertes Clientangebot vom Server");
            try
            {
                await new Updates(Updates.Client, root, previous, Broken, null).Prepare();
                throw new Exception("Defekter Download akzeptiert");
            }
            catch (IOException) { }
            var offline = new Updates(Updates.Client, root, previous, Offline, null);
            try { await offline.Prepare(); throw new Exception("Pflichtupdate umgangen"); }
            catch (IOException) { Check(!File.Exists(offline.Download), "Bekannte Version bleibt auch offline Pflicht"); }
            Check(await updates.Prepare() == c && c.Matches(updates.Download), "Eingebetteter Client vollständig via LAN übertragen");
            Check(await offline.Prepare() == c, "Bereits geprüften Download offline verwenden");
            var portable = new Updates(Updates.Client, Path.Combine(root, "portable"), previous, Offline, null);
            portable.ImportLegacy(root);
            Check(await portable.Prepare() == c && c.Matches(portable.Download), "Pflichtversion und geprüfter Download nach Umzug offline verfügbar");
            Check(await new Updates(Updates.Client, root, new(99, 0, 0), Offline, () => connection.Open()).Resolve() == null,
                "Keine Rückstufung");
            foreach (var item in new[] { c, s })
            {
                string exe = item == c ? client : server;
                var dir = Directory.CreateDirectory(Path.Combine(root, "monitor", item.Name)).FullName;
                HttpClient SimulatedGitHub() => new(new Source(uri =>
                {
                    bool manifest = uri.AbsolutePath.EndsWith("/latest/download/" + item.Name + ".json");
                    if (!manifest && !uri.AbsolutePath.EndsWith("/download/v" + item.Version + "/" + item.Name))
                        throw new Exception("Unerwartete Release-URL");
                    return new(HttpStatusCode.OK) { Content = new StreamContent(File.OpenRead(manifest ? exe + ".json" : exe)) };
                }));
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                int idleChecks = 0;
                bool restarted = false;
                var notified = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var button = new UpdateCheck();
                var watch = Updates.Watch(() => new Updates(item.Name, dir, previous, SimulatedGitHub, null),
                    () => ++idleChecks < 3,
                    async (source, update) =>
                    {
                        await notified.Task.WaitAsync(timeout.Token);
                        restarted = update == item && item.Matches(source.Download);
                    }, (_, mandatory) => { if (mandatory) notified.TrySetResult(); }, timeout.Token,
                    item == c ? TimeSpan.FromMilliseconds(10) : TimeSpan.FromMinutes(10), button);
                if (item == s && !button.Request()) throw new Exception("Manuelle Serversuche");
                await watch;
                Check(button.RequiredVersion == item.Version, "Zielversion für die Statusmeldung · " + item.Name);
                Check(restarted && idleChecks == 3, "Pflichtupdate im Betrieb wartet auf Leerlauf · " + item.Name);
            }
            if (online)
            {
                foreach (var item in new[] { c, s })
                {
                    var remote = new Updates(item.Name, Path.Combine(root, "remote"), previous, () => new HttpClient(), null);
                    Check(await remote.Prepare() == item && item.Matches(remote.Download), "Öffentlicher GitHub-Download · " + item.Name);
                }
            }
        }
        finally { if (!host.HasExited) { host.Kill(); await host.WaitForExitAsync(); } }
    }
}
