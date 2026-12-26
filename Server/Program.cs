using LANlib;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Net.Http.Headers;
using System.IO;

if (StartupUpdate.IsHelper(args, Updates.Server)) return 0;
if (args.Contains("--service") && Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService())
{
    UpdateService.RunHost(args[0]);
    return 0;
}
if (args.Length == 0)
{
    var window = new Thread(() =>
    {
        var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
        if (!StartupUpdate.Allow(Updates.Server, args)) return;
        app.ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose;
        app.MainWindow = new ServerWindow();
        app.Run(app.MainWindow);
    });
    window.SetApartmentState(ApartmentState.STA);
    window.Start();
    window.Join();
    return 0;
}
if (args is not ["metadata", _] and not ["pack", _, _] and not [_, "--local", _] && !args.Contains("--service-child"))
{
    bool run = false;
    var check = new Thread(() => run = StartupUpdate.Allow(Updates.Server, args));
    check.SetApartmentState(ApartmentState.STA);
    check.Start();
    check.Join();
    if (!run) return 0;
}
return await Hosting.Run(args, null, default);

static class Hosting
{
    public static async Task<int> Run(string[] args, Action<Catalog, NetworkHub, string>? ready, CancellationToken token, Func<HttpMessageHandler>? dashboard = null)
    {
        if (args is ["metadata", var archive])
        {
            using var stream = File.OpenRead(archive);
            Sidecar.Read(archive, Package.Inspect(stream));
            return 0;
        }
        if (args is ["pack", var source, var output])
        {
            try { Package.Pack(source, output); }
            catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
            return 0;
        }

        bool service = args.Contains("--service");
        var folder = args.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder) && !service)
        {
            Console.Error.WriteLine("Bitte einen vorhandenen Paketordner angeben.");
            return 1;
        }
        var root = Path.GetFullPath(folder);
        bool testRun = args is [_, "--local", _];
        var data = testRun ? Path.GetFullPath(args[2]) :
            Path.Combine(Environment.GetFolderPath(service ? Environment.SpecialFolder.CommonApplicationData :
            Environment.SpecialFolder.LocalApplicationData), "LANlib", "Server");
        Directory.CreateDirectory(data);
        using var certificate = Identity.Load(data);
        var pin = certificate.GetCertHashString(HashAlgorithmName.SHA256);
        File.WriteAllText(Path.Combine(data, "Fingerprint.txt"), pin);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = [], ContentRootPath = AppContext.BaseDirectory
        });
        builder.Services.AddWindowsService(options => options.ServiceName = "LANlib");
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.ConfigureKestrel(options =>
            options.Listen(args.Contains("--local") ? IPAddress.Loopback : IPAddress.Any, testRun ? 0 : 8743,
                endpoint => endpoint.UseHttps(certificate)));
        var catalog = new Catalog(root, data, TimeSpan.FromSeconds(testRun ? 1 : 15));
        var hub = new NetworkHub(data, catalog);
        builder.Services.AddHostedService(_ => catalog);
        WebAdmin.Configure(builder.Services);
        await using var app = builder.Build();
        ClientDistribution.Map(app);
        if (args.Contains("--service-child"))
            _ = Task.Run(async () => { await Console.In.ReadLineAsync(); app.Lifetime.StopApplication(); });
        var admin = new WebAdmin(dashboard).Map(app);
        var page = typeof(Catalog).Assembly.GetManifestResourceStream("LANlib.Server.Status.html")!;
        using var reader = new StreamReader(page);
        string status = reader.ReadToEnd();
        admin.MapGet("/", () => Results.Content(status, "text/html; charset=utf-8"));
        admin.MapGet("/status", () => Results.Json(new
        {
            host = Environment.MachineName, catalog.Message, catalog.Errors,
            network = hub.Status(),
            releases = catalog.Current().Select(item => new { item.Hash, item.Label, item.Bytes,
                status = item.Status.ToString(), color = item.Status.ColorHex() })
        }));
        app.MapPost("/presence", (Presence presence, HttpContext ctx) => hub.Register(presence, ctx.Connection.RemoteIpAddress));
        admin.MapPost("/round", IResult (RoundCommand request) => hub.Round(request) ? Results.Ok() : Results.BadRequest());
        admin.MapPost("/policy", IResult (Policy policy) => hub.Change(policy) ? Results.Ok() : Results.BadRequest());
        admin.MapPost("/prepare", IResult (Assignment request) => hub.Prepare(request) ? Results.Ok() : Results.BadRequest());
        app.MapGet("/art/{hash}/{asset}", IResult (string hash, string asset) =>
        {
            if (!catalog.Files.TryGetValue(hash, out var item) || item.Info.Details is not {} details)
                return Results.NotFound();
            var name = asset switch
            {
                "0" => details.TitleArt,
                "logo" => details.Logo,
                _ when int.TryParse(asset, out var index) && index > 0 && index <= details.Screenshots.Length
                    => details.Screenshots[index - 1],
                _ => null
            };
            if (string.IsNullOrEmpty(name)) return Results.NotFound();
            try
            {
                return Results.File(Sidecar.Asset(item.Path, name),
                    name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg");
            }
            catch (InvalidDataException) { return Results.NotFound(); }
        });
        app.MapGet("/games", () =>
        {
            if (!catalog.Ready) return Results.StatusCode(503);
            return Results.Json(catalog.Current(), Package.Json);
        });
        app.MapGet("/packages/{hash}", IResult (string hash) =>
        {
            if (!catalog.Ready) return Results.StatusCode(503);
            if (!catalog.Files.TryGetValue(hash, out var item) || !File.Exists(item.Path)) return Results.NotFound();
            var stream = new LimitedArchive(item.Path, hub.Rate);
            if (stream.Length != item.Info.Bytes || File.GetLastWriteTimeUtc(item.Path) != item.Modified)
            {
                stream.Dispose();
                return Results.StatusCode(409);
            }
            return Results.Stream(stream, "application/zip", entityTag: new EntityTagHeaderValue("\"" + hash + "\""),
                enableRangeProcessing: true);
        });
        if (testRun)
        {
            app.Lifetime.ApplicationStarted.Register(() =>
                Package.Write(Path.Combine(data, "endpoint.json"), app.Urls.Single()));
        }
        else Console.WriteLine($"LANlib  https://{Environment.MachineName}:8743\n{root}\nSHA-256  {pin}");
        app.Lifetime.ApplicationStarted.Register(() => ready?.Invoke(catalog, hub, pin));
        await app.RunAsync(token);
        return 0;
    }
}

