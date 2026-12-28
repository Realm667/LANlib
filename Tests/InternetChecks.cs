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
            var action=body.GetProperty("action").GetString();
            if(req.Headers.Authorization?.Scheme!="Bearer" || action is not ("redeemTicket" or "redeemRating") ||
                body.GetProperty("fingerprint").GetString()!=Pin || body.EnumerateObject().Count()!=2 ||
                ticket is not {Length:64} || ticket[0]=='0') return new(HttpStatusCode.Unauthorized);
            if(action=="redeemRating")
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new {
                    profile = new { nickname = ticket[0]=='3' ? "Umbenannt" : "Test"+ticket[0],
                        profileId = new string(ticket[0],32), ratingId = new string(ticket[0]=='3' ? '1' : ticket[0],32) } }) };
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
        var command = PeerFirewall.Command(@"C:\LAN Test\LANlib.exe");
        Check(command.Verb == "runas" && command.UseShellExecute &&
            command.FileName == Path.Combine(Environment.SystemDirectory, "netsh.exe") &&
            command.ArgumentList.Contains("dir=in") && command.ArgumentList.Contains("profile=private") &&
            command.ArgumentList.Contains("protocol=TCP") && command.ArgumentList.Contains("localport=8744") &&
            command.ArgumentList.Contains("remoteip=LocalSubnet") && command.ArgumentList.Contains("edge=no") &&
            command.ArgumentList.Contains(@"program=C:\LAN Test\LANlib.exe"),
            "Firewall nur für die Client-EXE im privaten Subnetz und TCP 8744");
        Check(PeerFirewall.MatchesPort(6,"80,8743-8745") && PeerFirewall.MatchesPort(6,"8744") &&
            PeerFirewall.MatchesPort(256,null) && !PeerFirewall.MatchesPort(17,"8744") &&
            !PeerFirewall.MatchesPort(6,"8743,8745"), "Firewall trennt TCP, UDP und Portbereiche");
        Console.WriteLine("Firewall-Leseprüfung · " + PeerFirewall.Inspect(Environment.ProcessPath!));
        Check(PeerSession.ProbeResult(HttpStatusCode.NotFound)==LanPeerState.ServerUnsupported &&
            PeerSession.ProbeResult(HttpStatusCode.BadGateway)==LanPeerState.Unreachable &&
            PeerSession.ProbeResult(HttpStatusCode.OK)==LanPeerState.Unconfirmed &&
            PeerSession.ProbeResult(HttpStatusCode.NoContent)==LanPeerState.Reachable,
            "Rücktest unterscheidet ältere Server, fehlgeschlagene und bestätigte Verbindungen");
        int children = grid.Children.Count;
        Check(await InternetPeers.CheckWebRtc(grid, root) && grid.Children.Count == children,
            "Lokaler WebRTC-Systemcheck mit Datenkanal und vollständigem Abbau");
        var games = Directory.CreateDirectory(Path.Combine(root,"games")).FullName;
        var oldId = Guid.NewGuid();
        var oldToken = new string('C',64);
        var pendingToken = new string('D',64);
        var profile = new string('1',32);
        static string Hash(string token) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(token)));
        var created = DateTimeOffset.UtcNow;
        var accessFile = Path.Combine(SessionFolder.For(root), "internet-access.bin");
        SessionStore.Write(accessFile, JsonSerializer.SerializeToElement(new[] {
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
                Package.Read<ServerOptions>(Path.Combine(root,ServerSettings.Name)).HiddenGames.Count==0,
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
            var saved=File.ReadAllText(accessFile);
            Check(!saved.Contains(one.InternetToken!)&&!saved.Contains(new string('b',64))&&!saved.Contains("digest") &&
                SessionStore.Read<JsonElement[]>(accessFile)?.Any(e => e.GetProperty("digest").GetString() == Hash(one.InternetToken!)) == true &&
                !File.Exists(Path.Combine(root,"internet-access.json")),
                "Internet-Anmeldungen verschlüsselt im Serverprofil");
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
            var voteUrl = "ratings/"+item.Game.Id;
            async Task<HttpStatusCode> Vote(HttpClient http, int stars, char voter)
            {
                using var result=await http.PostAsJsonAsync(voteUrl,new RatingVote(stars,new string(voter,64)));
                return result.StatusCode;
            }
            Check((await guest.PostAsJsonAsync(voteUrl,new {stars=5,nickname="Test1"})).StatusCode==HttpStatusCode.Unauthorized &&
                await Vote(guest,4,'0')==HttpStatusCode.Unauthorized && await Vote(client,5,'2')==HttpStatusCode.Unauthorized,
                "Keine Bewertung ohne LANdash oder mit fremder Internetanmeldung");
            Check(await Vote(client,6,'1')==HttpStatusCode.BadRequest && await Vote(guest,-1,'1')==HttpStatusCode.BadRequest &&
                (await guest.PostAsJsonAsync("ratings/runtime-directx",new RatingVote(3,new string('1',64)))).StatusCode==HttpStatusCode.NotFound,
                "Nur 1 bis 5 Sterne und explizites Zurücknehmen für Spiele");
            var beforeRating=cat.Revision;
            var submitted=await Task.WhenAll(Vote(client,5,'1'),Vote(guest,4,'2'),Vote(guest,4,'4'),Vote(guest,5,'5'),Vote(guest,3,'6'));
            var ratings=(await one.Listing()).Ratings[item.Game.Id];
            var localRatings=(await lan.Listing()).Ratings[item.Game.Id];
            Check(submitted.All(s=>s==HttpStatusCode.OK) && ratings.Length==5 && ratings.Average(v=>v.Stars)==4.2 &&
                cat.Revision!=beforeRating && ratings.SequenceEqual(localRatings),
                "Fünf gleichzeitige LAN- und Internetstimmen ergeben 4,2 Sterne auf beiden Wegen");
            async Task<PlayerRating[]> AdminVotes()
            {
                var releases=(await admin.GetFromJsonAsync<JsonElement>("status")).GetProperty("releases");
                var votes=releases.EnumerateArray().Single(r=>r.GetProperty("hash").GetString()==item.Hash).GetProperty("ratings");
                Check(votes.EnumerateArray().All(v=>v.EnumerateObject().All(p=>p.Name is "nickname" or "stars")),
                    "Admin sieht ausschließlich Nickname und Sterne je Stimme");
                return votes.Deserialize<PlayerRating[]>(Package.Json)!;
            }
            Check((await AdminVotes()).SequenceEqual(ratings),"Serverübersicht zeigt dieselben Stimmen wie der Client");
            var alpha=item with { Game=item.Game with { Id="alpha",Title="Alpha" } };
            var beta=item with { Game=item.Game with { Id="beta",Title="Beta" } };
            var unrated=item with { Game=item.Game with { Id="unrated",Title="A" } };
            Release[] candidates=[unrated,beta,alpha,item];
            var scores=CatalogCache.Refresh(null,candidates);
            scores.Ratings[item.Game.Id]=ratings;
            scores.Ratings["alpha"]=[new("Test",4)];
            scores.Ratings["beta"]=[new("Test",3),new("Zwei",5)];
            Check(ClientCatalog.ByRating(candidates,scores,true).SequenceEqual([item,alpha,beta,unrated]) &&
                ClientCatalog.ByRating(candidates,scores,false).SequenceEqual([alpha,beta,item,unrated]),
                "Sortierung nach Schnitt in beide Richtungen, Gleichstand alphabetisch und ohne Stimmen zuletzt");
            var persisted = new Catalog(games, root, TimeSpan.FromSeconds(15)) { Files=cat.Files };
            persisted.LoadRatings();
            Check(persisted.Listing().Ratings[item.Game.Id].SequenceEqual(ratings) &&
                !JsonSerializer.Serialize(ratings).Contains(new string('1',32)), "Bewertungen überstehen Neustart ohne öffentliche Konto-IDs");
            Check(await Vote(guest,2,'3')==HttpStatusCode.OK && (await two.Listing()).Ratings[item.Game.Id] is { Length:5 } updated &&
                updated.Contains(new PlayerRating("Umbenannt",2)) && !updated.Any(v=>v.Nickname=="Test1"),
                "Gleiche Stimme nach Umbenennung und neuer Profil-ID aktualisiert");
            Check(await Vote(guest,0,'3')==HttpStatusCode.OK && (await lan.Listing()).Ratings[item.Game.Id].Length==4,
                "Eigene Stimme zurücknehmen");
            var tile="art/"+item.Hash+"/tile";
            Check((await anonymous.GetAsync(tile)).StatusCode==HttpStatusCode.Unauthorized &&
                (await client.GetAsync(tile)).Content.Headers.ContentType?.MediaType=="image/jpeg",
                "Internetvorschau nur für angemeldete Clients");
            Check((await guest.PostAsJsonAsync(visibility,new {visible=false})).StatusCode==HttpStatusCode.Unauthorized &&
                (await client.PostAsJsonAsync(visibility,new {visible=false})).StatusCode==HttpStatusCode.NotFound,
                "Nur die Serververwaltung ändert die Sichtbarkeit");
            (await admin.PostAsJsonAsync(visibility,new {visible=false})).EnsureSuccessStatusCode();
            Check(await Vote(guest,2,'1')==HttpStatusCode.NotFound && !(await two.Listing()).Ratings.ContainsKey(item.Game.Id),
                "Versteckte Spiele verraten keine Bewertungen und akzeptieren keine Stimme");
            Check((await AdminVotes()).Length==4,"Server sieht aktualisierte Stimmen auch für ausgeblendete Spiele");
            Check((await client.GetAsync(tile)).StatusCode==HttpStatusCode.NotFound &&
                (await admin.GetAsync(tile)).StatusCode==HttpStatusCode.NotFound,
                "Ausgeblendete Vorschau bleibt auch nach Cache-Treffer gesperrt");
            Check((await one.Catalog()).Length==0 && (await lan.Catalog()).Length==0 &&
                (await client.GetAsync("packages/"+item.Hash)).StatusCode==HttpStatusCode.NotFound &&
                Package.Read<ServerOptions>(Path.Combine(root,ServerSettings.Name)).HiddenGames.SetEquals(["lancade","sample"]),
                "Auswahl gespeichert und im Internet sowie LAN wirksam");
            (await admin.PostAsJsonAsync(visibility,new {visible=true})).EnsureSuccessStatusCode();
            Check((await two.Catalog()).Single().Hash==item.Hash,"Wieder eingeblendet ohne erneuten Import");
            var seed=new Library(Path.Combine(root,"seed"));
            var target=new Library(Path.Combine(root,"target"));
            await seed.Install(item,one,false,_=>{},default,prepare:true);
            await using var a=new PeerSession(one,seed,new(),rtc:new InternetPeers(grid,Path.Combine(root,"web1")){LocalTest=true});
            await using var b=new PeerSession(two,target,new(),rtc:new InternetPeers(grid,Path.Combine(root,"web2")){LocalTest=true});
            async Task<ClientInfo[]> ConnectedPcs()
            {
                var response=await admin.GetFromJsonAsync<JsonElement>("status");
                return response.GetProperty("network").Deserialize<Snapshot>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!.Clients;
            }
            async Task<bool> WaitForPeers(Func<ClientInfo[],bool> test)
            {
                for(int i=0;i<60;i++)
                {
                    if(test(await ConnectedPcs())) return true;
                    await Task.Delay(400);
                }
                return false;
            }
            a.SetPlayer("Test1","Beispiel Spieler");
            await a.Start(catalog);
            Check((await ConnectedPcs()).Single(c=>c.Id==id).PeerStatus==PeerState.NoPeer,
                "Ohne zweiten WebRTC-Client ist keine Erreichbarkeit bestätigt");
            await b.Start(catalog);
            await a.Announce();
            await b.Announce();
            Check(a.PeerCount==1&&b.PeerCount==1,"Zwei externe WebRTC-Teilnehmer");
            var status=await admin.GetFromJsonAsync<JsonElement>("status");
            Check(status.GetProperty("network").GetProperty("clients").EnumerateArray().Any(c=>
                c.GetProperty("id").GetGuid()==id && c.GetProperty("external").GetBoolean() &&
                c.GetProperty("landashSignedIn").GetBoolean()), "Internetverbindung übernimmt bestätigten LANdash-Status");
            Check(status.GetProperty("profiles").EnumerateArray().Any(p=>p.GetProperty("id").GetGuid()==id &&
                p.GetProperty("realName").GetString()=="Beispiel Spieler") &&
                !status.GetProperty("network").GetRawText().Contains("Beispiel Spieler"),
                "Vollständiger Name externer Spieler nur in der lokalen Serveransicht");
            await using var local=new PeerSession(lan,seed,new());
            await using var disabled=new PeerSession(lan,seed,new Sharing(false));
            Check(await disabled.CheckLan()==LanPeerState.Disabled, "Deaktiviertes P2P ohne Verbindungsversuch erkannt");
            await disabled.Start(catalog,true);
            Check((await ConnectedPcs()).Any(c=>!c.External && c.PeerStatus==PeerState.Disabled),
                "Client meldet deaktiviertes P2P explizit an den LAN-Server");
            await local.Start(catalog,true);
            Check(local.PeerCount==0,"Getrennte Peer-Verzeichnisse");
            Check(await WaitForPeers(list=>list.Any(c=>!c.External && c.PeerStatus==PeerState.LocalOnly)),
                "Automatischer LAN-Rücktest meldet den lokalen Server als nur lokal geprüft");
            Check(await local.CheckLan()==LanPeerState.LocalOnly, "Erreichbarer lokaler P2P-Listener ist kein Nachweis aus dem LAN");
            Check(await a.CheckLan()==LanPeerState.InternetMode, "Internetverbindung öffnet keinen LAN-Prüfport");
            local.BackgroundAllowed=false;
            await local.Announce();
            Check((await ConnectedPcs()).Any(c=>!c.External && c.PeerStatus==PeerState.Paused),
                "Pausierter LAN-Client in der Serverübersicht");
            Check(await local.CheckLan()==LanPeerState.Paused, "Pausierte Freigabe im Systemcheck erkannt");
            local.BackgroundAllowed=true;
            Check((await guest.PostAsync("peer-check/"+Guid.NewGuid(),null)).StatusCode==HttpStatusCode.BadRequest,
                "Keine Rückverbindung für unbekannte Clients");
            Check(await WaitForPeers(list=>list.Count(c=>c.External && c.PeerStatus==PeerState.Reachable)==2)
                && a.FromPeers==0 && b.FromPeers==0 && b.FromServer==0,
                "Beide Clients bestätigen WebRTC vor dem ersten Download, ohne Paketdaten zu übertragen");
            await target.Install(item,two,false,_=>{},default,b,true);
            Console.WriteLine($"WebRTC {b.FromPeers} / Server {b.FromServer}");
            Check(b.FromPeers==item.Bytes&&b.FromServer==0,"Paket vollständig über WebRTC geladen und verifiziert");
            Check((await ConnectedPcs()).Single(c=>c.Id==secondId).Sources is { ServerBytes:0, Peers:[var source] } &&
                source.Id==id && source.Bytes==item.Bytes && !source.Active,
                "WebRTC-Download meldet tatsächliche Quell-ID und Bytezahl für den Empfänger");
            (await admin.PostAsJsonAsync("internet/decision",new {id,approve=false})).EnsureSuccessStatusCode();
            Check((await client.GetAsync("games")).StatusCode==HttpStatusCode.Unauthorized,"Individueller Entzug");
            Check((await old.GetAsync("access")).IsSuccessStatusCode,"Anderer PC desselben Kontos bleibt angemeldet");
            await b.Announce();
            Check(b.PeerCount==0,"Gesperrter Peer entfernt");
            Check((await ConnectedPcs()).Single(c=>c.Id==secondId).PeerStatus==PeerState.NoPeer,
                "Nach Abmeldung des Gegenübers erlischt die WebRTC-Bestätigung");
            File.Delete(target.Archive(item));
            await target.Install(item,two,false,_=>{},default,b,true);
            Check(b.FromServer==item.Bytes,"Server-Fallback");
            Check((await ConnectedPcs()).Single(c=>c.Id==secondId).Sources is { Peers:[], ServerBytes:var direct } &&
                direct==item.Bytes, "Neuer Download setzt frühere WebRTC-Beiträge zurück");
            (await admin.PostAsJsonAsync("policy",new Policy(false))).EnsureSuccessStatusCode();
            Check((await ConnectedPcs()).All(c=>c.PeerStatus==PeerState.ServerDisabled),
                "Serverweit deaktiviertes P2P überschreibt frühere Prüfergebnisse");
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
