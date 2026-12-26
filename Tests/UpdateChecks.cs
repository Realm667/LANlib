using LANlib;
using System.Net;
using System.Diagnostics;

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

    public static async Task Run(string root, string release, bool online)
    {
        Directory.CreateDirectory(root);
        var client = Path.GetFullPath(Path.Combine(release, "Client", Updates.Client));
        var server = Path.GetFullPath(Path.Combine(release, "Server", Updates.Server));
        var previous = new Version(0, 2, 0);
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
            Check(await new Updates(Updates.Client, root, new(99, 0, 0), Offline, () => connection.Open()).Resolve() == null,
                "Keine Rückstufung");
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
