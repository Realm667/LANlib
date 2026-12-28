using LANlib;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Net.Http.Headers;
using System.IO;

if (StartupUpdate.IsHelper(args, Updates.Server)) return 0;
if (args is [ServiceMaintenance.Command]) return await ServiceMaintenance.Run();
if (args is [InternetFirewall.Command]) return await InternetFirewall.Run();
if (args is [LancadeAccess.Command]) return LancadeAccess.Run();
if (args.Contains("--service") && Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService())
{
    UpdateService.RunHost(args[0]);
    return 0;
}
if (args.Length == 0 || args is ["--resume"])
{
    var window = new Thread(() =>
    {
        ServerTaskbar.Initialize();
        var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
        if (!StartupUpdate.Allow(Updates.Server, args)) return;
        app.ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose;
        app.MainWindow = new ServerWindow(args.Length != 0);
        app.Run(app.MainWindow);
    });
    window.SetApartmentState(ApartmentState.STA);
    window.Start();
    window.Join();
    return 0;
}
if (args is ["lancade", var packageFolder])
{
    try
    {
        using var import = new Catalog(Path.GetFullPath(packageFolder), "", TimeSpan.FromSeconds(15));
        using var client = LancadeFeed.Client();
        await import.ImportLancade(client, default);
        Console.WriteLine(import.LancadeMessage);
        return 0;
    }
    catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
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
    internal static void MapLibrary(WebApplication app, Catalog catalog, NetworkHub hub, RouteGroupBuilder? admin = null)
    {
        IResult Artwork(string hash, string asset, bool preview)
        {
            if (!catalog.Files.TryGetValue(hash, out var item) || (!preview && !catalog.Visible(item.Info.Game.Id)) ||
                item.Info.Details is not {} details)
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
        }
        var previews = new TilePreviews();
        app.Lifetime.ApplicationStopped.Register(previews.Dispose);
        app.MapGet("/art/{hash}/tile", async Task<IResult> (string hash, CancellationToken cancel) =>
        {
            if (!catalog.Files.TryGetValue(hash, out var item) || !catalog.Visible(item.Info.Game.Id) ||
                item.Info.Details is not { } details) return Results.NotFound();
            var jpeg = await previews.Get(item.Path, hash, details, cancel);
            return jpeg == null || !catalog.Visible(item.Info.Game.Id) ? Results.NotFound() :
                Results.File(jpeg, "image/jpeg");
        });
        app.MapGet("/art/{hash}/{asset}", (string hash, string asset) => Artwork(hash, asset, false));
        admin?.MapGet("/manage/{hash}/art/{asset}", (string hash, string asset) => Artwork(hash, asset, true));
        app.MapGet("/games", (HttpContext context) =>
        {
            if (!catalog.Ready) return Results.StatusCode(503);
            context.Response.Headers["X-LANlib-Catalog"] = catalog.Revision;
            context.Response.Headers.CacheControl = "no-store";
            var listing = catalog.Listing();
            if (context.Request.Headers["X-LANlib-Visibility"] != "1") return Results.Json(listing.Games, Package.Json);
            context.Response.Headers["X-LANlib-Visibility"] = "1";
            return Results.Json(listing, Package.Json);
        });
        app.MapGet("/packages/{hash}", IResult (string hash) =>
        {
            if (!catalog.Ready) return Results.StatusCode(503);
            if (!catalog.Files.TryGetValue(hash, out var item) || !catalog.Visible(item.Info.Game.Id) ||
                !File.Exists(item.Path)) return Results.NotFound();
            if (catalog.IsPending(item.Path)) return Results.StatusCode(409);
            LimitedArchive stream;
            try { stream = new LimitedArchive(item.Path, hub.Rate); }
            catch (IOException) { return Results.StatusCode(409); }
            if (stream.Length != item.Info.Bytes || File.GetLastWriteTimeUtc(item.Path) != item.Modified ||
                catalog.IsPending(item.Path) || !catalog.Files.ContainsKey(hash))
            {
                stream.Dispose();
                return Results.StatusCode(409);
            }
            return Results.Stream(stream, "application/zip", entityTag: new EntityTagHeaderValue("\"" + hash + "\""),
                enableRangeProcessing: true);
        });
    }

    public static async Task<int> Run(string[] args, Action<Catalog, NetworkHub, string>? ready, CancellationToken token,
        Func<HttpMessageHandler>? dashboard = null, string? windowKey = null, UpdateCheck? updateCheck = null,
        Func<HttpMessageHandler>? ipLookup = null)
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
            service ? ServiceStatus.Data : Identity.InitializeDesktop();
        Directory.CreateDirectory(data);
        using var certificate = service ? Identity.ServiceCertificate(data) : Identity.Load(data, forHosting: true);
        var pin = certificate.GetCertHashString(HashAlgorithmName.SHA256);
        if (service) ServiceStatus.PublishFingerprint(data, pin);
        else File.WriteAllText(Path.Combine(data, "Fingerprint.txt"), pin);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = [], ContentRootPath = AppContext.BaseDirectory
        });
        builder.Services.AddWindowsService(options => options.ServiceName = "LANlib");
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.ConfigureKestrel(options =>
            options.Listen(args.Contains("--local") ? IPAddress.Loopback : IPAddress.Any, testRun ? 0 : 8743,
                endpoint => endpoint.UseHttps(certificate)));
        var applicationFolder = testRun ? data : AppContext.BaseDirectory;
        var sessions = SessionFolder.For(applicationFolder);
        var settings = ServerSettings.Open(applicationFolder, data, root);
        var catalog = new Catalog(root, data, TimeSpan.FromSeconds(15), settings);
        var hub = new NetworkHub(catalog);
        var external = new ExternalGateway(sessions, catalog, hub, certificate, args.Contains("--local"), dashboard, ipLookup);
        builder.Services.AddHostedService(_ => external);
        builder.Services.AddHostedService(_ => catalog);
        builder.Services.AddHostedService(_ => new Maintenance(catalog, hub));
        if (!testRun) builder.Services.AddHostedService(_ => new LancadeFeed(catalog));
        WebAdmin.Configure(builder.Services);
        await using var app = builder.Build();
        app.Use(async (context, next) =>
        {
            // The management and LAN listener must never serve public addresses.
            if (!Lan.Private(context.Connection.RemoteIpAddress))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            var path = context.Request.Path;
            if (service && path == "/login" && context.Connection.RemoteIpAddress is { } ip && IPAddress.IsLoopback(ip))
                context.Response.Headers[ServiceStatus.VersionHeader] = Updates.Current.ToString();
            if (!path.StartsWithSegments("/packages") && path != "/updates/LANlib.exe")
            {
                await next(context);
                return;
            }
            Interlocked.Increment(ref hub.Transfers);
            try { await next(context); }
            finally { Interlocked.Decrement(ref hub.Transfers); }
        });
        ClientDistribution.Map(app);
        app.MapGet("/favicon.ico", () => Results.Stream(
            typeof(Catalog).Assembly.GetManifestResourceStream("LANlib.Server.Favicon.ico")!, "image/x-icon"));
        app.MapGet("/fonts/{name}", IResult (string name) =>
        {
            var file = name switch
            {
                "body" => "ChakraPetch-Medium", "bold" => "ChakraPetch-Bold",
                "display" => "BarlowCondensed-ExtraBold", _ => null
            };
            if (file == null) return Results.NotFound();
            return Results.Stream(typeof(Catalog).Assembly.GetManifestResourceStream("Fonts." + file + ".ttf")!, "font/ttf");
        });
        if (args.Contains("--service-child"))
            _ = Task.Run(async () => { await Console.In.ReadLineAsync(); app.Lifetime.StopApplication(); });
        var access = new WebAdmin(new AdminSessions(sessions, pin), dashboard, service ? null : windowKey);
        var admin = access.Map(app);
        bool watchUpdates = ready == null && !testRun && (!service || args.Contains("--restartable"));
        if (watchUpdates) updateCheck = new UpdateCheck();
        admin.MapPost("/server-update", IResult () =>
        {
            if (updateCheck == null) return Results.StatusCode(503);
            updateCheck.Request();
            return Results.Json(updateCheck.Status);
        });
        catalog.MapManagement(admin);
        catalog.MapTools(admin);
        external.MapAdmin(admin);
        var page = typeof(Catalog).Assembly.GetManifestResourceStream("LANlib.Server.Status.html")!;
        using var reader = new StreamReader(page);
        string status = reader.ReadToEnd().Replace("__LANLIB_VERSION__", Updates.Current.ToString());
        admin.MapGet("/", () => Results.Content(status, "text/html; charset=utf-8"));
        admin.MapGet("/imports", () => Results.Json(catalog.Imports()));
        admin.MapGet("/status", (HttpContext ctx) =>
        {
            var network = hub.Status();
            var desktop = access.IsWindow(ctx);
            return Results.Json(new
            {
                host = Environment.MachineName, catalog.Message, catalog.Errors, catalog.Ready,
                network, external = external.Enabled, externalLink = external.PublicLink, automaticPort = external.AutomaticPort, backup = catalog.BackupStatus, desktop, service, fingerprint = desktop ? pin : null, version = Updates.Current.ToString(), client = ClientDistribution.Available,
                update = updateCheck?.Status,
                profiles = desktop ? network.Clients.Select(c => new { c.Id, c.RealName, c.Computer, c.PlayerColor, c.Avatar }) : null,
                lancade = new { message = catalog.LancadeMessage,
                    accessDenied = catalog.LancadeAccessDenied },
                releases = catalog.Current().OrderBy(item => item.Game.Title).Select(item => new
                {
                    item.Hash, item.Label, item.Bytes, item.Game.Title, item.Game.Version, genre = item.Details?.Genre,
                    component = item.Game.Id.StartsWith("runtime-", StringComparison.Ordinal),
                    visible = catalog.Visible(item.Game.Id),
                    ratings = catalog.AdminRatings(item.Game.Id),
                    status = item.Status.ToString(), color = item.Status.ColorHex()
                })
            });
        });
        app.MapPost("/presence", (Presence presence, HttpContext ctx) => hub.Register(presence, ctx.Connection.RemoteIpAddress));
        app.MapPost("/peer-check/{id:guid}", (Guid id, HttpContext ctx) => hub.CheckPeer(id, ctx.Connection, ctx.RequestAborted));
        admin.MapPost("/policy", IResult (Policy policy) => hub.Change(policy) ? Results.Ok() : Results.BadRequest());
        admin.MapPost("/lancade/retry", IResult () =>
            catalog.RetryLancade() ? Results.Ok() : Results.Conflict());
        MapLibrary(app, catalog, hub, admin);
        external.MapRatings(app, false);
        if (testRun)
        {
            app.Lifetime.ApplicationStarted.Register(() =>
                Package.Write(Path.Combine(data, "endpoint.json"), app.Urls.Single()));
        }
        else Console.WriteLine($"LANlib  https://{Environment.MachineName}:8743\n{root}\nSHA-256  {pin}");
        app.Lifetime.ApplicationStarted.Register(() => ready?.Invoke(catalog, hub, pin));
        int result = 0;
        var lifetime = app.Lifetime;
        if (service)
            lifetime.ApplicationStarted.Register(() => _ = ServiceFingerprint.Local.Serve(pin, lifetime.ApplicationStopping));
        if (!testRun && !args.Contains("--local"))
            lifetime.ApplicationStarted.Register(() => _ = LanDiscovery.Advertise(pin, lifetime.ApplicationStopping));
        if (watchUpdates)
        {
            _ = Updates.Watch(() => new Updates(Updates.Server, service: service), () => hub.Busy,
                (updates, info) =>
                {
                    if (service) result = UpdateService.Restart;
                    else StartupUpdate.Stage(updates, info, args);
                    lifetime.StopApplication();
                    return Task.CompletedTask;
                }, (message, _) => Console.WriteLine(message), lifetime.ApplicationStopping, check: updateCheck);
        }
        await app.RunAsync(token);
        return result;
    }
}

