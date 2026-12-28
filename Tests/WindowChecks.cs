using LANlib;
using System.Net.Http.Json;
using System.IO.Compression;
using System.Text.Json;
using System.Security.Cryptography;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Windows;
using Microsoft.Web.WebView2.Core;

static class WindowChecks
{
    sealed class IpLookup(Func<string> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri?.AbsoluteUri != "https://api.ipify.org/" || request.Method != HttpMethod.Get ||
                request.Headers.Authorization != null || request.Headers.Contains("Cookie")) throw new Exception("IP-Abfrage");
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(reply()) });
        }
    }

    static async Task Placement(string root)
    {
        var directory = Path.Combine(root, "window");
        Window Open()
        {
            var window = new Window { Width = 480, Height = 340, Left = 25, Top = 30,
                ShowActivated = false, Opacity = 0, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual };
            WindowPlacement.Attach(window, directory);
            window.Show();
            return window;
        }
        var first = Open();
        first.Left = 85;
        first.Top = 74;
        first.Width = 560;
        first.Height = 390;
        await Task.Delay(100);
        var expected = first.RestoreBounds;
        first.Close();
        var second = Open();
        await Task.Delay(100);
        var actual = second.RestoreBounds;
        if (Math.Abs(expected.X - actual.X) > 2 || Math.Abs(expected.Y - actual.Y) > 2 ||
            Math.Abs(expected.Width - actual.Width) > 2 || Math.Abs(expected.Height - actual.Height) > 2 ||
            Math.Abs(actual.Width - 560) > 2) throw new Exception($"Fensterposition: {expected} / {actual}");
        Console.WriteLine("OK  Fensterposition und Größe wiederhergestellt");
        second.WindowState = WindowState.Maximized;
        await Task.Delay(100);
        second.WindowState = WindowState.Minimized;
        second.Close();
        var third = Open();
        await Task.Delay(100);
        if (third.WindowState != WindowState.Maximized) throw new Exception("Maximierung verloren");
        third.Close();
        Console.WriteLine("OK  Maximiert wieder öffnen, auch nach Minimierung");
        File.WriteAllText(Path.Combine(directory, "window.json"), "invalid");
        var fallback = Open();
        await Task.Delay(100);
        if (fallback.WindowState != WindowState.Normal || Math.Abs(fallback.Width - 480) > 2)
            throw new Exception("Fensterstandard verloren");
        fallback.Close();
        Console.WriteLine("OK  Ungültige Fenstereinstellungen ignoriert");
        Package.Write(Path.Combine(directory, "window.json"), new WindowPlacement.Bounds(-50000, -50000, -49500, -49600, false));
        var moved = Open();
        await Task.Delay(100);
        if (moved.Left + moved.Width < SystemParameters.VirtualScreenLeft ||
            moved.Top + moved.Height < SystemParameters.VirtualScreenTop)
            throw new Exception("Fenster auf nicht vorhandenem Monitor");
        moved.Close();
        Console.WriteLine("OK  Fenster nach Monitorwechsel im sichtbaren Bereich");
    }

    static async Task BlockedFingerprint(Uri origin, string root, string pin)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "blocked")).FullName;
        var file = new FileInfo(Path.Combine(folder, "Fingerprint.txt"));
        File.WriteAllText(file.FullName, pin);
        using var session = WindowsIdentity.GetCurrent();
        var original = file.GetAccessControl();
        var restricted = file.GetAccessControl();
        restricted.AddAccessRule(new FileSystemAccessRule(session.User!, FileSystemRights.ReadData, AccessControlType.Deny));
        var name = "LANlib.Test." + Guid.NewGuid().ToString("N");
        var channel = new ServiceFingerprint(name, session.User!);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var service = channel.Serve(pin, stop.Token);
        try
        {
            file.SetAccessControl(restricted);
            var denied = await ServiceStatus.CheckAsync(origin, folder);
            if (!denied.AllowManual || !denied.Message.Contains("Lesezugriff")) throw new Exception("Testdatei nicht gesperrt");
            Console.WriteLine("OK  Windows verweigert den Lesezugriff auf die Testdatei");
            var wrongOwner = new ServiceFingerprint(name, new SecurityIdentifier(WellKnownSidType.LocalServiceSid, null));
            if (await wrongOwner.ReadAsync(stop.Token) != null) throw new Exception("Falsches Dienstkonto akzeptiert");
            Console.WriteLine("OK  Gleichnamiger Kanal mit falschem Windows-Eigentümer abgewiesen");
            for (int i = 0; i < 3; i++)
                if ((await ServiceStatus.CheckAsync(origin, folder, channel: channel)).Fingerprint != pin)
                    throw new Exception("Kein authentifizierter Fingerabdruck über den Dienstkanal");
            Console.WriteLine("OK  Automatische Verbindung zur Anmeldeseite trotz gesperrter Datei");
            var stale = new ServiceFingerprint(name + ".stale", session.User!);
            service = Task.WhenAll(service, stale.Serve(new string('0', 64), stop.Token));
            var mismatch = await ServiceStatus.CheckAsync(origin, folder, pin, stale);
            if (mismatch.Fingerprint != null || mismatch.AllowManual || !mismatch.Message.Contains("Zertifikat"))
                throw new Exception("Abweichender Dienstfingerabdruck wurde übergangen");
            Console.WriteLine("OK  Abweichendes Zertifikat trotz manueller Eingabe abgewiesen");
        }
        finally
        {
            file.SetAccessControl(original);
            stop.Cancel();
            await service.WaitAsync(TimeSpan.FromSeconds(4));
        }
    }

    static async Task Wait(Func<Task<bool>> condition, string name)
    {
        for (int i = 0; i < 120; i++)
        {
            if (await condition()) { Console.WriteLine("OK  " + name); return; }
            await Task.Delay(100);
        }
        throw new Exception(name);
    }

    sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    static void CheckSessions(string root)
    {
        var clock = new TestClock();
        var folder = Directory.CreateDirectory(Path.Combine(root, "sessions")).FullName;
        AdminSessions Load() => new(folder, "pin", clock);
        var first = Load().Login(null);
        var file = Path.Combine(folder, "admin-sessions.bin");
        if (File.ReadAllText(file).Contains(first) || !Load().Valid(first, out _) ||
            new AdminSessions(folder, "other", clock).Valid(first, out _))
            throw new Exception("Sitzungsbindung");
        var second = Load().Login(first);
        if (Load().Valid(first, out _) || !Load().Valid(second, out _)) throw new Exception("Sitzungswechsel");
        var third = Load().Login(null);
        Load().Logout(second);
        if (Load().Valid(second, out _) || !Load().Valid(third, out _)) throw new Exception("Abmeldung");
        var running = Load();
        if (!running.Valid(third, out var refresh) || !refresh || !running.Valid(third, out refresh) || refresh)
            throw new Exception("Cookie-Erneuerung nach Neustart");
        clock.Now = clock.Now.AddHours(5);
        if (!running.Valid(third, out refresh) || refresh) throw new Exception("Vier-Stunden-Grenze");
        clock.Now = clock.Now.AddDays(1);
        if (!running.Valid(third, out refresh) || !refresh) throw new Exception("Cookie-Erneuerung bei Nutzung");
        clock.Now = clock.Now.AddYears(12);
        if (!Load().Valid(third, out _)) throw new Exception("Dauerhafte Sitzung");
        Console.WriteLine("OK  Dauerhafte Anmeldung nach fünf Stunden und zwölf Jahren, Cookie bei Nutzung erneuert");

        // Check expiry rules inside the encrypted session store.
        var old = SessionStore.Read<Dictionary<string, DateTimeOffset>>(file)!;
        if (File.ReadAllText(file).Contains(old.Keys.Single()) ||
            new AdminSessions(Path.Combine(root, "other-install"), "pin", clock).Valid(third, out _))
            throw new Exception("Admin-Sitzung nicht isoliert");
        Console.WriteLine("OK  Sitzungsprüfsummen verschlüsselt und getrennt je Programmordner");
        old[old.Keys.Single()] = clock.Now.AddMinutes(10);
        var expired = Load().Login(null);
        var both = SessionStore.Read<Dictionary<string, DateTimeOffset>>(file)!;
        old[both.Keys.Except(old.Keys).Single()] = clock.Now.AddMinutes(-1);
        SessionStore.Write(file, old);
        var migrated = Load();
        if (migrated.Valid(expired, out _) || !migrated.Valid(third, out refresh) || !refresh)
            throw new Exception("Übernahme der alten Sitzung");
        clock.Now = clock.Now.AddDays(1);
        if (!Load().Valid(third, out _) || Load().Valid(expired, out _)) throw new Exception("Migration nach Neustart");
        Load().Logout(third);
        if (Load().Valid(third, out _)) throw new Exception("Abmeldung nach Migration");
        Console.WriteLine("OK  Gültige Sitzung verlängert, abgelaufene abgewiesen, Abmeldung dauerhaft");
        var active = Load().Login(null);
        File.WriteAllText(file, "{");
        if (Load().Valid(active, out _)) throw new Exception("Beschädigte Sitzungsdatei");
        Console.WriteLine("OK  Sitzungswechsel, Serverbindung, Abmeldung und beschädigte Datei");
    }

    public static async Task Run(string root)
    {
        CheckSessions(root);
        var firewall = InternetFirewall.PowerShell();
        var action = firewall.ArgumentList.Last();
        if (firewall.UseShellExecute || !firewall.ArgumentList.Contains("-NoProfile") ||
            !action.EndsWith("} -InternetFirewall An | Out-Null") || !action.Contains("-LocalPort 8745 -Profile Private"))
            throw new Exception("Unerwarteter Firewall-Aufruf");
        Console.WriteLine("OK  Fester Firewall-Aufruf aus eingebetteter Dienst.ps1");
        using (var response = new HttpResponseMessage())
        {
            if (ServiceStatus.ReadVersion(response) != null) throw new Exception("Fehlende Version übernommen");
            response.Headers.Add(ServiceStatus.VersionHeader, "unbekannt");
            if (ServiceStatus.ReadVersion(response) != null) throw new Exception("Ungültige Version übernommen");
            response.Headers.Remove(ServiceStatus.VersionHeader);
            response.Headers.Add(ServiceStatus.VersionHeader, Updates.Current.ToString());
            if (ServiceStatus.ReadVersion(response) != Updates.Current ||
                ServiceStatus.CompareVersion(Updates.Current) != "Versionen stimmen überein" ||
                ServiceStatus.CompareVersion(new Version(0, 0, 1)) != "Windows-Dienst ist älter" ||
                ServiceStatus.CompareVersion(new Version(Updates.Current.Major + 1, 0, 0)) != "Oberfläche ist älter")
                throw new Exception("Falscher Dienstvergleich");
            Console.WriteLine("OK  Fehlende, ungültige, gleiche, ältere und neuere Dienstversion");
        }
        var folder = Directory.CreateDirectory(Path.Combine(root, "games")).FullName;
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(folder, "imports")).FullName, "demo.lanlib.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            using (var manifest = zip.CreateEntry(Package.Manifest).Open())
                JsonSerializer.Serialize(manifest, new Game("probe", "Testspiel", "1.0.0", "test.exe"), Package.Json);
            zip.CreateEntry("test.exe");
        }
        using var stop = new CancellationTokenSource();
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var started = new TaskCompletionSource<(Catalog, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var updates = new UpdateCheck();
        var publicAddress = "8.8.8.8";
        var host = Hosting.Run([folder, "--local", root], (catalog, _, pin) => started.SetResult((catalog, pin)),
            stop.Token, () => new TestAdminHandler(), key, updates, () => new IpLookup(() => publicAddress));
        try
        {
            var (catalog, pin) = await started.Task.WaitAsync(TimeSpan.FromSeconds(20));
            var origin = new Uri(Package.Read<string>(Path.Combine(root, "endpoint.json")));
            await BlockedFingerprint(origin, root, pin);
            var pins = Directory.CreateDirectory(Path.Combine(root, "service")).FullName;
            var publicFile = Path.Combine(pins, "Fingerprint.txt");
            if (await ServiceStatus.CheckAsync(origin, pins) is not { Fingerprint: null, AllowManual: true } ||
                (await ServiceStatus.CheckAsync(origin, pins, pin)).Fingerprint != pin ||
                (await ServiceStatus.CheckAsync(origin, pins, new string('0', 64))).Fingerprint != null)
                throw new Exception("Manuelle Zertifikatsprüfung");
            Console.WriteLine("OK  Fehlende Datei, manuell geprüfter Fingerabdruck und falscher Wert");
            File.WriteAllText(publicFile, new string('0', 64));
            if ((await ServiceStatus.CheckAsync(origin, pins, pin)).Fingerprint != null)
                throw new Exception("Abweichende Dienstidentität übergangen");
            ServiceStatus.PublishFingerprint(pins, pin);
            var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
            var rules = new FileInfo(publicFile).GetAccessControl().GetAccessRules(true, false, typeof(SecurityIdentifier));
            if (!rules.Cast<FileSystemAccessRule>().Any(r => r.IdentityReference.Equals(users) &&
                r.AccessControlType == AccessControlType.Allow && (r.FileSystemRights & FileSystemRights.Read) == FileSystemRights.Read &&
                (r.FileSystemRights & FileSystemRights.Write) == 0) ||
                (await ServiceStatus.CheckAsync(origin, pins)).Fingerprint != pin)
                throw new Exception("Öffentliche Dienstdatei oder HTTPS-Verbindung fehlerhaft");
            Console.WriteLine("OK  Dienstdatei erneuert, Leserecht und Anmeldung per HTTPS geprüft");
            var connection = await Connection.Discover(origin.AbsoluteUri.TrimEnd('/'));
            using var guest = connection.Open();
            using (var icon = await guest.GetAsync("favicon.ico"))
            {
                var bytes = await icon.Content.ReadAsByteArrayAsync();
                if (!icon.IsSuccessStatusCode || icon.Content.Headers.ContentType?.MediaType != "image/x-icon" ||
                    !bytes.SequenceEqual(File.ReadAllBytes("Server/Server.ico")))
                    throw new Exception("Falsches Favicon");
                Console.WriteLine("OK  Favicon ohne Anmeldung entspricht dem LANlib-Serversymbol");
            }
            guest.DefaultRequestHeaders.Add(WebAdmin.WindowHeader, "wrong");
            await Wait(() => Task.FromResult(catalog.Ready && catalog.Current().Any()), "Testpaket");
            var hash = catalog.Current().Single().Hash;
            var url = "manage/" + hash;
            if ((await guest.GetAsync(url)).IsSuccessStatusCode) throw new Exception("Fremde Fensterkennung akzeptiert");
            Console.WriteLine("OK  Zugriff mit falscher Fensterkennung abgewiesen");
            using var local = connection.Open();
            local.DefaultRequestHeaders.Add(WebAdmin.WindowHeader, key);
            guest.DefaultRequestHeaders.Add("X-LANlib", "1");
            if ((await guest.PostAsJsonAsync("server-update", new {})).StatusCode != System.Net.HttpStatusCode.Unauthorized ||
                (await local.PostAsJsonAsync("server-update", new {})).StatusCode != System.Net.HttpStatusCode.Forbidden ||
                updates.Status.Busy) throw new Exception("Unberechtigte Serveraktualisierung");
            Console.WriteLine("OK  Updateprüfung erfordert Admin-Zugriff und Aktionsheader");
            foreach (var endpointName in new[] { "events", "backups", "internet" })
                if ((await guest.GetAsync(endpointName)).StatusCode != System.Net.HttpStatusCode.Unauthorized)
                    throw new Exception("Unberechtigter Zugriff auf " + endpointName);
            foreach (var endpointName in new[] { "backup", "internet/link", "internet/ip" })
                if ((await guest.PostAsJsonAsync(endpointName, new {})).StatusCode != System.Net.HttpStatusCode.Unauthorized ||
                    (await local.PostAsJsonAsync(endpointName, new {})).StatusCode != System.Net.HttpStatusCode.Forbidden)
                    throw new Exception("Unberechtigter Aufruf von " + endpointName);
            Console.WriteLine("OK  Wartungsfunktionen nur für Administratoren");
            local.DefaultRequestHeaders.Add("X-LANlib", "1");
            foreach (var removed in new[] { "wizard", "lancade" })
                if ((await local.PostAsJsonAsync(removed, new { enabled=false })).StatusCode != System.Net.HttpStatusCode.NotFound)
                    throw new Exception("Veralteter Endpunkt ist aktiv: " + removed);
            Console.WriteLine("OK  Kein Upload-Assistent oder LANcade-Schalter am Server");
            foreach (var invalid in new[]{ new { host="admin@example.org", port=8745 }, new { host="example.org/updates", port=8745 },
                new { host="example.org", port=65536 } })
                if ((await local.PostAsJsonAsync("internet/link", invalid)).StatusCode != System.Net.HttpStatusCode.BadRequest)
                    throw new Exception("Ungültiger Link akzeptiert");
            Console.WriteLine("OK  Link ohne Zugangsdaten, Pfade oder ungültigen Port");
            foreach (var body in new[] { new Catalog.Confirmation(catalog.Revision, [hash], false),
                        new Catalog.Confirmation("stale", [hash], true), new Catalog.Confirmation(catalog.Revision, [], true) })
            {
                using var response = await local.PostAsJsonAsync(url + "/delete", body);
                if (response.StatusCode != System.Net.HttpStatusCode.Conflict || !File.Exists(path))
                    throw new Exception("Unbestätigte oder veraltete Löschung");
            }
            Console.WriteLine("OK  Bestätigung, Katalogstand und Versionsliste serverseitig geprüft");
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                var app = new Application();
                var window = new Window { Width = 1200, Height = 750, ShowInTaskbar = false, Left = -16000, Top = -16000,
                    WindowStartupLocation = WindowStartupLocation.Manual };
                window.Loaded += async (_, _) =>
                {
                    try
                    {
                        await Placement(root);
                        using var browser = new ServerView();
                        window.Content = browser;
                        browser.Failed += message => Console.Error.WriteLine(message);
                        await browser.Connect(origin, pin, key, Path.Combine(root, "app"));
                        var page = browser.CoreWebView2;
                        page.DOMContentLoaded += (_, _) => Console.WriteLine(page.Source);
                        Task<string> Js(string js) => page.ExecuteScriptAsync(js);
                        Task Until(string js, string name) => Wait(async () => await Js(js) == "true", name);
                        await Until("document.querySelectorAll('#games tr').length===1", "Lokale Verwaltung zeigt bestehendes Paket aus imports ohne Internet");
                        var beforeHide=catalog.Revision;
                        await Js("document.querySelector('#games .visibility').click()");
                        await Until("document.querySelector('#games .visibility')?.getAttribute('aria-pressed')==='false' && $('games').textContent.includes('Ausgeblendet')",
                            "Augensymbol blendet Spiel nur im Client aus");
                        if ((await connection.Catalog()).Length!=0 || catalog.Current().Single().Hash!=hash || catalog.Revision==beforeHide ||
                            (await guest.GetAsync("packages/"+hash)).StatusCode!=System.Net.HttpStatusCode.NotFound)
                            throw new Exception("Ausgeblendetes Spiel noch im Client verfügbar");
                        await Js("document.querySelector('#games tr').dispatchEvent(new MouseEvent('contextmenu',{bubbles:true}));$('toggleVisibility').click()");
                        await Until("document.querySelector('#games .visibility')?.getAttribute('aria-pressed')==='true'",
                            "Kontextmenü blendet Spiel wieder ein");
                        if ((await connection.Catalog()).Single().Hash!=hash) throw new Exception("Paket nicht eingeblendet");
                        await Until($"$('version').textContent==='Server {Updates.Current}'", "Laufende Serverversion im eigenständigen Betrieb");
                        var pc = new Presence(Guid.NewGuid(), "Spieler", 0, "", [], null, 0, 0, 0, "", LandashSignedIn: true, PeerStatus: PeerState.Disabled);
                        foreach (var client in new[] { pc, pc with { Id = Guid.NewGuid(), Name = "Alex", ClientVersion = "0.4.2", LandashSignedIn = null, PeerStatus = null },
                            pc with { Id = Guid.NewGuid(), Name = "Kim", ClientVersion = Updates.Current.ToString(), LandashSignedIn = false,
                                Port = 8744, Pin = new string('A',64), PeerStatus = PeerState.Reachable } })
                            (await local.PostAsJsonAsync("presence", client)).EnsureSuccessStatusCode();
                        await Until($"document.querySelector('#clients .pending')?.title==='Update auf {Updates.Current} ausstehend' && " +
                            "document.querySelector('#clients .current')?.textContent==='Aktuell' && $('clients').textContent.includes('Unbekannt')",
                            "Clientversion, Update und Altclient in der PC-Tabelle");
                        await Until("['Spieler|Angemeldet','Kim|Gast','Alex|Keine Angabe'].every(pair=>Array.from($('clients').rows).some(r=>" +
                            "r.querySelector('.connectionType')?.textContent==='LAN' && r.querySelector('b').textContent+'|'+r.querySelector('.clientLogin span')?.textContent===pair))",
                            "Verbundene PCs zeigen LAN und LANdash-Status direkt in der Übersicht");
                        await Until("['Spieler|Deaktiviert','Kim|Erreichbar','Alex|Keine Angabe'].every(pair=>Array.from($('clients').rows).some(r=>" +
                            "r.querySelector('.peerStatus')?.textContent.includes('P2P · LAN') && r.querySelector('b').textContent+'|'+r.querySelector('.peerStatus span')?.textContent===pair))",
                            "P2P im LAN unterscheidet deaktiviert, erreichbar und ältere Clients");
                        await Until("""
                            (() => {
                              const test = (state,external=true,serverOnly=false)=>peerStatus({peerStatus:state,external,serverOnly});
                              return test('Unreachable').querySelector('.warn')?.textContent==='Nicht erreichbar' &&
                                     test('ServerOnly').textContent.includes('Nur Server') &&
                                     test('Reachable',false,true).textContent.includes('Nur Upload') &&
                                     !test('LocalOnly',false).querySelector('.ok') && !test('NoPeer').querySelector('.ok')
                            })()
                            """, "Fehlgeschlagener Test, Serverbezug und unbestätigte Erreichbarkeit getrennt");
                        window.Width = 940;
                        await Task.Delay(350);
                        await Until("""
                            (()=>{
                              const list=data.network.clients;
                              list.push({...list[0],id:'external-test',name:'Sam',external:true,landashSignedIn:true,clientVersion:data.version,updateVersion:null,peerStatus:'Reachable',activity:'Testspiel',down:8257536,up:524288});
                              try { clients() } finally { list.pop() }
                              const row=$('clients').lastElementChild;
                              return row.querySelector('.connectionType')?.textContent==='Internet' &&
                                row.querySelector('.peerStatus')?.textContent.includes('WebRTC') &&
                                row.querySelector('.peerStatus .ok')?.textContent==='Erreichbar' &&
                                row.querySelector('.clientLogin span')?.textContent==='Angemeldet' &&
                                row.querySelector('.pcActivity')?.textContent.includes('Testspiel') &&
                                row.querySelector('.profile').textContent.split('Internet').length===2 &&
                                Array.from($('clients').rows).every(r=>Array.from(r.cells).every(c=>c.scrollWidth<=c.clientWidth))
                            })()
                            """, "Internetkennzeichnung ohne doppelte Angabe im schmalen Serverfenster");
                        using (var image = File.Create(".test/server-connected-pcs.png"))
                            await page.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, image);
                        await Js("clients()");
                        window.Width = 1200;
                        (await local.PostAsJsonAsync("presence", pc with { Outdated = [hash], Down = 9000000 })).EnsureSuccessStatusCode();
                        await Until("!$('clientLink') && !$('tools').textContent.includes('Client-Link kopieren') && !!$('externalLink').getClientRects().length",
                            "Nur der externe Link steht in der Navigation zum Kopieren bereit");
                        await Until("!$('externalLink').disabled && !$('newPackage') && !$('wizard') && !$('lancade') && !$('distribution').getClientRects().length",
                            "Übersicht ohne Assistent und Verteilung");
                        await Js("Object.defineProperty(navigator,'clipboard',{configurable:true,value:{writeText:async s=>window.copied=s}});$('externalLink').click()");
                        await Until("$('linkDialog').open && $('linkPort').value==='8745'", "Erste Einrichtung des externen Links");
                        await Until("$('autoIp').checked && $('linkHost').value==='8.8.8.8' && !$('linkSave').disabled", "Öffentliche IPv4 vom Server");
                        await Js("$('linkPort').value='18445';$('linkSave').click()");
                        await Until("window.copied==='https://8.8.8.8:18445' && !$('linkDialog').open && !data.external", "Automatik mit externem Port");
                        publicAddress = "1.1.1.1";
                        await Js("$('externalLink').click()");
                        await Until("window.copied==='https://1.1.1.1:18445' && !$('externalLink').disabled", "Neue IPv4 beim erneuten Kopieren");
                        publicAddress = "192.168.1.1";
                        await Js("window.copied='';$('externalLink').click()");
                        await Until("!$('externalLink').disabled && !window.copied && $('notice').textContent.includes('nicht ermittelbar')", "Keine alte oder private IPv4 kopiert");
                        await Js("editExternalLink()");
                        await Until("!$('linkError').hidden && !$('autoIp').checked && !$('linkHost').readOnly", "Manuelle Eingabe bei Ausfall");
                        await Js("$('linkHost').value='games.example.org';$('linkPort').value='10443';$('linkSave').click()");
                        await Until("window.copied==='https://games.example.org:10443' && !$('linkDialog').open && !data.external", "Link gespeichert und kopiert, Server bleibt intern");
                        await Js("window.copied='';$('externalLink').click()");
                        await Until("window.copied==='https://games.example.org:10443'", "Externer Link per Klick");
                        await Js("navigator.clipboard.writeText=async()=>{throw Error()};$('externalLink').click()");
                        await Until("$('linkDialog').open && !$('linkFallback').hidden && $('linkFallback').value===window.copied", "Manuelles Kopieren bei gesperrter Zwischenablage");
                        await Js("delete navigator.clipboard;$('linkDialog').close();$('settings').click()");
                        await Until("$('enabled').checked && !!$('limit').getClientRects().length && $('limit').value==='0'", "P2P standardmäßig aktiv und Serverlimit in Einstellungen");
                        await Js("$('enabled').click()");
                        await Until("dirty && !$('save').disabled && $('save').textContent==='P2P und Serverlimit speichern'", "P2P allein aktiviert den gemeinsamen Speichern-Button");
                        await Js("$('save').click()");
                        await Until("!dirty && !data.network.policy.enabled && data.network.policy.serverLimit===0", "Nur P2P ausgeschaltet");
                        await Js("$('enabled').click()");
                        await Js("$('limit').value='4';$('limit').dispatchEvent(new Event('input'));refresh()");
                        await Task.Delay(250);
                        await Until("dirty && $('limit').value==='4'", "Serverlimit bleibt bis zur Übernahme erhalten");
                        await Js("document.querySelector('[aria-controls=history]').click()");
                        await Until("!$('history').hidden && $('distribution').hidden && !$('tools').textContent.includes('Sicherungen')", "Sicherungen nur innerhalb der Einstellungen");
                        await Js("$('backupNow').click()");
                        await Until("!!$('backupFiles').querySelector('a') && !$('backupNow').disabled", "Sicherung über Einstellungen abrufbar");
                        await Until("!$('accountsPage') && !$('externalAccounts') && !document.querySelector('#settingsNav [aria-controls=accountsPage]')",
                            "Servereinstellungen ohne separate Verwaltung der Internetanmeldungen");
                        await Js("document.querySelector('[aria-controls=distribution]').click()");
                        await Until("dirty && $('limit').value==='4' && !$('distribution').hidden", "Seitenwechsel behält ungespeichertes Limit");
                        window.Width = 940;
                        await Task.Delay(350);
                        await Until("document.querySelector('header').scrollWidth<=innerWidth && $('settings').getBoundingClientRect().right<=innerWidth", "Kopfzeile passt ins schmale Fenster");
                        using (var image = File.Create(".test/server-settings.png"))
                            await page.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, image);
                        window.Width = 1200;
                        await Js("$('save').click()");
                        await Until("!dirty && data.network.policy.serverLimit===4 && data.network.policy.enabled", "P2P und Serverlimit gemeinsam übernommen");
                        await Js("document.querySelector('[aria-controls=reachPage]').click()");
                        await Until("$('localOnly').checked && !$('localOnly').disabled && $('internetSwitch').disabled && $('externalPin').textContent.length===64",
                            "Einstellungen zeigen Nur LAN und Fingerabdruck");
                        await Js("$('allowExternal').click(); renderPanel()");
                        await Task.Delay(400);
                        await Until("$('allowExternal').checked && !$('internetSwitch').disabled && !data.external", "Auswahl bleibt bis Speichern erhalten");
                        await Js("window.savedConfirm=window.confirm; window.confirm=()=>true; $('internetSwitch').click()");
                        await Until("$('internetState').textContent.startsWith('Internet aktiv · TCP ') && $('internetSwitch').disabled && $('internetFirewall').hidden", "Internet über Verwaltung einschalten");
                        await Js("window.confirm=window.savedConfirm; delete window.savedConfirm; $('localOnly').click(); $('internetSwitch').click()");
                        await Until("$('internetState').textContent==='Internet ausgeschaltet' && $('internetSwitch').disabled", "Internet über Verwaltung ausschalten");
                        await Js("document.documentElement.dataset.version='0.4.22'; $('allowExternal').click(); refresh()");
                        await Task.Delay(400);
                        await Until("document.documentElement.dataset.version==='0.4.22' && reachDirty", "Kein Neuladen bei ungespeicherter Auswahl");
                        await Js("$('localOnly').click(); refresh()");
                        await Until($"document.documentElement.dataset.version==='{Updates.Current}' && document.querySelectorAll('#games tr').length===1", "Ansicht lädt nach Dienstupdate neu");
                        await Js("delete document.documentElement.dataset.version");
                        await browser.CheckLegacyPage(origin, Updates.Current);
                        await Until($"document.documentElement.dataset.version==='{Updates.Current}' && document.querySelectorAll('#games tr').length===1", "Alte Ansicht ohne Versionskennung ersetzt");
                        await Js("selectPanel('matrix')");
                        await Until("$('availability').textContent.includes('Update nötig')", "Matrix zeigt veraltete Installation");
                        (await local.PostAsJsonAsync("presence", pc with { ActiveHash = hash, Active = "Testspiel", CompletedBytes = 10, Down = 1024 })).EnsureSuccessStatusCode();
                        await Js("$('showLive').click()");
                        await Until("!!$('live').querySelector('progress') && $('live').textContent.includes('Keine Quellenangabe')",
                            "Direktlink zu Live-Transfers und Paketfortschritt ohne Quellendaten bei Altclients");
                        var source1 = pc with { Id = Guid.NewGuid(), Name = "Robin", Up = 4200000 };
                        var source2 = pc with { Id = Guid.NewGuid(), Name = "Chris", Up = 0 };
                        var receiver = pc with { ActiveHash = hash, Active = "Testspiel", CompletedBytes = 100, Down = 9000000,
                            Sources = new(hash, 30, true, [new(source1.Id, 40, true),new(source2.Id, 10, false)]) };
                        foreach (var member in new[] { source1, source2, receiver })
                            (await local.PostAsJsonAsync("presence", member)).EnsureSuccessStatusCode();
                        await Until("""
                            (() => {
                              const row=$('live').rows[0];
                              return row?.cells[0].textContent.includes('Spieler') &&
                               row.cells[2].textContent.includes('30 B · 37,5 %') &&
                               row.cells[2].textContent.includes('50 B · 62,5 %') &&
                               row.cells[3].querySelector('.sending')?.textContent==='Robin' &&
                               $('live').textContent.includes('Sendet an Spieler') &&
                               row.cells[3].textContent.includes('Chris10 B') &&
                               row.cells[3].querySelectorAll('.sending').length===1
                            })()
                            """, "Live-Transfer trennt aktuell liefernde und bisherige PCs, Server und P2P ohne lokale Bytes");
                        using (var image = File.Create(".test/server-transfers.png"))
                            await page.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, image);
                        (await local.PostAsJsonAsync("presence", receiver with {
                            Sources = new(hash, 30, true, [new(source1.Id, 100, true)]) })).EnsureSuccessStatusCode();
                        await Until("$('live').textContent.includes('Keine Quellenangabe') && !$('live').querySelector('.sourceMeter')",
                            "Zu hohe gemeldete Datenmenge verworfen");
                        await Js("selectPanel('journal')");
                        await Until("$('events').textContent.includes('Spieler')", "Verbindungsprotokoll");
                        await Js("selectPanel('overview')");
                        var components = Directory.CreateDirectory(Path.Combine(folder, "components")).FullName;
                        var setup = Path.Combine(components, "runtime-test.lanlib.zip");
                        using (var zip = ZipFile.Open(setup, ZipArchiveMode.Create))
                        {
                            using (var manifest = zip.CreateEntry(Package.Manifest).Open())
                                JsonSerializer.Serialize(manifest, new Game("runtime-test", "Testsetup", "1.0.0", "test.exe"), Package.Json);
                            zip.CreateEntry("test.exe");
                        }
                        await Until("$('componentCount').textContent==='1' && $('count').textContent==='1' && !$('games').textContent.includes('Testsetup')",
                            "Neue Komponenten getrennt von Spielen erkannt");
                        await Js("$('componentTab').click()");
                        await Until("$('games').textContent.includes('Testsetup') && !$('games').textContent.includes('Testspiel')",
                            "Komponenten über eigenen Reiter erreichbar");
                        if (!(await connection.Catalog()).Any(r => r.Game.Id == "runtime-test") || !File.Exists(Sidecar.Xml(setup)))
                            throw new Exception("Setup oder Metadaten fehlen");
                        await Js("$('gameTab').click()");
                        await Js("$('checkUpdate').click()");
                        await Until("$('checkUpdate').disabled && $('updateStatus').textContent.includes('Suche')", "Serverprüfung im Programm");
                        await Wait(() => Task.FromResult(updates.Status.Busy), "Prüfung beim Server angekommen");
                        await Until("!requestingUpdate", "Prüfung vom Server bestätigt");
                        updates.Set("Testversion ist aktuell.", false);
                        await Js("refresh()");
                        await Until("!$('checkUpdate').disabled && $('updateStatus').textContent.includes('aktuell')", "Ergebnis der Serverprüfung");
                        await Until("document.fonts.check('800 28px Display') && document.fonts.check('500 16px Chakra')", "Lokale Schriften");
                        await Task.Delay(400);
                        using (var image = File.Create(".test/server-window.png"))
                            await page.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, image);
                        await Js("document.querySelector('#games b').click()");
                        await Until("document.querySelector('#editor').open", "Gemeinsamer Editor");
                        await Js("""
                          form.elements.namedItem('Title').value='Neuer Titel';
                          form.elements.namedItem('Status').value='Funktioniert';
                          const canvas=document.createElement('canvas');canvas.width=12;canvas.height=12;
                          canvas.toBlob(blob=>{
                            for(const id of ['artFile','logoFile','shotFile']){
                             const dt=new DataTransfer();dt.items.add(new File([blob],'test.png',{type:'image/png'}));
                             $(id).files=dt.files;$(id).onchange()
                            }
                            $('commit').click()
                          });
                          """);
                        await Until("!document.querySelector('#editor').open && document.querySelector('#games').textContent.includes('Neuer Titel')",
                            "Speichern und Aktualisieren im Programm");
                        if (catalog.Current().Single(r => r.Hash == hash).Details is not { Status: GameStatus.Funktioniert, Logo: not null, Screenshots.Length: 1 })
                            throw new Exception("Grafiken fehlen");
                        (await local.PostAsJsonAsync("backup", new {})).EnsureSuccessStatusCode();
                        var backups = await local.GetFromJsonAsync<string[]>("backups");
                        using (var zip = new ZipArchive(new MemoryStream(await local.GetByteArrayAsync("backups/" + backups!.First()))))
                        {
                            if (!zip.Entries.Any(e => e.FullName.EndsWith("metadata.xml")) ||
                                !zip.Entries.Any(e => e.FullName.EndsWith(".png")) || zip.GetEntry("server.json") == null ||
                                zip.Entries.Any(e => e.FullName.EndsWith(".zip") || e.FullName.Contains("sessions") || e.FullName.EndsWith(".pfx")))
                                throw new Exception("Unvollständige oder ungeeignete Sicherung");
                        }
                        Console.WriteLine("OK  Sicherung mit Metadaten und Bildern ohne Archive und Zugangsdaten");
                        window.Content = null;
                        browser.Dispose();
                        using var remote = new ServerView();
                        window.Content = remote;
                        await remote.Connect(origin, pin, null, Path.Combine(root, "web"));
                        page = remote.CoreWebView2;
                        await Until("!!document.querySelector('#login')", "Browser ohne lokalen Schlüssel fordert Login");
                        const string iconLoaded = "document.querySelector('link[rel=icon]')?.href===location.origin+'/favicon.ico'";
                        await Until(iconLoaded, "Favicon auf der Anmeldeseite verlinkt");
                        if (await remote.DashboardVersion(origin) != null) throw new Exception("Login meldet eine Dashboard-Version");
                        await Js("document.querySelector('#login').value='intern';document.querySelector('#password').value='test';document.querySelector('button').click()");
                        await Until("document.querySelectorAll('#games tr').length===1", "Angemeldeter Admin sieht dieselbe Verwaltung");
                        var cookie = (await page.CookieManager.GetCookiesAsync(origin.AbsoluteUri)).Single(c => c.Name == "__Host-LANlib");
                        if (cookie.IsSession || !cookie.IsHttpOnly || !cookie.IsSecure || cookie.Expires.ToUniversalTime() < DateTime.UtcNow.AddDays(30))
                            throw new Exception("Kein geschütztes dauerhaftes Cookie");
                        Console.WriteLine("OK  WebView2 behält das geschützte Admin-Cookie über die Browsersitzung hinaus");
                        string sessionFile = Path.Combine(root, "web", "server-window.bin");
                        await Wait(() => Task.FromResult(File.Exists(sessionFile)), "Verschlüsselte Sitzung des Serverfensters gespeichert");
                        if (File.ReadAllText(sessionFile).Contains(cookie.Value)) throw new Exception("Admin-Cookie im Klartext");
                        await Until(iconLoaded, "Favicon in der Webverwaltung verlinkt");
                        if (await remote.DashboardVersion(origin) != Updates.Current) throw new Exception("Versionsabruf der Webverwaltung");
                        Console.WriteLine("OK  Versionsvergleich über angemeldete Webverwaltung für ältere Dienste");
                        await Until($"$('version').textContent==='Server {Updates.Current}' && $('version').nextElementSibling===$('checkUpdate') && !$('checkUpdate').hidden",
                            "Serverversion neben der Updateprüfung in der Webverwaltung");
                        await Until("$('componentCount').textContent==='1' && $('games').textContent.includes('Neuer Titel')",
                            "Browser zeigt getrennte Paketarten");
                        await Until("!$('lancade') && !!$('lancadeInfo') && $('limit').value==='4'", "Browser zeigt LANcade-Status und Serverlimit");
                        catalog.ReportLancadeAccessDenied();
                        await Js("refresh()");
                        await Until("$('lancadeInfo').textContent.includes('Änderungszugriff') && $('repairLancade').hidden",
                            "Zugriffsfehler sichtbar, keine Dienstreparatur im eigenständigen Betrieb");
                        bool firewallRequested = false;
                        remote.ConfigureFirewall += () => firewallRequested = true;
                        await Js("message('internet-firewall')");
                        await Wait(() => Task.FromResult(firewallRequested), "Firewall-Anforderung ohne Skriptpfad oder Parameter");
                        bool requested = false;
                        remote.RepairLancade += () => requested = true;
                        await Js("data.service=true;renderLancade();if(!$('repairLancade').hidden)$('repairLancade').click()");
                        await Wait(() => Task.FromResult(requested), "Lokale Reparaturanforderung ohne Pfadangabe im Dienstfenster");
                        await Js("data.service=true");
                        page.PostWebMessageAsString("lancade-access-repaired");
                        await Wait(() => Task.FromResult(!catalog.LancadeAccessDenied && catalog.LancadeEnabled),
                            "Nach lokaler Reparatur neue Prüfung über die angemeldete Sitzung angefordert");
                        using (var afterSave = new Catalog(folder, root, TimeSpan.FromSeconds(15)))
                            if (!afterSave.LancadeEnabled) throw new Exception("Aktivierung verloren");
                        await Js("$('checkUpdate').click()");
                        await Wait(() => Task.FromResult(updates.Status.Busy), "Serverprüfung als angemeldeter Admin");
                        updates.Set("", false);
                        await Js("document.querySelector('#games td:last-child button').click();document.querySelector('[data-action=delete]').click()");
                        await Until("document.querySelector('#deletion').open", "Löschbestätigung im Browser");
                        await Js("document.querySelector('#deletion [data-close]').click()");
                        await Until("editing===null && !document.querySelector('#deletion').open", "Löschen abgebrochen");
                        if (!File.Exists(path)) throw new Exception("Abbruch ignoriert");
                        await Js("document.querySelector('#games td:last-child button').click();document.querySelector('[data-action=delete]').click()");
                        await Until("document.querySelector('#deletion').open", "Erneute Bestätigung");
                        await Js("document.querySelector('#confirm').click()");
                        await Wait(() => Task.FromResult(!File.Exists(path) && !Directory.Exists(Sidecar.Folder(path))),
                            "Bestätigte Löschung des isolierten Testpakets und Side-Ordners");
                        window.Content = null;
                        remote.Dispose();
                        using (var copy = new ServerView())
                        {
                            window.Content = copy;
                            await copy.Connect(origin, pin, null, Path.Combine(root, "other-web"));
                            page = copy.CoreWebView2;
                            await Until("!!document.querySelector('#login')", "Serverfenster aus anderem Ordner startet abgemeldet");
                            window.Content = null;
                        }
                        stop.Cancel();
                        await host;
                        using var nextStop = new CancellationTokenSource();
                        var ready = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                        var next = Hosting.Run([folder, "--local", root], (_, _, identity) => ready.SetResult(identity),
                            nextStop.Token, () => throw new Exception("Unerwartete erneute LANdash-Anmeldung"));
                        try
                        {
                            if (await ready.Task.WaitAsync(TimeSpan.FromSeconds(15)) != pin) throw new Exception("Identität geändert");
                            var endpoint = new Uri(Package.Read<string>(Path.Combine(root, "endpoint.json")));
                            using var reopened = new ServerView();
                            window.Content = reopened;
                            await reopened.Connect(endpoint, pin, null, Path.Combine(root, "web"));
                            page = reopened.CoreWebView2;
                            await Until("typeof data==='object' && !!data?.version && !data.desktop",
                                "Admin bleibt nach Server- und Fensterneustart angemeldet");
                            await Until("data.externalLink==='https://games.example.org:10443' && $('limit').value==='4'", "Link und Serverlimit nach Neustart erhalten");
                            await Js("$('logout').click()");
                            await Until("!!document.querySelector('#login')", "Abmelden nach Neustart");
                            await Wait(() => Task.FromResult(!File.Exists(sessionFile)), "Abmeldung entfernt die verschlüsselte Fenstersitzung");
                            if ((await page.CookieManager.GetCookiesAsync(endpoint.AbsoluteUri)).Any(c => c.Name == "__Host-LANlib"))
                                throw new Exception("Cookie nach Abmeldung vorhanden");
                        }
                        finally { nextStop.Cancel(); await next; }
                        done.SetResult();
                    }
                    catch (Exception ex) { done.TrySetException(ex); }
                    finally { window.Close(); }
                };
                app.Run(window);
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            await done.Task.WaitAsync(TimeSpan.FromSeconds(90));
            thread.Join(5000);
        }
        finally { stop.Cancel(); await host; }
    }
}
