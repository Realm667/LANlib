using LANlib;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

static class InternetChecks
{
    static string? Pin;
    sealed class Dashboard : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken token)
        {
            if (req.RequestUri!.AbsoluteUri != "https://landash.dg-media.com/?api&lanlib=1") throw new Exception();
            var body=await req.Content!.ReadFromJsonAsync<JsonElement>(token);
            var ticket=req.Headers.Authorization?.Parameter;
            if(req.Headers.Authorization?.Scheme!="Bearer" || body.GetProperty("action").GetString()!="redeemTicket" ||
                body.GetProperty("fingerprint").GetString()!=Pin || body.EnumerateObject().Count()!=2 ||
                ticket is not {Length:64} || ticket[0]=='0') return new(HttpStatusCode.Unauthorized);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new {
                profile = new { nickname = "Test"+ticket[0], profileId = new string(ticket[0],32) } }) };
        }
    }

    static void Check(bool success, string name)
    {
        if (!success) throw new Exception(name);
        Console.WriteLine("OK  " + name);
    }

    public static async Task Run(string root)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var app = new Application();
            var grid = new Grid();
            var window = new Window { Width = 400, Height = 300, Left = -16000, Top = -16000,
                Content = grid, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual };
            window.Loaded += async (_,_) =>
            {
                try { await Scenario(root, grid); done.SetResult(); }
                catch (Exception ex) { done.TrySetException(ex); }
                finally { window.Close(); }
            };
            app.Run(window);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(110));
        thread.Join(3000);
    }

    static async Task Scenario(string root, Grid grid)
    {
        var games = Directory.CreateDirectory(Path.Combine(root,"games")).FullName;
        var oldId = Guid.NewGuid();
        var oldToken = new string('C',64);
        var pendingToken = new string('D',64);
        var profile = new string('1',32);
        static string Hash(string token) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(token)));
        var created = DateTimeOffset.UtcNow;
        File.WriteAllText(Path.Combine(root,"internet-access.json"),JsonSerializer.Serialize(new[] {
            new {id=oldId,profile,name="Bestehend",digest=Hash(oldToken),approved=true,created},
            new {id=Guid.NewGuid(),profile,name="Offen",digest=Hash(pendingToken),approved=false,created}
        }));
        var sample = Directory.CreateDirectory(Path.Combine(root,"fixture")).FullName;
        Package.Write(Path.Combine(sample,Package.Manifest),new Game("sample","Test","1.0.0","demo.exe"));
        File.WriteAllBytes(Path.Combine(sample,"demo.exe"),RandomNumberGenerator.GetBytes(9000000));
        Package.Pack(sample,games);
        var arcade=Directory.CreateDirectory(Path.Combine(root,"arcade")).FullName;
        Package.Write(Path.Combine(arcade,Package.Manifest),new Game("lancade","LANcade","1.0.0","LANcade.exe"));
        File.WriteAllBytes(Path.Combine(arcade,"LANcade.exe"),[1,2,3]);
        Package.Pack(arcade,Path.Combine(games,"lancade-github"));
        using var stop = new CancellationTokenSource();
        var key = Guid.NewGuid().ToString();
        var ready = new TaskCompletionSource<Catalog>(TaskCreationOptions.RunContinuationsAsynchronously);
        var host = Hosting.Run([games,"--local",root],(cat,_,_)=>ready.SetResult(cat),stop.Token,()=>new Dashboard(),key);
        try
        {
            var cat = await ready.Task.WaitAsync(TimeSpan.FromSeconds(15));
            for(int i=0;i<100&&!cat.Ready;i++) await Task.Delay(100);
            var lan = await Connection.Discover(Package.Read<string>(Path.Combine(root,"endpoint.json")));
            using var admin = lan.Open();
            admin.DefaultRequestHeaders.Add(WebAdmin.WindowHeader,key);
            admin.DefaultRequestHeaders.Add("X-LANlib","1");
            async Task<JsonElement> Status() => await admin.GetFromJsonAsync<JsonElement>("internet");
            Check(!(await Status()).GetProperty("enabled").GetBoolean(),"Internetzugang standardmäßig aus");
            using var guest = lan.Open();
            var arcadeItem=cat.Current().Single(r=>r.Game.Id=="lancade");
            var arcadePath="manage/"+arcadeItem.Hash+"/visibility";
            Check((await guest.GetFromJsonAsync<Release[]>("games"))!.Single().Game.Id=="sample" &&
                (await admin.GetAsync("manage/"+arcadeItem.Hash)).IsSuccessStatusCode,
                "LANcade bleibt im Server-Editor, auch der bisherige Clientkatalog blendet es aus");
            (await admin.PostAsJsonAsync(arcadePath,new {visible=true})).EnsureSuccessStatusCode();
            Check((await lan.Catalog()).Any(r=>r.Game.Id=="lancade") &&
                Package.Read<HashSet<string>>(Path.Combine(root,"hidden-games.json")).Count==0,
                "LANcade lässt sich ohne Clientupdate einblenden");
            (await admin.PostAsJsonAsync(arcadePath,new {visible=false})).EnsureSuccessStatusCode();
            Check((await guest.PostAsJsonAsync("internet",new {enabled=true})).StatusCode==HttpStatusCode.Unauthorized,
                "Gast darf Internetzugriff nicht einschalten");
            async Task Enable(bool enabled) => (await admin.PostAsJsonAsync("internet",new {enabled})).EnsureSuccessStatusCode();
            await Enable(true);
            var port=(await Status()).GetProperty("port").GetInt32();
            var remote=lan with {Address=$"https://127.0.0.1:{port}/"};
            using var anonymous=remote.Open();
            using var old=(remote with {InternetToken=oldToken}).Open();
            using var pending=(remote with {InternetToken=pendingToken}).Open();
            Check((await old.GetAsync("access")).IsSuccessStatusCode,"Bestehende PC-Anmeldung bleibt gültig");
            Check((await pending.GetAsync("access")).StatusCode==HttpStatusCode.Unauthorized &&
                (await Status()).GetProperty("devices").GetArrayLength()==1,"Offene Altanfragen erfordern einen neuen LANdash-Nachweis");
            Check((await anonymous.GetAsync("games")).StatusCode==HttpStatusCode.Unauthorized,"Anonymer Katalogzugriff gesperrt");
            Check((await anonymous.PostAsJsonAsync("pair",new {code="000000"})).StatusCode==HttpStatusCode.Unauthorized,"Alte Codeanmeldung deaktiviert");
            Pin=lan.Fingerprint;
            Check((await anonymous.PostAsJsonAsync("account-login",new {ticket=new string('0',64)})).StatusCode==HttpStatusCode.Unauthorized,"Anmeldung ohne LANdash-Freigabe abgewiesen");
            Check((await anonymous.PostAsJsonAsync("account-login",new {ticket="123456"})).StatusCode==HttpStatusCode.BadRequest,"Keine Anmeldung mit Einmalcode");
            async Task<(Connection,Guid)> Login(char accountId)
            {
                using var pair=await anonymous.PostAsJsonAsync("account-login",new {ticket=new string(accountId,64)});
                pair.EnsureSuccessStatusCode();
                var result=await pair.Content.ReadFromJsonAsync<JsonElement>();
                Check(result.GetProperty("profileId").GetString()==new string(accountId,32)&&!result.TryGetProperty("profileToken",out _),
                    "Server bestätigt Identität ohne LANdash-Profilzugang");
                var account=remote with {InternetToken=result.GetProperty("token").GetString()};
                var id=result.GetProperty("id").GetGuid();
                using var check=account.Open();
                Check((await check.GetAsync("access")).IsSuccessStatusCode && (await check.GetAsync("games")).IsSuccessStatusCode,
                    "LANdash-Konto hat sofort Katalogzugriff ohne PC-Freigabe");
                return (account,id);
            }
            var (one,id)=await Login('1');
            var (two,secondId)=await Login('2');
            Check((await Status()).GetProperty("devices").EnumerateArray().Count(a=>a.GetProperty("approved").GetBoolean())==3,
                "Keine offenen PC-Anfragen nach der Anmeldung");
            Check((await admin.PostAsJsonAsync("internet/decision",new {id,approve=true})).StatusCode==HttpStatusCode.BadRequest,
                "Manuelle PC-Freigabe deaktiviert");
            var routes = ServerAddresses.Parse(lan.Address,"127.0.0.1",port.ToString(),ConnectionMode.Automatic);
            Check(routes.Lan == lan.Address && routes.Internet == remote.Address, "Zwei getrennte Adressen einschließlich externem Port");
            Check(ServerAddresses.FromLegacy(new Connection("https://old:8745/",lan.Fingerprint)).Lan == null &&
                ServerAddresses.FromLegacy(lan).Lan == lan.Address,"Bestehende Einstellungen übernehmen");
            var externalRoute = routes.ExternalAlternative(lan,one.InternetToken);
            Check(externalRoute == one && (await externalRoute!.Catalog()).Length == 1, "LAN zu Internet mit gekoppeltem Zugang");
            var back = routes.LocalAlternative(one,[new("fremd",new Connection("https://other.invalid:8743/",new string('a',64)))]);
            Check(back == lan && back!.InternetToken == null && (await back.Catalog()).Length==1, "Zurück zum LAN ohne Internet-Zugangsdaten");
            var moved = lan with { Address = "https://192.168.1.12:8743/" };
            Check(routes.LocalAlternative(one,[new("bekannt",moved)]) == moved, "Geänderte lokale Adresse erkannt");
            Check((routes with { Mode = ConnectionMode.Internet }).LocalAlternative(one,[new("lokal",lan)]) == null &&
                (routes with { Mode = ConnectionMode.Lan }).ExternalAlternative(lan,one.InternetToken) == null &&
                routes.ExternalAlternative(lan,null)==null, "Erzwungener Modus und fehlende Freigabe verhindern Wechsel");
            var publicUrl = ServerAddresses.PublicLink("games.example.org",10443);
            Check(publicUrl == "https://games.example.org:10443" &&
                ServerAddresses.TrySplitPublicLink(publicUrl, out var link) &&
                link is {Port:10443, Host:"games.example.org"} &&
                !ServerAddresses.TrySplitPublicLink("https://user@example.org:8745/",out _),
                "Externer Link übernimmt Host und Port ohne Zugangsdaten");
            var https = ServerAddresses.Parse("example.lan","example.org","443",ConnectionMode.Automatic);
            Check(Connection.Endpoint(https.Internet!).Port==443 && Connection.Endpoint(https.Lan!).Port==8743, "Externer HTTPS-Standardport bleibt erhalten");
            foreach(string invalidPort in new[]{"0","65536","abc"})
            {
                try { ServerAddresses.Parse("localhost","example.org",invalidPort,ConnectionMode.Automatic); throw new Exception("Ungültiger Port übernommen"); }
                catch(ArgumentException) { }
            }
            Check(true,"Ungültige Ports zurückgewiesen");
            var saved=File.ReadAllText(Path.Combine(root,"internet-access.json"));
            Check(!saved.Contains(one.InternetToken!)&&!saved.Contains(new string('b',64)),"Keine Zugangsdaten im Klartext");
            using var client=one.Open();
            Check((await client.PostAsJsonAsync("internet/link",new {host="test.invalid",port=8745})).StatusCode
                == HttpStatusCode.NotFound,"Keine Änderung des externen Links über das Internet");
            foreach(var path in new[]{"","status","login","internet","backups","events"})
                Check((await client.GetAsync(path)).StatusCode==HttpStatusCode.NotFound,"Keine Verwaltung extern · /"+path);
            Check((await client.PostAsJsonAsync("internet/ip",new {})).StatusCode==HttpStatusCode.NotFound,
                "Keine IP-Abfrage über das Internet");
            var catalog=await one.Catalog();
            var item=catalog.Single();
            var visibility="manage/"+item.Hash+"/visibility";
            var tile="art/"+item.Hash+"/tile";
            Check((await anonymous.GetAsync(tile)).StatusCode==HttpStatusCode.Unauthorized &&
                (await client.GetAsync(tile)).Content.Headers.ContentType?.MediaType=="image/jpeg",
                "Internetvorschau nur für angemeldete Clients");
            Check((await guest.PostAsJsonAsync(visibility,new {visible=false})).StatusCode==HttpStatusCode.Unauthorized &&
                (await client.PostAsJsonAsync(visibility,new {visible=false})).StatusCode==HttpStatusCode.NotFound,
                "Nur die Serververwaltung ändert die Sichtbarkeit");
            (await admin.PostAsJsonAsync(visibility,new {visible=false})).EnsureSuccessStatusCode();
            Check((await client.GetAsync(tile)).StatusCode==HttpStatusCode.NotFound &&
                (await admin.GetAsync(tile)).StatusCode==HttpStatusCode.NotFound,
                "Ausgeblendete Vorschau bleibt auch nach Cache-Treffer gesperrt");
            Check((await one.Catalog()).Length==0 && (await lan.Catalog()).Length==0 &&
                (await client.GetAsync("packages/"+item.Hash)).StatusCode==HttpStatusCode.NotFound &&
                Package.Read<HashSet<string>>(Path.Combine(root,"hidden-games.json")).SetEquals(["lancade","sample"]),
                "Auswahl gespeichert und im Internet sowie LAN wirksam");
            (await admin.PostAsJsonAsync(visibility,new {visible=true})).EnsureSuccessStatusCode();
            Check((await two.Catalog()).Single().Hash==item.Hash,"Wieder eingeblendet ohne erneuten Import");
            var seed=new Library(Path.Combine(root,"seed"));
            var target=new Library(Path.Combine(root,"target"));
            await seed.Install(item,one,false,_=>{},default,prepare:true);
            await using var a=new PeerSession(one,seed,new(),rtc:new InternetPeers(grid,Path.Combine(root,"web1")){LocalTest=true});
            await using var b=new PeerSession(two,target,new(),rtc:new InternetPeers(grid,Path.Combine(root,"web2")){LocalTest=true});
            a.SetPlayer("Test1","Beispiel Spieler");
            await a.Start(catalog);
            await b.Start(catalog);
            await a.Announce();
            await b.Announce();
            Check(a.PeerCount==1&&b.PeerCount==1,"Zwei externe WebRTC-Teilnehmer");
            var status=await admin.GetFromJsonAsync<JsonElement>("status");
            Check(status.GetProperty("profiles").EnumerateArray().Any(p=>p.GetProperty("id").GetGuid()==id &&
                p.GetProperty("realName").GetString()=="Beispiel Spieler") &&
                !status.GetProperty("network").GetRawText().Contains("Beispiel Spieler"),
                "Vollständiger Name externer Spieler nur in der lokalen Serveransicht");
            await using var local=new PeerSession(lan,seed,new());
            await local.Start(catalog,true);
            Check(local.PeerCount==0,"Getrennte Peer-Verzeichnisse");
            await target.Install(item,two,false,_=>{},default,b,true);
            Console.WriteLine($"WebRTC {b.FromPeers} / Server {b.FromServer}");
            Check(b.FromPeers==item.Bytes&&b.FromServer==0,"Paket vollständig über WebRTC geladen und verifiziert");
            (await admin.PostAsJsonAsync("internet/decision",new {id,approve=false})).EnsureSuccessStatusCode();
            Check((await client.GetAsync("games")).StatusCode==HttpStatusCode.Unauthorized,"Individueller Entzug");
            Check((await old.GetAsync("access")).IsSuccessStatusCode,"Anderer PC desselben Kontos bleibt angemeldet");
            await b.Announce();
            Check(b.PeerCount==0,"Gesperrter Peer entfernt");
            File.Delete(target.Archive(item));
            await target.Install(item,two,false,_=>{},default,b,true);
            Check(b.FromServer==item.Bytes,"Server-Fallback");
            (await admin.PostAsJsonAsync("policy",new Policy(true,1))).EnsureSuccessStatusCode();
            using var external=two.Open();
            using var transfer=await external.GetAsync("packages/"+item.Hash,HttpCompletionOption.ResponseHeadersRead);
            transfer.EnsureSuccessStatusCode();
            var stream=await transfer.Content.ReadAsStreamAsync();
            var buffer=new byte[65536];
            int bytes=await stream.ReadAsync(buffer);
            Check(bytes>0,"Externer Download läuft");
            await Enable(false);
            using var timeout=new CancellationTokenSource(4000);
            try
            {
                int n;
                while((n=await stream.ReadAsync(buffer,timeout.Token))!=0) bytes+=n;
            }
            catch(IOException) { }
            Check(bytes<item.Bytes,"Laufender Download abgebrochen");
            await b.Announce();
            Check(!b.Enabled&&!(await Status()).GetProperty("enabled").GetBoolean(),"Globaler Schalter beendet externe Freigabe");
            Check((await lan.Catalog()).Length==1,"LAN läuft weiter");
            await Enable(true);
            port=(await Status()).GetProperty("port").GetInt32();
            using var restored=(two with {Address=$"https://127.0.0.1:{port}/"}).Open();
            Check((await restored.GetAsync("access")).IsSuccessStatusCode,"Freigabe nach erneutem Aktivieren erhalten");
            (await restored.PostAsync("disconnect",null)).EnsureSuccessStatusCode();
            Check((await restored.GetAsync("access")).StatusCode==HttpStatusCode.Unauthorized &&
                !(await Status()).GetProperty("devices").EnumerateArray().Any(a=>a.GetProperty("id").GetGuid()==secondId),
                "Abmeldung entfernt Zugang");
            await Enable(false);
        }
        finally { stop.Cancel(); await host; }
    }
}