record Entry(string Path, DateTime Modified, Release Info);

partial class Catalog(string root, string data, TimeSpan interval, ServerSettings? settings = null) : BackgroundService
{
    internal ServerSettings Settings => settings ??= ServerSettings.Open(data, data, root);
    public volatile Dictionary<string, Entry> Files = [];
    public volatile string Revision = Guid.NewGuid().ToString("N");
    public volatile bool Ready;
    public volatile string Message = "Katalog wird geladen …";
    public volatile string[] Errors = [];
    readonly string index = Path.Combine(data, "catalog.json");
    readonly string history = Path.Combine(data, "versions.json");
    readonly SemaphoreSlim refresh = new(0, 1);
    public void RefreshMetadata()
    {
        try { refresh.Release(); }
        catch (SemaphoreFullException) { } // A rescan is already queued.
    }
    Dictionary<string, string> versions = [];

    public IEnumerable<Release> Current() => Files.Values.Select(item => item.Info)
        .GroupBy(info => info.Game.Id).Select(group => group.MaxBy(info => Version.Parse(info.Game.Version))!);

    readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> dirty = new(StringComparer.OrdinalIgnoreCase);

    // Continue serving existing archives from earlier LANlib installations.
    string ImportsFolder => Path.Combine(root, "imports");
    string ComponentsFolder => Path.Combine(root, "components");
    bool InComponents(string path) =>
        string.Equals(Path.GetDirectoryName(path), ComponentsFolder, StringComparison.OrdinalIgnoreCase);
    bool AllowedPackage(string path) =>
        string.Equals(Path.GetDirectoryName(path), Path.TrimEndingDirectorySeparator(root), StringComparison.OrdinalIgnoreCase)
        || string.Equals(Path.GetDirectoryName(path), ImportsFolder, StringComparison.OrdinalIgnoreCase) && !Linked(ImportsFolder)
        || ManagedPath(path) || InComponents(path) && !Linked(ComponentsFolder);

