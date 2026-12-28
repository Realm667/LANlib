namespace LANlib;

public record RtcSignal(Guid Peer, string Data);

public interface IInternetPeers : IAsyncDisposable
{
    void Start(Connection server, Func<Guid, string, int, CancellationToken, Task<byte[]?>> read,
        Func<Guid, int, CancellationToken, ValueTask> throttle);
    void Allow(Guid[] peers, Guid? probePeer = null, bool initiate = false);
    PeerState State { get; }
    Task Read(Guid peer, string hash, int block, byte[] output, CancellationToken token);
}

public sealed partial class PeerSession
{
    readonly IInternetPeers? internet;
    public bool IsExternal => server.InternetToken != null;

    bool CanShare(Guid peer) => Enabled && Recent?.Peers.Any(p => p.Id == peer) == true;

    async Task<byte[]?> ReadForPeer(Guid peer, string hash, int block, CancellationToken token)
    {
        if (!CanShare(peer) || !shares.TryGetValue(hash, out var share) || !catalog.Any(r => r.Hash == hash) ||
            block < 0 || block >= share.Release.Blocks!.Length || !share.Availability.Has(block) || !uploads.Wait(0))
            return null;
        try
        {
            await using var file = new FileStream(share.Path, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, 65536, true);
            file.Position = block * (long)Release.BlockSize;
            var bytes = new byte[share.Release.Length(block)];
            await file.ReadExactlyAsync(bytes, token);
            return CanShare(peer) && share.Release.Matches(block, bytes) ? bytes : null;
        }
        finally { uploads.Release(); }
    }

    async ValueTask ThrottleUpload(Guid peer, int count, CancellationToken token)
    {
        await up.Wait(count, token);
        if (!CanShare(peer)) throw new OperationCanceledException();
        Interlocked.Add(ref sent, count);
    }
}
