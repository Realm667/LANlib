using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace LANlib;

public sealed partial class PeerSession : IAsyncDisposable
{
    readonly Connection server;
    readonly Library library;
    readonly Guid id = Guid.NewGuid();
    readonly CancellationTokenSource stop = new();
    readonly SemaphoreSlim update = new(1, 1);
    readonly SemaphoreSlim uploads = new(6, 6);
    readonly RateGate up = new(), down = new();
    readonly HttpClient tracker;
    readonly Sharing options;
    readonly UpdateCheck? updates;
    readonly ConcurrentDictionary<string, SharedFile> shares = new();
    readonly ConcurrentDictionary<Guid, HttpClient> clients = new();
    volatile Release[] catalog = [];
    volatile DirectoryReply? directory;
    WebApplication? host;
    X509Certificate2? certificate;
    Task? loop;
    int port;
    long sent, received, peerBytes, lastContact;
    long lastTime = Environment.TickCount64, lastSent, lastDown;
    string pin = "";
    volatile TransferMeter? download;
    public volatile string[] OutdatedHashes = [];
    public string Message { get; set; } = "";
    public string UploadError { get; private set; } = "";
    public bool BackgroundAllowed { get; set; } = true;
    public bool Playing { get; set; }
    public long DownloadRate { get; private set; }
    public bool Uploading => uploads.CurrentCount < 6;
    public long UploadRate { get; private set; }
    public long FromPeers => Interlocked.Read(ref peerBytes);
    public long FromServer => Math.Max(0, Interlocked.Read(ref received) - FromPeers);
    public int PeerCount => directory?.Peers.Length ?? 0;
    DirectoryReply? Recent => Environment.TickCount64 - Interlocked.Read(ref lastContact) < 15000 ? directory : null;
    public string? CatalogRevision => Recent?.CatalogRevision;
    public int? OtherCopies(string hash) => Recent is { Enabled: true } d ?
        d.Peers.Count(p => p.Offers.Any(o => o.Hash == hash && o.Map == null)) : null;
    sealed record Player(string Nickname, string? RealName, string? Color, PlayerAvatar? Avatar, bool LandashSignedIn);
    volatile Player? player;
    public void SetPlayer(string? nickname, string? realName, string? color = null, PlayerAvatar? avatar = null,
        bool landashSignedIn = false) =>
        player = nickname == null ? null : new(nickname, realName, color, avatar, landashSignedIn);
    public volatile string[] InstalledHashes = [];
    public volatile string[] ReadyHashes = [];
    public bool Enabled => options.Enabled && directory?.Enabled == true && BackgroundAllowed &&
        (!IsExternal || internet != null) &&
        Environment.TickCount64 - Interlocked.Read(ref lastContact) < (IsExternal ? 7000 : 15000);

    sealed record SharedFile(Release Release, string Path, Stock Availability);
    public PeerSession(Connection server, Library library, Sharing options, UpdateCheck? updates = null, IInternetPeers? rtc = null)
    {
        this.server = server;
        internet = IsExternal && options.Enabled && !options.ServerOnly ? rtc : null;
        this.library = library;
        this.options = options;
        this.updates = updates;
        tracker = server.Open();
        down.Limit = options.Download;
        up.Limit = options.Upload;
    }