    void PackageChanged(object sender, FileSystemEventArgs change)
    {
        if (!AllowedPackage(change.FullPath)) return;
        if (!change.FullPath.EndsWith(".lanlib.zip", StringComparison.OrdinalIgnoreCase))
        {
            RefreshMetadata();
            return;
        }
        dirty[change.FullPath] = -1;
        try { dirty.TryUpdate(change.FullPath, new FileInfo(change.FullPath).Length, -1); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        RefreshMetadata();
    }

    FileSystemWatcher? WatchFolder()
    {
        try
        {
            var watcher = new FileSystemWatcher(root, "*.lanlib.zip") { IncludeSubdirectories = true };
            watcher.Created += PackageChanged;
            watcher.Changed += PackageChanged;
            watcher.Deleted += (_, _) => RefreshMetadata();
            watcher.Renamed += PackageChanged;
            watcher.Error += (_, _) => RefreshMetadata();
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return null; // The periodic scan also covers missing folders and lost events.
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (File.Exists(index))
        {
            try
            {
                Files = Package.Read<Dictionary<string, Entry>>(index)
                    .Where(pair => AllowedPackage(pair.Value.Path))
                    .ToDictionary();
            }
            catch (Exception e) { Console.Error.WriteLine(e.Message); }
        }
        if (File.Exists(history)) versions = Package.Read<Dictionary<string, string>>(history);
        hiddenGames = Settings.Current.HiddenGames;
        LoadRatings();
        using var watcher = WatchFolder();
        long nextMetadata = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var rescan = Environment.TickCount64 >= nextMetadata;
                lock (catalogLock) Scan(stoppingToken, rescan);
                if (rescan) nextMetadata = Environment.TickCount64 + (long)interval.TotalMilliseconds;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception e)
            {
                Console.Error.WriteLine(e.Message);
                if (Ready) Log("Fehler", "Paketordner nicht erreichbar");
                Ready = false;
                Message = "Paketordner nicht erreichbar. Nächster Versuch in 15 Sekunden.";
            }
            var delay = copies.Values.Any(c => c.Error == null) ? TimeSpan.FromSeconds(1) : interval;
            if (await refresh.WaitAsync(delay, stoppingToken))
            {
                await Task.Delay(500, stoppingToken);
                refresh.Wait(0);
                nextMetadata = 0;
            }
        }
    }

