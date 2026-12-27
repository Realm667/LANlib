using LANlib;
using System.IO.Compression;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using System.Windows;

internal sealed record LancadeSetting(bool Enabled);

internal sealed class LancadeFeed(Catalog catalog) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var http = LancadeFeed.Client();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                while (!catalog.Ready) await Task.Delay(500, stoppingToken);
                await catalog.ImportLancade(http, stoppingToken);
            }
            catch (UnauthorizedAccessException) when (!stoppingToken.IsCancellationRequested)
            {
                catalog.ReportLancadeAccessDenied();
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                catalog.LancadeMessage = "LANcade · " + ex.GetBaseException().Message;
            }
            await catalog.WaitForLancade(stoppingToken);
        }
    }

    internal static HttpClient Client()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 1024 * 1024 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("LANlib/" + Updates.Current);
        return client;
    }
}

partial class Catalog
{
    // Keep write permissions separate from the server's read-only manual packages.
    internal string LancadeFolder => Path.Combine(root, "lancade-github");
    internal string LancadePath => Path.Combine(LancadeFolder, "lancade.lanlib.zip");
    string DisabledMarker => Path.Combine(LancadeFolder, "github.disabled");
    readonly SemaphoreSlim lancadeCheck = new(0, 1);
    internal volatile string LancadeMessage = "";
    internal volatile bool LancadeAccessDenied;
    internal volatile bool Importing;

    internal void ReportLancadeAccessDenied()
    {
        LancadeMessage = "Kein Änderungszugriff auf den Ordner lancade-github.";
        LancadeAccessDenied = true;
    }

    // Retrying must never undo a concurrent decision to disable the feed.
    internal bool RetryLancade()
    {
        lock (catalogLock)
        {
            if (!LancadeAccessDenied || !LancadeEnabled) return false;
            RequestLancade();
            return true;
        }
    }

    void RequestLancade()
    {
        LancadeAccessDenied = false;
        LancadeMessage = "LANcade · Prüfung angefordert";
        if (lancadeCheck.CurrentCount == 0) lancadeCheck.Release();
    }

    static bool Linked(string path)
    {
        var dir = new DirectoryInfo(path);
        return dir.Exists && dir.Attributes.HasFlag(FileAttributes.ReparsePoint);
    }
    bool SafeFolder => !Linked(LancadeFolder) && !Linked(Sidecar.Folder(LancadePath));
    internal bool LancadeEnabled => Directory.Exists(root) && SafeFolder && !File.Exists(DisabledMarker);

    internal bool ManagedPath(string path) =>
        string.Equals(path, LancadePath, StringComparison.OrdinalIgnoreCase) && SafeFolder;

    internal Task WaitForLancade(CancellationToken token) =>
        lancadeCheck.WaitAsync(TimeSpan.FromMinutes(15), token);

    internal void EnableLancade(bool enabled)
    {
        lock (catalogLock)
        {
            if (!Directory.Exists(root) || !SafeFolder)
                throw new IOException("LANcade-Paketordner nicht verfügbar oder verknüpft.");
            Directory.CreateDirectory(LancadeFolder);
            if (enabled)
            {
                if (File.Exists(DisabledMarker)) File.Delete(DisabledMarker);
                RequestLancade();
            }
            else
            {
                if (!File.Exists(DisabledMarker)) File.Open(DisabledMarker, FileMode.CreateNew).Dispose();
                LancadeAccessDenied = false;
                LancadeMessage = "";
            }
        }
    }

    static Version InstalledVersion(string file)
    {
        if (!File.Exists(file)) return new(0, 0, 0);
        if (File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("LANcade-Paket ist verknüpft.");
        using var zip = ZipFile.OpenRead(file);
        var manifest = zip.GetEntry(Package.Manifest);
        if (manifest is { Length: > 0 and <= 262144 })
        {
            using var input = manifest.Open();
            var game = System.Text.Json.JsonSerializer.Deserialize<Game>(input, Package.Json);
            if (game is { Id: "lancade", Exe: "LANcade.exe" }) return Version.Parse(game.Version);
        }
        throw new InvalidDataException("Fremde Datei im LANcade-Ordner. Import abgebrochen.");
    }

    internal async Task ImportLancade(HttpClient http, CancellationToken stop)
    {
        if (!LancadeEnabled) return;
        LancadeAccessDenied = false;
        if (Files.Values.Any(e => e.Info.Game.Id == "lancade" && !ManagedPath(e.Path)))
            throw new InvalidDataException("Im Katalog gibt es bereits ein manuelles LANcade-Paket.");
        LancadeMessage = "LANcade · Prüfe GitHub …";
        var latest = await LancadeRelease.LatestAsync(http, stop);
        var file = LancadePath;
        var previous = InstalledVersion(file);
        if (previous >= latest.Version)
        {
            LancadeMessage = $"LANcade {previous} · aktuell";
            return;
        }
        Directory.CreateDirectory(Sidecar.Folder(file));
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".part";
        var probe = temp + ".probe";
        Importing = true;
        try
        {
            await latest.Fetch(http, temp, percent => LancadeMessage = $"LANcade {latest.Version} · {percent} %", stop);
            LancadeMessage = "LANcade · Paket prüfen …";
            var item = latest.ConvertPackage(temp, probe, stop);
            File.SetLastWriteTimeUtc(temp, latest.Published.UtcDateTime);
            lock (catalogLock)
            {
                stop.ThrowIfCancellationRequested();
                if (!LancadeEnabled || InstalledVersion(file) != previous) return;
                if (Files.Values.Any(e => e.Info.Game.Id == "lancade" && !ManagedPath(e.Path)) ||
                    versions.TryGetValue("lancade/" + item.Game.Version, out var known) && known != item.Hash)
                    throw new InvalidDataException("Konflikt mit vorhandenem LANcade-Paket.");
                if (!File.Exists(Sidecar.Xml(file))) CreateMetadata(file, probe, item, latest.Published);
                else Sidecar.Load(file);
                File.Move(temp, file, previous > new Version(0, 0, 0));
                dirty[file] = -1;
                RefreshMetadata();
                LancadeMessage = $"LANcade {latest.Version} · importiert";
            }
        }
        finally
        {
            Importing = false;
            File.Delete(probe);
            File.Delete(temp);
        }
    }

    static bool TryExportIcon(string exe, string logo)
    {
        if (ServerTaskbar.PrivateExtractIcons(exe, 0, 256, 256, out var icon, out _, 1, 0) != 1 || icon == 0) return false;
        try
        {
            var bitmap = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var output = new FileStream(logo, FileMode.CreateNew);
            encoder.Save(output);
            return true;
        }
        finally { ServerTaskbar.DestroyIcon(icon); }
    }

    static void CreateMetadata(string file, string exe, Release item, DateTimeOffset published)
    {
        Sidecar.Create(file, item);
        var xml = Sidecar.Load(file);
        xml.SetElementValue("Genre", "Partyspiel, Minispiele");
        xml.SetElementValue("PlayersMax", 12);
        xml.SetElementValue("Pvp", true);
        xml.SetElementValue("Internet", false);
        xml.SetElementValue("Website", LancadeRelease.Website);
        xml.SetElementValue("PackageDate", published.ToString("yyyy-MM-dd"));
        var logo = Path.Combine(Sidecar.Folder(file), "logo.png");
        if (!File.Exists(logo) && TryExportIcon(exe, logo)) xml.SetElementValue("Logo", "logo.png");
        Sidecar.Save(file, xml);
    }
}
