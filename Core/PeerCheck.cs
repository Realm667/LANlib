using System.Net;

namespace LANlib;

public enum LanPeerState
{
    Disabled, InternetMode, Paused, ServerDisabled, Offline, ListenerFailed,
    LocalOnly, ServerUnsupported, Unconfirmed, Unreachable, Reachable
}

public sealed partial class PeerSession
{
    public const int LanPort = 8744;
    Task? monitor;
    volatile PeerState lanStatus = PeerState.Checking;
    long lastCheck;

    PeerState ReportPeerState()
    {
        if (!options.Enabled) return PeerState.Disabled;
        if (!BackgroundAllowed) return PeerState.Paused;
        if (IsExternal) return options.ServerOnly ? PeerState.ServerOnly : internet?.State ?? PeerState.Unavailable;
        if (port == 0) return PeerState.Unavailable;
        return Enabled && Environment.TickCount64 - Interlocked.Read(ref lastCheck) < 60000
            ? lanStatus : PeerState.Checking;
    }

    // Keep probes independent of presence updates and package transfers.
    async Task MonitorLan()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        try
        {
            do
            {
                if (!Enabled) lanStatus = PeerState.Checking;
                else if (lanStatus == PeerState.Checking || Environment.TickCount64 - Interlocked.Read(ref lastCheck) >= 45000)
                    await CheckLan();
            } while (await timer.WaitForNextTickAsync(stop.Token));
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    internal static async Task<bool> VerifyListener(IPAddress address, int port, Guid id, string pin, string key,
        CancellationToken token)
    {
        using var client = new Connection($"https://{address}:{port}", pin).Open();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"peer-check/{id}");
        request.Headers.Add("X-LANlib", key);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            return response.StatusCode == HttpStatusCode.NoContent;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { return false; }
    }

    internal static LanPeerState ProbeResult(HttpStatusCode code) => code switch
    {
        HttpStatusCode.NoContent => LanPeerState.Reachable,
        HttpStatusCode.Conflict => LanPeerState.LocalOnly,
        HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed => LanPeerState.ServerUnsupported,
        HttpStatusCode.BadGateway => LanPeerState.Unreachable,
        _ => LanPeerState.Unconfirmed
    };

    public async Task<LanPeerState> CheckLan()
    {
        var result = await TestLan();
        lanStatus = result switch
        {
            LanPeerState.Reachable => PeerState.Reachable,
            LanPeerState.LocalOnly => PeerState.LocalOnly,
            LanPeerState.Paused or LanPeerState.ServerDisabled or LanPeerState.Offline => PeerState.Checking,
            LanPeerState.ListenerFailed => PeerState.Unavailable,
            LanPeerState.Unreachable => PeerState.Unreachable,
            _ => PeerState.Unconfirmed
        };
        Interlocked.Exchange(ref lastCheck, Environment.TickCount64);
        return result;
    }

    async Task<LanPeerState> TestLan()
    {
        if (!options.Enabled) return LanPeerState.Disabled;
        if (IsExternal) return LanPeerState.InternetMode;
        if (!BackgroundAllowed) return LanPeerState.Paused;
        if (Recent is not { } current) return LanPeerState.Offline;
        if (!current.Enabled) return LanPeerState.ServerDisabled;
        var token = stop.Token;
        if (port == 0 || !await VerifyListener(IPAddress.Loopback, port, id, pin, current.Key, token))
            return LanPeerState.ListenerFailed;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            using var client = server.Open();
            using var reply = await client.PostAsync($"peer-check/{id}", null, timeout.Token);
            return ProbeResult(reply.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            return LanPeerState.Unconfirmed;
        }
    }
}
