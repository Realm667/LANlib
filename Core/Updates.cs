using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LANlib;

public record UpdateInfo(string Name, string Version, long Size, string Sha256, string Signature)
{
    internal byte[] Payload() => Encoding.UTF8.GetBytes(FormattableString.Invariant($"LANlib/1|{Name}|{Version}|{Size}|{Sha256}"));

    public System.Version Check(string product)
    {
        if (Name != product || !System.Version.TryParse(Version, out var v) || v.Build < 0 ||
            v.Revision >= 0 || v.ToString() != Version || Size is <= 0 or > 512L * 1024 * 1024 ||
            Sha256 is not { Length: 64 } || !Sha256.All(char.IsAsciiHexDigit) || Signature is not { Length: 88 })
            throw new InvalidDataException("Ungültige Updateinformationen.");
        using var verifier = ECDsa.Create();
        verifier.ImportSubjectPublicKeyInfo(Convert.FromBase64String(Updates.PublicKey), out _);
        if (!verifier.VerifyData(Payload(), Convert.FromBase64String(Signature), HashAlgorithmName.SHA256))
            throw new InvalidDataException("Die Signatur des Updates ist ungültig.");
        return v;
    }

    public bool Matches(string path)
    {
        if (!File.Exists(path) || new FileInfo(path).Length != Size) return false;
        using var input = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(input)) == Sha256;
    }
}

