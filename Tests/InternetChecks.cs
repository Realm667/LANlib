using LANlib;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

static class InternetChecks
{
    sealed class Dashboard : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken token)
        {
            if (req.RequestUri!.AbsoluteUri != "https://landash.dg-media.com/?api&lanlib=1") throw new Exception();
            var code = (await req.Content!.ReadFromJsonAsync<JsonElement>(token)).GetProperty("code").GetString()!;
            if (code == "000000") return new(HttpStatusCode.Unauthorized);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new {
                profile = new { nickname = "Test" + code, profileId = new string(code[0],32) },
                profileToken = new string('b',64) }) };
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
        var sample = Directory.CreateDirectory(Path.Combine(root,"fixture")).FullName;
        Package.Write(Path.Combine(sample,Package.Manifest),new Game("sample","Test","1.0.0","demo.exe"));
        File.WriteAllBytes(Path.Combine(sample,"demo.exe"),RandomNumberGenerator.GetBytes(9000000));
        Package.Pack(sample,games);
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
            Check((await guest.PostAsJsonAsync("internet",new {enabled=true})).StatusCode==HttpStatusCode.Unauthorized,
                "Gast darf Internetzugriff nicht einschalten");
            async Task Enable(bool enabled) => (await admin.PostAsJsonAsync("internet",new {enabled})).EnsureSuccessStatusCode();
            await Enable(true);
            var port=(await Status()).GetProperty("port").GetInt32();
            var remote=lan with {Address=$"https://127.0.0.1:{port}/"};
            using var anonymous=remote.Open();
            Check((await anonymous.GetAsync("games")).StatusCode==HttpStatusCode.Unauthorized,"Anonymer Katalogzugriff gesperrt");
            Check((await anonymous.PostAsJsonAsync("pair",new {code="000000"})).StatusCode==HttpStatusCode.Unauthorized,"Falscher Code abgewiesen");
            async Task<(Connection,Guid)> Pair(string code)
            {
                using var pair=await anonymous.PostAsJsonAsync("pair",new {code});
                pair.EnsureSuccessStatusCode();
                var result=await pair.Content.ReadFromJsonAsync<JsonElement>();
                var account=remote with {InternetToken=result.GetProperty("token").GetString()};
                var id=result.GetProperty("id").GetGuid();
                using var check=account.Open();
                Check((await check.GetAsync("games")).StatusCode==HttpStatusCode.Forbidden,"Ohne Freigabe kein Zugriff");
                (await admin.PostAsJsonAsync("internet/decision",new {id,approve=true})).EnsureSuccessStatusCode();
                return (account,id);
            }
            var (one,id)=await Pair("111111");
            var (two,secondId)=await Pair("222222");
            var saved=File.ReadAllText(Path.Combine(root,"internet-access.json"));
            Check(!saved.Contains(one.InternetToken!)&&!saved.Contains(new string('b',64)),"Keine Zugangsdaten im Klartext");
            using var client=one.Open();
            foreach(var path in new[]{"","status","login","internet","backups","events"})
                Check((await client.GetAsync(path)).StatusCode==HttpStatusCode.NotFound,"Keine Verwaltung extern · /"+path);
            var catalog=await one.Catalog();
            var item=catalog.Single();
            var seed=new Library(Path.Combine(root,"seed"));
            var target=new Library(Path.Combine(root,"target"));
            await seed.Install(item,one,false,_=>{},default,prepare:true);
            await using var a=new PeerSession(one,seed,new(),rtc:new InternetPeers(grid,Path.Combine(root,"web1")){LocalTest=true});
            await using var b=new PeerSession(two,target,new(),rtc:new InternetPeers(grid,Path.Combine(root,"web2")){LocalTest=true});
            await a.Start(catalog);
            await b.Start(catalog);
            await a.Announce();
            await b.Announce();
            Check(a.PeerCount==1&&b.PeerCount==1,"Zwei externe WebRTC-Teilnehmer");
            await using var local=new PeerSession(lan,seed,new());
            await local.Start(catalog,true);
            Check(local.PeerCount==0,"Getrennte Peer-Verzeichnisse");
            await target.Install(item,two,false,_=>{},default,b,true);
            Console.WriteLine($"WebRTC {b.FromPeers} / Server {b.FromServer}");
            Check(b.FromPeers==item.Bytes&&b.FromServer==0,"Paket vollständig über WebRTC geladen und verifiziert");
            (await admin.PostAsJsonAsync("internet/decision",new {id,approve=false})).EnsureSuccessStatusCode();
            Check((await client.GetAsync("games")).StatusCode==HttpStatusCode.Unauthorized,"Individueller Entzug");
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