record Entry(string Path, DateTime Modified, Release Info);

partial class Catalog(string root, string data, TimeSpan interval) : BackgroundService
{
    public volatile Dictionary<string, Entry> Files = [];
    public volatile bool Ready;
    public volatile string Message = "Katalog wird geladen …";
    public volatile string[] Errors = [];
    readonly string index = Path.Combine(data, "catalog.json");
    readonly string history = Path.Combine(data, "versions.json");
    readonly SemaphoreSlim refresh = new(0, 1);
    public void RefreshMetadata()
    {
        if (refresh.CurrentCount == 0) refresh.Release();
    }
    Dictionary<string, string> versions = [];

    public IEnumerable<Release> Current() => Files.Values.Select(item => item.Info)
        .GroupBy(info => info.Game.Id).Select(group => group.MaxBy(info => Version.Parse(info.Game.Version))!);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (File.Exists(index))
        {
            try
            {
                Files = Package.Read<Dictionary<string, Entry>>(index)
                    .Where(pair => string.Equals(Path.GetDirectoryName(pair.Value.Path),
                        Path.TrimEndingDirectorySeparator(root), StringComparison.OrdinalIgnoreCase))
                    .ToDictionary();
            }
            catch (Exception e) { Console.Error.WriteLine(e.Message); }
        }
        if (File.Exists(history)) versions = Package.Read<Dictionary<string, string>>(history);
        while (!stoppingToken.IsCancellationRequested)
        {
            try { lock (catalogLock) Scan(); }
            catch (Exception e)
            {
                Console.Error.WriteLine(e.Message);
                Ready = false;
                Message = "Paketordner nicht erreichbar. Nächster Versuch in 15 Sekunden.";
            }
            await refresh.WaitAsync(interval, stoppingToken);
        }
    }

    void Scan()
    {
        var next = new Dictionary<string, Entry>();
        var errors = new List<string>();
        var previous = Files.Values.ToDictionary(x => x.Path, StringComparer.OrdinalIgnoreCase);
        var knownVersions = new Dictionary<string, string>(versions);
        foreach (var file in new DirectoryInfo(root).GetFiles("*.lanlib.zip").OrderBy(f => f.Name))
        {
            try
            {
                if (file.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                if (!previous.TryGetValue(file.FullName, out var entry) ||
                    entry.Info.Blocks == null || entry.Modified != file.LastWriteTimeUtc || file.Length != entry.Info.Bytes)
                {
                    using var stream = file.OpenRead();
                    var info = Package.Inspect(stream);
                    entry = new(file.FullName, file.LastWriteTimeUtc, info);
                }
                var key = entry.Info.Game.Id + "/" + entry.Info.Game.Version;
                if (knownVersions.TryGetValue(key, out string? known) && known != entry.Info.Hash)
                    throw new InvalidDataException("Versionskonflikt. Neue Versionsnummer vergeben.");
                knownVersions[key] = entry.Info.Hash;
                try
                {
                    var details = Sidecar.Read(file.FullName, entry.Info);
                    if (entry.Info.Details?.Revision != details.Revision)
                    {
                        var game = entry.Info.Game;
                        if (!string.IsNullOrWhiteSpace(details.Title)) game = game with { Title = details.Title };
                        entry = entry with { Info = entry.Info with { Game = game, Details = details } };
                    }
                }
                catch (Exception ex)
                {
                    errors.Add(file.Name + " · Metadaten prüfen");
                    Console.Error.WriteLine(ex.Message);
                }
                next[entry.Info.Hash] = entry;
            }
            catch (Exception e)
            {
                errors.Add(file.Name + " · " + (e is InvalidDataException ? e.Message : "Paket prüfen"));
                Console.Error.WriteLine(file.Name + " " + e.Message);
            }
        }
        if (knownVersions.Count != versions.Count)
        {
            Package.Write(history, knownVersions);
            versions = knownVersions;
        }
        if (!next.SequenceEqual(Files)) Package.Write(index, next);
        Files = next;
        Errors = errors.ToArray();
        Message = $"Letzte Prüfung um {DateTime.Now:HH:mm:ss}";
        Ready = true;
    }
}

static class Identity
{
    public static X509Certificate2 Load(string data)
    {
        var path = Path.Combine(data, "server.pfx");
        if (!File.Exists(path))
        {
            using var rsa = RSA.Create(3072);
            var request = new CertificateRequest("CN=" + Environment.MachineName, rsa,
                HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var names = new SubjectAlternativeNameBuilder();
            names.AddDnsName(Environment.MachineName);
            names.AddDnsName("localhost");
            names.AddIpAddress(IPAddress.Loopback);
            request.CertificateExtensions.Add(names.Build());
            using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));
            File.WriteAllBytes(path + ".tmp", cert.Export(X509ContentType.Pfx));
            File.Move(path + ".tmp", path);
        }
        return X509CertificateLoader.LoadPkcs12FromFile(path, null);
    }
}
