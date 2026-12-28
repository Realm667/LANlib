using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace LANlib;

// A dedicated, local WebView2 document only handles ICE and data channels.
// HTTPS credentials, file paths and the verified package catalog stay in .NET.
sealed class InternetPeers(Grid parent, string folder) : IInternetPeers
{
    internal bool LocalTest { get; init; }
    const string Page = "https://rtc.lanlib.invalid/";
    readonly CancellationTokenSource stop = new();
    readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    TaskCompletionSource<bool>? probe;

    // A separate local document keeps diagnostics independent of downloads and active peer links.
    internal static async Task<bool> CheckWebRtc(Grid parent, string folder)
    {
        await using var test = new InternetPeers(parent, folder)
        {
            probe = new(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        test.Initialize();
        try { return await test.probe.Task.WaitAsync(TimeSpan.FromSeconds(10)); }
        catch (TimeoutException) { return false; }
    }
    readonly ConcurrentDictionary<string, Request> requests = new();
    readonly ConcurrentDictionary<(Guid, string), TaskCompletionSource> sending = new();
    readonly SemaphoreSlim signalOrder = new(1,1);
    volatile Guid[] allowed = [];
    sealed record ProbePlan(Guid? Partner, bool Initiate, long Since);
    volatile ProbePlan plan = new(null, false, 0);
    sealed record Contact(Guid Peer, long At);
    volatile Contact? contact;
    public PeerState State
    {
        get
        {
            if (ready.Task.IsFaulted) return PeerState.Unavailable;
            if (!ready.Task.IsCompletedSuccessfully) return PeerState.Checking;
            var peers = allowed;
            if (peers.Length == 0) return PeerState.NoPeer;
            long now = Environment.TickCount64;
            if (contact is {} c && now - c.At < 7000 && peers.Contains(c.Peer)) return PeerState.Reachable;
            var test = plan;
            if (test.Partner == null) return PeerState.Unconfirmed;
            return now - test.Since < 22000 ? PeerState.Checking : PeerState.Unreachable;
        }
    }
    long heartbeat;
    WebView2? view;
    HttpClient? client;
    Func<Guid, string, int, CancellationToken, Task<byte[]?>> read = null!;
    Func<Guid, int, CancellationToken, ValueTask> throttle = null!;
    sealed class Request(Guid peer, byte[] output, CancellationTokenSource idle)
    {
        public Guid Peer => peer;
        public readonly TaskCompletionSource Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int offset;
        public void Part(string data, bool end)
        {
            if (data.Length > 12288 || !Convert.TryFromBase64String(data, output.AsSpan(offset), out int n) || n == 0)
                throw new IOException("Ungültige Blockdaten.");
            offset += n;
            idle.CancelAfter(TimeSpan.FromSeconds(20));
            if (end && offset == output.Length) Done.TrySetResult();
            else if (end || offset >= output.Length) throw new IOException("Unvollständiger Block.");
        }
    }

    public void Start(Connection server, Func<Guid, string, int, CancellationToken, Task<byte[]?>> reader,
        Func<Guid, int, CancellationToken, ValueTask> limit)
    {
        read = reader;
        throttle = limit;
        client = server.Open();
        _ = parent.Dispatcher.InvokeAsync(Initialize);
    }

    async void Initialize()
    {
        try
        {
            if (stop.IsCancellationRequested) return;
            var browser = new WebView2 { Width = 1, Height = 1, Visibility = Visibility.Hidden, IsHitTestVisible = false };
            parent.Children.Add(view = browser);
            var env = await CoreWebView2Environment.CreateAsync(userDataFolder: Path.Combine(folder, "RtcView"));
            if (stop.IsCancellationRequested) return;
            await browser.EnsureCoreWebView2Async(env);
            if (stop.IsCancellationRequested) return;
            var web = browser.CoreWebView2;
            web.Settings.AreHostObjectsAllowed = web.Settings.AreDevToolsEnabled = false;
            web.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            web.NavigationStarting += (_, e) => e.Cancel = e.Uri != Page;
            web.NewWindowRequested += (_, e) => e.Handled = true;
            web.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            web.WebResourceRequested += (_, e) => e.Response = e.Request.Uri == Page ?
                env.CreateWebResourceResponse(typeof(InternetPeers).Assembly.GetManifestResourceStream("InternetPeers.html")!,
                    200, "OK", "Content-Type: text/html; charset=utf-8") :
                env.CreateWebResourceResponse(null, 403, "Blocked", "");
            web.WebMessageReceived += Message;
            web.Navigate(Page);
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(15), stop.Token);
            if (probe != null) { Post(new { kind = "probe" }); return; }
            // A new peer's offer may arrive just before our next directory refresh.
            var deferred = new List<(RtcSignal Signal, long Arrival)>();
            while (!stop.IsCancellationRequested)
            {
                if (Environment.TickCount64 - Interlocked.Read(ref heartbeat) > 7000 && allowed.Length > 0) Allow([]);
                if (allowed.Length > 0)
                {
                    try
                    {
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                        timeout.CancelAfter(3500);
                        var messages = await client!.GetFromJsonAsync<RtcSignal[]>("signal", timeout.Token);
                        long now = Environment.TickCount64;
                        foreach (var m in messages ?? [])
                            if (deferred.Count < 256) deferred.Add((m, now));
                        foreach (var (m, _) in deferred)
                            if (allowed.Contains(m.Peer)) Post(new { kind = "signal", peer = m.Peer, data = m.Data });
                        deferred.RemoveAll(x => allowed.Contains(x.Signal.Peer) || now - x.Arrival > 4500);
                    }
                    catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
                    { deferred.Clear(); Allow([]); }
                }
                await Task.Delay(500, stop.Token);
            }
        }
        catch (Exception ex)
        {
            if (probe != null) { probe.TrySetResult(false); return; }
            ready.TrySetException(new IOException("WebRTC nicht verfügbar.", ex)); Allow([]);
        }
    }

    public void Allow(Guid[] peers, Guid? probePeer = null, bool initiate = false)
    {
        if (probePeer is {} target && !peers.Contains(target)) probePeer = null;
        if (plan.Partner != probePeer || plan.Initiate != initiate)
            plan = new(probePeer, initiate, Environment.TickCount64);
        if (contact is {} c && !peers.Contains(c.Peer)) contact = null;
        allowed = peers;
        Interlocked.Exchange(ref heartbeat, Environment.TickCount64);
        foreach (var req in requests.Values)
            if (!peers.Contains(req.Peer)) req.Done.TrySetCanceled();
        if (ready.Task.IsCompletedSuccessfully) UpdatePeers();
    }

    void UpdatePeers()
    {
        var test = plan;
        Post(new { kind = "allow", peers = allowed, local = LocalTest, partner = test.Partner, initiate = test.Initiate });
    }

    void Post(object message)
    {
        var json = JsonSerializer.Serialize(message);
        _ = parent.Dispatcher.InvokeAsync(() =>
        {
            try { if (!stop.IsCancellationRequested) view?.CoreWebView2?.PostWebMessageAsJson(json); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.Message); }
        });
    }

