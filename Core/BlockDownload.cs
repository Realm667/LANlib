using System.Net;
using System.Net.Http.Headers;

namespace LANlib;

public sealed partial class PeerSession
{
    public async Task Download(Release release, string file, Action<long> progress, CancellationToken token)
    {
        Connection.Validate(release);
        active = release.Label;
        activeHash = release.Hash;
        void Report(long bytes) { Interlocked.Exchange(ref completedBytes, bytes); progress(bytes); }
        try
        {
            if (release.Blocks == null)
            {
                await server.Download(release, file, Report, token);
                return;
            }

            var blocks = release.Blocks;
            var map = new byte[(blocks.Length + 7) / 8];
            using var output = File.OpenHandle(file, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                FileShare.Read | FileShare.Delete, FileOptions.Asynchronous | FileOptions.RandomAccess);
            long length = RandomAccess.GetLength(output);
            if (length > release.Bytes) RandomAccess.SetLength(output, length = 0);
            long done = 0;
            var pending = new List<int>();
            var buffer = new byte[Release.BlockSize];
            for (int i = 0; i < blocks.Length; i++)
            {
                int count = release.Length(i);
                long offset = (long)i * Release.BlockSize;
                if (offset + count <= length &&
                    await RandomAccess.ReadAsync(output, buffer.AsMemory(0, count), offset, token) == count &&
                    release.Matches(i, buffer.AsSpan(0, count)))
                {
                    map[i / 8] |= (byte)(1 << (i % 8));
                    done += count;
                }
                else pending.Add(i);
                token.ThrowIfCancellationRequested();
            }
            Report(done);
            shares[release.Hash] = new(release, file, new(release.Hash, map));
            await Announce();
            var order = pending.ToArray();
            Random.Shared.Shuffle(order);
            int announced = 0;
            using var origin = server.Open();
            var failed = new System.Collections.Concurrent.ConcurrentDictionary<Guid, byte>();
            var parallel = new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = 6 };
            await Parallel.ForEachAsync(order, parallel, async (index, ct) =>
            {
                var bytes = new byte[release.Length(index)];
                long offset = (long)index * Release.BlockSize;
                bool fromPeer = false;
                var snapshot = directory;
                if (Enabled && !options.ServerOnly && snapshot != null)
                {
                    var choices = snapshot.Peers.Where(peer => !failed.ContainsKey(peer.Id) &&
                        peer.Offers.Any(stock => stock.Hash == release.Hash && stock.Has(index)))
                        .OrderBy(_ => Random.Shared.Next()).Take(3);
                    foreach (var peer in choices)
                    {
                        try
                        {
                            if (IsExternal)
                            {
                                if (internet == null || !CanShare(peer.Id)) continue;
                                await internet.Read(peer.Id, release.Hash, index, bytes, ct);
                                await down.Wait(bytes.Length, ct);
                                if (CanShare(peer.Id) && release.Matches(index, bytes)) { fromPeer = true; break; }
                                throw new IOException("Ungültiger oder abgelaufener Peer-Block.");
                            }
                            if (!IPAddress.TryParse(peer.Address, out var address) || !Lan.Local(address)) continue;
                            var source = clients.GetOrAdd(peer.Id, _ =>
                                new Connection($"https://{address}:{peer.Port}", peer.Pin).Open());
                            using var request = new HttpRequestMessage(HttpMethod.Get, $"piece/{release.Hash}/{index}");
                            request.Headers.Add("X-LANlib", snapshot.Key);
                            await ReadBlock(source, request, bytes, true, ct);
                            if (release.Matches(index, bytes)) { fromPeer = true; break; }
                        }
                        catch (Exception e) when (e is IOException or HttpRequestException or OperationCanceledException)
                        {
                            ct.ThrowIfCancellationRequested();
                        }
                        failed.TryAdd(peer.Id, 0);
                    }
                }
                if (!fromPeer)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, "packages/" + release.Hash);
                    request.Headers.Range = new RangeHeaderValue(offset, offset + bytes.Length - 1);
                    await ReadBlock(origin, request, bytes, false, ct);
                    if (!release.Matches(index, bytes)) throw new InvalidDataException("Serverblock beschädigt.");
                }
                await RandomAccess.WriteAsync(output, bytes, offset, ct);
                lock (map)
                {
                    map[index / 8] |= (byte)(1 << (index % 8));
                    if (fromPeer) Interlocked.Add(ref peerBytes, bytes.Length);
                    Interlocked.Add(ref received, bytes.Length);
                    done += bytes.Length;
                    Report(done);
                }
                if (order.Length > 1 && Interlocked.Exchange(ref announced, 1) == 0) await Announce();
            });
        }
        finally { active = activeHash = null; Interlocked.Exchange(ref completedBytes, 0); }
    }

    async Task ReadBlock(HttpClient source, HttpRequestMessage request, byte[] bytes, bool peer, CancellationToken token)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
        var timeout = TimeSpan.FromSeconds(peer ? 4 : 45);
        idle.CancelAfter(timeout);
        using var response = await source.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, idle.Token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength != bytes.Length) throw new IOException("Ungültige Blockgröße.");
        using var stream = await response.Content.ReadAsStreamAsync(idle.Token);
        int position = 0;
        while (position < bytes.Length)
        {
            idle.CancelAfter(timeout);
            int read = await stream.ReadAsync(bytes.AsMemory(position, Math.Min(65536, bytes.Length - position)), idle.Token);
            if (read == 0) throw new EndOfStreamException();
            await down.Wait(read, token);
            position += read;
        }
    }
}