    void Scan(CancellationToken token, bool rescan)
    {
        var next = new Dictionary<string, Entry>();
        var errors = new List<string>();
        var previous = Files.Values.ToDictionary(x => x.Path, StringComparer.OrdinalIgnoreCase);
        var knownVersions = new Dictionary<string, string>(versions);
        var finished = copies.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var observed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var settling = false;
        IEnumerable<FileInfo> archives = new DirectoryInfo(root).GetFiles("*.lanlib.zip").OrderBy(f => f.Name);
        try
        {
            if (Directory.Exists(ImportsFolder) && !Linked(ImportsFolder))
                archives = archives.Concat(new DirectoryInfo(ImportsFolder).GetFiles("*.lanlib.zip").OrderBy(f => f.Name));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            errors.Add("Importordner nicht lesbar. Bitte Zugriffsrechte prüfen.");
        }
        var components = new DirectoryInfo(ComponentsFolder);
        try
        {
            if (File.GetAttributes(components.FullName).HasFlag(FileAttributes.ReparsePoint))
                errors.Add("Windows-Komponenten · Verknüpfungen als Ordner components werden nicht unterstützt.");
            else archives = archives.Concat(components.GetFiles("*.lanlib.zip").OrderBy(f => f.Name));
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { } // Optional folder.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            errors.Add("Windows-Komponenten · Ordner components nicht lesbar. Bitte Zugriffsrechte prüfen.");
        }
        if (File.Exists(LancadePath) && ManagedPath(LancadePath)) archives = archives.Append(new FileInfo(LancadePath));
        foreach (var listed in archives)
        {
            token.ThrowIfCancellationRequested();
            var path = listed.FullName;
            previous.TryGetValue(path, out var cached);
            // Directory enumeration on Windows can report a stale size until the writer closes.
            var file = cached == null || IsPending(path) ? new FileInfo(path) : listed;
            void Defer()
            {
                finished.Remove(path);
                if (cached != null) next.TryAdd(cached.Info.Hash, cached);
            }
            try
            {
                if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                observed.Add(path);
                var entry = cached;
                if (!Settled(file, entry, errors))
                {
                    if (copies[path].Error == null) settling = true;
                    Defer();
                    continue;
                }
                // FileShare.Read denies writers and renames through verification and metadata sync.
                using var stream = file.OpenRead();
                if (dirty.ContainsKey(path) || stream.Length != file.Length ||
                    File.GetLastWriteTimeUtc(path) != file.LastWriteTimeUtc)
                {
                    dirty[path] = -1;
                    Defer();
                    RefreshMetadata();
                    continue;
                }
                if (entry == null || copies.ContainsKey(path))
                {
                    var state = copies[path];
                    var info = InspectCopy(file.Name, stream, token,
                        progress => copies[path] = state with { Progress = progress, Error = null });
                    if (InComponents(path) && !info.Game.Id.StartsWith("runtime-", StringComparison.Ordinal))
                        throw new InvalidDataException("Im Ordner components sind nur Windows-Komponenten erlaubt.");
                    if (dirty.ContainsKey(path) || stream.Length != file.Length ||
                        File.GetLastWriteTimeUtc(path) != file.LastWriteTimeUtc)
                    {
                        dirty[path] = -1;
                        Defer();
                        continue;
                    }
                    if (entry?.Info.Blocks == null || entry.Info.Hash != info.Hash || entry.Modified != file.LastWriteTimeUtc)
                        entry = new(file.FullName, file.LastWriteTimeUtc, info);
                }
                else if (!rescan)
                {
                    // Fast copy retries must not rehash the artwork of every unchanged game.
                    next[entry.Info.Hash] = entry;
                    continue;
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
            catch (IOException e) when ((e.HResult & 0xffff) is 32 or 33 || e is FileNotFoundException)
            {
                copies[path] = new(file.Length, file.LastWriteTimeUtc, Environment.TickCount64,
                    Progress: new(file.Name, "Kopieren", file.Length));
                Defer();
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                var reason = e is InvalidDataException ? e.Message : "Paket prüfen";
                copies[path] = new(file.Length, file.LastWriteTimeUtc, Environment.TickCount64, reason);
                Defer();
                errors.Add(file.Name + " · " + reason);
                Console.Error.WriteLine(file.Name + " " + e.Message);
            }
        }
        if (knownVersions.Count != versions.Count)
        {
            Package.Write(history, knownVersions);
            versions = knownVersions;
        }
        if (!next.SequenceEqual(Files))
        {
            Package.Write(index, next);
            foreach (var (hash, entry) in next)
                if (!Files.TryGetValue(hash, out var old)) Log("Katalog", "Aufgenommen · " + entry.Info.Label);
                else if (old.Info.Details?.Revision != entry.Info.Details?.Revision) Log("Katalog", "Metadaten · " + entry.Info.Label);
            foreach (var hash in Files.Keys.Except(next.Keys)) Log("Katalog", "Entfernt · " + Files[hash].Info.Label);
            Files = next;
            Revision = Guid.NewGuid().ToString("N");
        }
        foreach (var path in finished) copies.TryRemove(path, out _);
        foreach (var path in dirty.Keys)
            if (!observed.Contains(path) && !File.Exists(path)) dirty.TryRemove(path, out _);
        foreach (var error in errors.Except(Errors)) Log("Fehler", error);
        Errors = errors.ToArray();
        Message = $"Letzte Prüfung um {DateTime.Now:HH:mm:ss}";
        if (!settling || next.Count > 0) Ready = true;
    }
}

static partial class Identity
{
    static X509Certificate2 Generate()
    {
        using var rsa = RSA.Create(3072);
        var request = new CertificateRequest("CN=" + Environment.MachineName, rsa,
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(Environment.MachineName);
        names.AddDnsName("localhost");
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));
    }

    public static X509Certificate2 ServiceCertificate(string data)
    {
        var path = Path.Combine(data, "server.pfx");
        if (!File.Exists(path))
        {
            using var cert = Generate();
            File.WriteAllBytes(path + ".tmp", cert.Export(X509ContentType.Pfx));
            File.Move(path + ".tmp", path);
        }
        return X509CertificateLoader.LoadPkcs12FromFile(path, null);
    }
}