    public async Task Start(Release[] games, bool test = false)
    {
        catalog = games;
        internet?.Start(server, ReadForPeer, ThrottleUpload);
        if (options.Enabled && !IsExternal)
        {
            try
            {
                using var rsa = RSA.Create(2048);
                var request = new CertificateRequest("CN=LANlib", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
                certificate = X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), null);
                pin = certificate.GetCertHashString(HashAlgorithmName.SHA256);
                var builder = WebApplication.CreateSlimBuilder();
                builder.Logging.ClearProviders();
                builder.WebHost.ConfigureKestrel(k =>
                {
                    k.Limits.MaxConcurrentConnections = 32;
                    k.Listen(test ? IPAddress.Loopback : IPAddress.Any, test ? 0 : LanPort,
                        endpoint => endpoint.UseHttps(certificate));
                });
                host = builder.Build();
                host.MapGet("/peer-check/{peer:guid}", (Guid peer, HttpContext ctx) =>
                    peer == id && Enabled && ctx.Connection.RemoteIpAddress is { } ip && Lan.Local(ip) &&
                    directory?.Key == ctx.Request.Headers["X-LANlib"].ToString()
                        ? Results.NoContent() : Results.NotFound());
                host.MapGet("/piece/{hash}/{block:int}", Serve);
                await host.StartAsync(stop.Token);
                port = new Uri(host.Urls.Single()).Port;
            }
            catch (Exception e) { UploadError = "Upload nicht verfügbar · " + e.GetBaseException().Message; }
        }
        await Announce();
        if (options.Enabled && !IsExternal && port != 0) monitor = MonitorLan();
        loop = Heartbeat();
    }

    public void Catalog(Release[] releases) => catalog = releases;
    async Task Heartbeat()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        try
        {
            while (await timer.WaitForNextTickAsync(stop.Token)) await Announce();
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    public async Task Announce()
    {
        await update.WaitAsync(stop.Token);
        try
        {
            long now = Environment.TickCount64;
            if (now - lastTime >= 500)
            {
                var total = Interlocked.Read(ref received);
                var output = Interlocked.Read(ref sent);
                DownloadRate = (total - lastDown) * 1000 / (now - lastTime);
                UploadRate = (output - lastSent) * 1000 / (now - lastTime);
                (lastTime, lastDown, lastSent) = (now, total, output);
            }
            up.Limit = Playing && options.ReducePlaying && options.Upload is 0 or > 2 ? 2 : options.Upload;
            foreach (var release in catalog)
            {
                var path = library.Archive(release);
                if (release.Blocks != null && File.Exists(path))
                    shares[release.Hash] = new(release, path, new(release.Hash));
            }
            var available = shares.Values.Where(s => File.Exists(s.Path) && catalog.Any(r => r.Hash == s.Release.Hash))
                .Select(s => s.Availability).ToArray();
            int listening = options.Enabled && BackgroundAllowed ? port : 0;
            var identity = player;
            var avatar = identity?.Avatar;
            if (avatar != null && directory?.AvatarId == avatar.Id) avatar = avatar with { Pixels = null };
            var transfer = download?.Snapshot() ?? default;
            var presence = new Presence(id, identity?.Nickname ?? Environment.MachineName, listening, pin, available, transfer.Label,
                DownloadRate, UploadRate, FromPeers,
                UploadError != "" ? UploadError : Message, InstalledHashes, ReadyHashes,
                identity?.RealName, identity == null ? null : Environment.MachineName, identity?.Color, avatar,
                Updates.Current.ToString(), updates?.RequiredVersion, OutdatedHashes, transfer.Hash, transfer.Done,
                internet != null && BackgroundAllowed && internet.State != PeerState.Unavailable,
                identity?.LandashSignedIn ?? false, ReportPeerState(), options.ServerOnly, transfer.Sources);
            using var response = await tracker.PostAsJsonAsync("presence", presence, stop.Token);
            response.EnsureSuccessStatusCode();
            directory = await response.Content.ReadFromJsonAsync<DirectoryReply>(stop.Token);
            Interlocked.Exchange(ref lastContact, Environment.TickCount64);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            directory = null;
        }
        finally
        {
            update.Release();
            if (internet != null)
            {
                if (Enabled && directory is {} current)
                    internet.Allow(current.Peers.Select(p => p.Id).ToArray(), current.RtcProbe, current.RtcInitiator);
                else internet.Allow([]);
            }
        }
    }

    async Task Serve(HttpContext context, string hash, int block)
    {
        var token = context.RequestAborted;
        var remote = context.Connection.RemoteIpAddress;
        if (!Enabled || remote == null || !Lan.Local(remote) || directory?.Key != context.Request.Headers["X-LANlib"].ToString() ||
            !shares.TryGetValue(hash, out var share) || !catalog.Any(r => r.Hash == hash) ||
            block < 0 || block >= share.Release.Blocks!.Length || !share.Availability.Has(block))
        {
            context.Response.StatusCode = 404;
            return;
        }
        if (!uploads.Wait(0)) { context.Response.StatusCode = 429; return; }
        try
        {
            using var file = new FileStream(share.Path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 65536, true);
            file.Position = block * (long)Release.BlockSize;
            var bytes = new byte[share.Release.Length(block)];
            await file.ReadExactlyAsync(bytes, token);
            if (!share.Release.Matches(block, bytes))
            {
                context.Response.StatusCode = 409;
                return;
            }
            context.Response.ContentLength = bytes.Length;
            for (int i = 0; i < bytes.Length; i += 65536)
            {
                if (!Enabled) { context.Abort(); return; }
                int count = Math.Min(65536, bytes.Length - i);
                await up.Wait(count, token);
                await context.Response.Body.WriteAsync(bytes.AsMemory(i, count), token);
                Interlocked.Add(ref sent, count);
            }
        }
        finally { uploads.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        internet?.Allow([]);
        if (loop != null) await loop;
        if (monitor != null) await monitor;
        if (internet != null) await internet.DisposeAsync();
        if (host != null)
        {
            using var timeout = new CancellationTokenSource(2000);
            try { await host.StopAsync(timeout.Token); } catch (OperationCanceledException) { }
            await host.DisposeAsync();
        }
        certificate?.Dispose();
        foreach (var client in clients.Values) client.Dispose();
        tracker.Dispose();
        stop.Dispose();
    }
}