    public async Task Read(Guid peer, string hash, int block, byte[] output, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token, stop.Token);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        await ready.Task.WaitAsync(limit.Token);
        if (!allowed.Contains(peer)) throw new IOException("Peer abgemeldet.");
        string id = Guid.NewGuid().ToString("N");
        // Isolate late channel messages from the HTTP fallback buffer.
        var buffer = new byte[output.Length];
        var request = new Request(peer, buffer, limit);
        requests[id] = request;
        try
        {
            Post(new { kind = "read", peer, id, hash, index = block });
            await request.Done.Task.WaitAsync(limit.Token);
            buffer.CopyTo(output, 0);
        }
        finally
        {
            requests.TryRemove(id, out _);
            Post(new { kind = "cancel", peer, id });
        }
    }

    async void Message(object? sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (args.Source != Page || stop.IsCancellationRequested) return;
        try
        {
            using var doc = JsonDocument.Parse(args.WebMessageAsJson);
            var msg = doc.RootElement;
            string kind = msg.GetProperty("kind").GetString()!;
            if (kind == "probe") { probe?.TrySetResult(msg.GetProperty("ok").GetBoolean()); return; }
            if (kind == "ready") { ready.TrySetResult(); UpdatePeers(); return; }
            if (kind == "contact")
            {
                var value = msg.GetProperty("peer");
                contact = value.ValueKind == JsonValueKind.String && value.TryGetGuid(out var other) && allowed.Contains(other)
                    ? new(other, Environment.TickCount64) : null;
                return;
            }
            var peer = msg.GetProperty("peer").GetGuid();
            if (!allowed.Contains(peer)) return;
            if (kind == "signal")
            {
                string signal = msg.GetProperty("data").GetString()!;
                await signalOrder.WaitAsync(stop.Token);
                try { using var result = await client!.PostAsJsonAsync("signal", new RtcSignal(peer, signal), stop.Token); }
                finally { signalOrder.Release(); }
                return;
            }
            string id = msg.GetProperty("id").GetString()!;
            if (kind == "ack") { if (sending.TryGetValue((peer,id), out var done)) done.TrySetResult(); return; }
            if (kind == "request")
            {
                var key = msg.GetProperty("key").GetString()!;
                var hash = msg.GetProperty("hash").GetString()!;
                int index = msg.GetProperty("index").GetInt32();
                if (sending.Count >= 6 || !sending.TryAdd((peer,id), new())) { Post(new {kind="error",peer,id,key}); return; }
                try
                {
                    var bytes = await read(peer, hash, index, stop.Token) ?? throw new IOException();
                    const int part = 96 * 1024;
                    for (int i = 0; i < bytes.Length; i += part)
                    {
                        int n = Math.Min(bytes.Length - i, part);
                        await throttle(peer, n, stop.Token);
                        if (!allowed.Contains(peer)) break;
                        var ack = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        sending[(peer,id)] = ack;
                        Post(new {kind="send",peer,id,key,data=Convert.ToBase64String(bytes,i,n),end=i+n==bytes.Length});
                        await ack.Task.WaitAsync(TimeSpan.FromSeconds(5),stop.Token);
                    }
                }
                catch (Exception) { Post(new {kind="error",peer,id,key}); }
                finally { sending.TryRemove((peer,id),out _); }
                return;
            }
            if (!requests.TryGetValue(id,out var req) || req.Peer != peer) return;
            try
            {
                if (kind == "fail") throw new IOException();
                req.Part(msg.GetProperty("data").GetString()!,msg.GetProperty("end").GetBoolean());
            }
            catch (Exception) { req.Done.TrySetException(new IOException("Peer nicht verfügbar.")); }
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.Message); }
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        Allow([]);
        client?.Dispose();
        await parent.Dispatcher.InvokeAsync(() =>
        {
            if (view == null) return;
            parent.Children.Remove(view); view.Dispose(); view = null;
        });
    }
}
