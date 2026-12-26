using LANlib;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;

internal static class LancadeChecks
{
    static void Check(bool success, string label)
    {
        if (!success) throw new Exception(label);
        Console.WriteLine("OK  " + label);
    }

    sealed class Source(string archive, string version, string digest) : HttpMessageHandler
    {
        internal int Downloads;
        internal bool Preview;
        internal string Digest = digest;
        internal string Version = version;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            HttpContent content;
            if (request.RequestUri!.AbsoluteUri == LancadeRelease.Latest)
                content = JsonContent.Create(new
                {
                    tag_name = "desktop-" + Version, draft = false, prerelease = Preview,
                    published_at = DateTimeOffset.UtcNow,
                    assets = new[] { new { name = $"LANcade-{Version}-Desktop.zip", state = "uploaded",
                        size = new FileInfo(archive).Length, digest = "sha256:" + Digest } }
                });
            else
            {
                if (request.RequestUri.AbsoluteUri != $"{LancadeRelease.Website}/releases/download/desktop-{Version}/LANcade-{Version}-Desktop.zip")
                    throw new Exception("Falsche Downloadquelle");
                Downloads++;
                content = new StreamContent(File.OpenRead(archive));
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content, RequestMessage = request });
        }
    }

    public static async Task Run(string root, string archive, string version)
    {
        string digest;
        using (var file = File.OpenRead(archive)) digest = Convert.ToHexString(SHA256.HashData(file));
        var github = new Source(archive, version, digest);
        using var http = new HttpClient(github);
        var packages = Directory.CreateDirectory(Path.Combine(root, "games")).FullName;
        var data = Path.Combine(root, "server");
        using var stop = new CancellationTokenSource();
        var started = new TaskCompletionSource<Catalog>(TaskCreationOptions.RunContinuationsAsynchronously);
        var host = Hosting.Run([packages, "--local", data], (catalog, _, _) => started.SetResult(catalog), stop.Token);
        try
        {
            var catalog = await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
            var server = await Connection.Discover(Package.Read<string>(Path.Combine(data, "endpoint.json")));
            Check(!catalog.LancadeEnabled, "Kein ungefragter Import in neue Paketordner");
            catalog.EnableLancade(true);
            async Task Reject()
            {
                try { await catalog.ImportLancade(http, default); throw new Exception("Fehlerhaftes Release angenommen"); }
                catch (InvalidDataException) { }
            }
            github.Preview = true;
            await Reject();
            github.Preview = false;
            Check(github.Downloads == 0, "Kein Download von Vorabversionen");
            await catalog.ImportLancade(http, default);
            for (int i = 0; i < 100 && !catalog.Current().Any(); i++) await Task.Delay(100);
            var item = (await server.Catalog()).Single();
            Check(item.Game.Id == "lancade" && item.Game.Version == version && item.Details?.Logo == "logo.png" &&
                item.Details.PlayersMax == 12 && item.Status == GameStatus.Offen, "LANcade mit Logo und Metadaten im Katalog");
            var lib = new Library(Path.Combine(root, "client"));
            Check(lib.List().Count == 0, "Katalogänderung installiert kein Spiel");
            await lib.Install(item, server, false, _ => { }, default);
            var installed = lib.List()["lancade"];
            var exe = lib.LaunchInfo(installed).FileName;
            Check(File.Exists(exe) && Path.GetFileName(exe) == "LANcade.exe" &&
                File.Exists(lib.Archive(item)), "Manuelle LAN-Installation mit Startdatei und lokalem Archiv");
            var xml = Sidecar.Load(catalog.LancadePath);
            xml.SetElementValue("Title", "LANcade Test");
            Sidecar.Save(catalog.LancadePath, xml);
            await catalog.ImportLancade(http, default);
            github.Version = "0.1.0";
            await catalog.ImportLancade(http, default);
            Check(github.Downloads == 1, "Kein erneuter Download oder Downgrade");
            github.Version = "999.1.0";
            github.Digest = new string('0', 64);
            await Reject();
            github.Digest = digest;
            await Reject();
            using (var file = File.OpenRead(catalog.LancadePath))
                Check(Convert.ToHexString(SHA256.HashData(file)) == item.Hash &&
                    Sidecar.Load(catalog.LancadePath).Element("Title")!.Value == "LANcade Test" &&
                    !Directory.EnumerateFiles(catalog.LancadeFolder, "*.part*").Any(),
                    "Falsche Prüfsumme und EXE-Version lassen Paket und Metadaten unverändert");
            catalog.EnableLancade(false);
            await catalog.ImportLancade(http, default);
            Check(github.Downloads == 3 && !catalog.LancadeEnabled && File.Exists(catalog.LancadePath),
                "Import stoppen behält das Paket");
        }
        finally { stop.Cancel(); await host; }
    }
}