public sealed class Updates
{
    public const string Client = "LANlib.exe", Server = "LANlib.Server.exe";
    internal const string PublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEza5eCRdo2E6RD7Ww4pijWRZSERUw6+KWnC7AqLc9/1kEOOzBLj05S2F+A0qKUVup86XhuuSqCBJZinKaS438VQ==";
    public static readonly Version Current = new(typeof(Updates).Assembly.GetName().Version!.ToString(3));
    const string Releases = "https://github.com/Realm667/LANlib/releases/";
    readonly string product, data;
    readonly Version installed;
    readonly Func<HttpClient> github;
    readonly Func<HttpClient>? lan;
    string Required => Path.Combine(data, product + ".required.json");
    public string Download => Path.Combine(data, product + ".download");
    public string Component => product == Client ? "Client" : "Server";
    public static string Storage(bool service = false) => service
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "LANlib", "Server", "Updates")
        : Path.Combine(PortableData.Root, "updates");

    public Updates(string product, Connection? server = null, bool service = false) :
        this(product, Storage(service), Current, () => new HttpClient(new HttpClientHandler
            { MaxAutomaticRedirections = 5 }), server == null ? null : () => server.Open()) { }

    internal Updates(string product, string data, Version installed, Func<HttpClient> github, Func<HttpClient>? lan)
    {
        if (product is not (Client or Server)) throw new ArgumentException(nameof(product));
        (this.product, this.data, this.installed, this.github, this.lan) = (product, data, installed, github, lan);
    }

    public static UpdateInfo Read(Stream input, string name)
    {
        var info = JsonSerializer.Deserialize<UpdateInfo>(input, Package.Json) ?? throw new InvalidDataException("Updateinformationen fehlen.");
        info.Check(name);
        return info;
    }

    HttpClient Open(bool local)
    {
        var client = local ? lan!() : github();
        if (!local) client.BaseAddress = new Uri(Releases);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("LANlib/" + Current);
        return client;
    }

    bool githubVerified, lanVerified;

    string CheckResult()
    {
        if (!githubVerified && !lanVerified)
            return "Keine Updatequelle erreichbar. Bitte Verbindung prüfen.";
        if (!githubVerified) return $"Im LAN aktuell ({installed}). GitHub nicht erreichbar.";
        if (lan != null && !lanVerified) return $"Auf GitHub aktuell ({installed}). LAN-Server nicht erreichbar.";
        return $"LANlib {Component} {installed} ist aktuell.";
    }

    async Task<UpdateInfo?> Probe(bool local)
    {
        if (local && lan == null) return null;
        try
        {
            using var client = Open(local);
            client.Timeout = TimeSpan.FromSeconds(local ? 4 : 7);
            client.MaxResponseContentBufferSize = 8192;
            var url = (local ? "updates/" : "latest/download/") + product + ".json";
            using var reply = await client.GetAsync(url).ConfigureAwait(false);
            if (!reply.IsSuccessStatusCode) return null;
            using var body = await reply.Content.ReadAsStreamAsync().ConfigureAwait(false);
            var info = Read(body, product);
            if (local) lanVerified = true;
            else githubVerified = true;
            return info;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException)
        {
            return null;
        }
    }

    // Only signed requirements can persist across restarts. A failed transfer must never
    // turn a known mandatory upgrade into an optional one when the PC goes offline.
    public void ImportLegacy(string legacyStorage)
    {
        // Preserve a previously verified pending obligation even on the first offline start.
        if (File.Exists(Required)) return;
        var previous = Path.Combine(legacyStorage, Path.GetFileName(Required));
        if (!File.Exists(previous)) return;
        using var file = File.OpenRead(previous);
        var legacy = Read(file, product);
        if (Version.Parse(legacy.Version) <= installed) return;
        Directory.CreateDirectory(data);
        Package.Write(Required, legacy);
        var download = Path.Combine(legacyStorage, Path.GetFileName(Download));
        if (!File.Exists(Download) && legacy.Matches(download)) File.Copy(download, Download);
    }

    internal async Task<UpdateInfo?> Resolve(Action<UpdateInfo>? mandatory = null)
    {
        lanVerified = githubVerified = false;
        UpdateInfo? required = null;
        if (File.Exists(Required))
        {
            using var file = File.OpenRead(Required);
            required = Read(file, product);
        }
        var best = required == null ? installed : Version.Parse(required.Version);
        if (best < installed) best = installed;
        if (best > installed) mandatory?.Invoke(required!);
        var pending = new List<Task<UpdateInfo?>> { Probe(true), Probe(false) };
        Exception? invalid = null;
        while (pending.Count != 0)
        {
            var task = await Task.WhenAny(pending).ConfigureAwait(false);
            pending.Remove(task);
            UpdateInfo? info;
            try { info = await task.ConfigureAwait(false); }
            catch (Exception e) when (e is JsonException or InvalidDataException or FormatException or CryptographicException)
            {
                invalid = e;
                continue;
            }
            if (info == null) continue;
            var next = Version.Parse(info.Version);
            if (next <= best) continue;
            mandatory?.Invoke(info);
            Directory.CreateDirectory(data);
            Package.Write(Required, info);
            best = next;
            required = info;
        }
        if (best > installed) return required;
        if (invalid != null) throw new InvalidDataException("Die Updatequelle hat keine gültige LANlib-Signatur geliefert.", invalid);
        return null;
    }

    sealed class DownloadProgress(Action<string> notify) : IProgress<string>
    {
        public void Report(string message) => notify(message);
    }

    // Each pass uses the current LAN connection. Keep the caller's context for
    // the idle check and the restart, but never hash or copy files on the UI thread.
    public static async Task Watch(Func<Updates> source, Func<bool> busy,
        Func<Updates, UpdateInfo, Task> restart, Action<string, bool> report,
        CancellationToken stop, TimeSpan? interval = null, UpdateCheck? check = null)
    {
        check ??= new();
        var period = interval ?? TimeSpan.FromMinutes(10);
        var delay = period;
        bool required = false;
        try
        {
            while (true)
            {
                bool manual = await check.Wait(delay, stop);
                stop.ThrowIfCancellationRequested();
                try
                {
                    var updates = source();
                    var notifications = new Progress<string>(message => report(message, true));
                    var progress = new DownloadProgress(message =>
                    {
                        check.Set(message, true);
                        ((IProgress<string>)notifications).Report(message);
                    });
                    var next = await Task.Run(() => updates.Prepare(progress, info =>
                    {
                        required = true;
                        check.RequiredVersion = info.Version;
                        progress.Report($"Pflichtupdate auf {info.Version} …");
                    }), stop);
                    stop.ThrowIfCancellationRequested();
                    delay = period;
                    if (next == null)
                    {
                        check.Set(manual ? updates.CheckResult() : "", false);
                        continue;
                    }
                    if (busy())
                    {
                        var waiting = $"Version {next.Version} bereit · Neustart nach laufenden Vorgängen";
                        check.Set(waiting, true);
                        report(waiting, true);
                        while (busy()) await Task.Delay(TimeSpan.FromSeconds(2), stop);
                    }
                    var installing = $"Version {next.Version} wird installiert. LANlib startet neu …";
                    check.Set(installing, true);
                    report(installing, true);
                    await restart(updates, next);
                    return;
                }
                catch (Exception e)
                {
                    if (stop.IsCancellationRequested) return;
                    delay = TimeSpan.FromMinutes(1);
                    check.Set("Update fehlgeschlagen. Automatischer neuer Versuch in einer Minute.", false);
                    report($"Updateprüfung in 1 Min. erneut · {e.GetBaseException().Message}", required);
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    public async Task<UpdateInfo?> Prepare(IProgress<string>? status = null, Action<UpdateInfo>? mandatory = null)
    {
        var info = await Resolve(mandatory).ConfigureAwait(false);
        if (info == null) return null;
        if (info.Matches(Download)) return info;
        Exception? failure = null;
        foreach (bool local in new[] { true, false })
        {
            if (local && lan == null) continue;
            var source = local ? "LAN-Server" : "GitHub";
            status?.Report($"{Component} {info.Version} wird von {source} geladen …");
            string temp = Download + "." + Guid.NewGuid().ToString("N") + ".part";
            try
            {
                using var client = Open(local);
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
                client.Timeout = TimeSpan.FromSeconds(25);
                var url = local ? "updates/" + product : $"download/v{info.Version}/{product}";
                using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength is long length && length != info.Size)
                    throw new InvalidDataException("Falsche Dateigröße.");
                using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true))
                {
                    var buffer = new byte[131072];
                    int last = -1;
                    while (true)
                    {
                        timeout.CancelAfter(TimeSpan.FromSeconds(45));
                        int count = await stream.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
                        if (count == 0) break;
                        if (output.Position + count > info.Size) throw new InvalidDataException("Update zu groß.");
                        await output.WriteAsync(buffer.AsMemory(0, count), timeout.Token).ConfigureAwait(false);
                        int percent = (int)(output.Position * 100 / info.Size);
                        if (percent != last) status?.Report($"{Component} {info.Version}   ·   {source}   ·   {percent} %");
                        last = percent;
                    }
                }
                if (!info.Matches(temp)) throw new InvalidDataException("Die Prüfsumme stimmt nicht.");
                File.Move(temp, Download, true);
                return info;
            }
            catch (Exception e) when (e is IOException or HttpRequestException or InvalidDataException or OperationCanceledException)
            {
                failure = e;
            }
            finally { File.Delete(temp); }
        }
        throw new IOException($"{Component} {info.Version} ist erforderlich. Download fehlgeschlagen. " + failure?.Message, failure);
    }
}
