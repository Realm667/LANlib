namespace LANlib;

// Each block owns a source only while reading. Credit it after validation and writing.
internal sealed class TransferMeter(Release release)
{
    readonly object gate = new();
    readonly Dictionary<Guid, long> bytes = [];
    readonly Dictionary<Guid, int> active = [];
    readonly string label = release.Label, hash = release.Hash;
    long existing, finished;

    public void Resume(long count) { lock (gate) existing = count; }

    public void Reading(Guid source, bool start)
    {
        lock (gate)
        {
            int count = active.GetValueOrDefault(source) + (start ? 1 : -1);
            if (count > 0) active[source] = count;
            else active.Remove(source);
        }
    }

    public void Credit(Guid source, int count)
    {
        lock (gate) bytes[source] = bytes.GetValueOrDefault(source) + count;
    }

    public void Finish() { lock (gate) finished = Environment.TickCount64; }

    public (string? Label, string? Hash, long Done, TransferSources? Sources) Snapshot()
    {
        lock (gate)
        {
            // Short transfers can finish between two refreshes. Keep the final split briefly,
            // without advertising a completed download as an active one.
            if (finished != 0 && (bytes.Count == 0 || Environment.TickCount64 - finished >= 10000)) return default;
            var peers = bytes.Keys.Union(active.Keys).Where(id => id != Guid.Empty)
                .Select(id => new PeerContribution(id, bytes.GetValueOrDefault(id), active.ContainsKey(id))).ToArray();
            var sources = new TransferSources(hash, bytes.GetValueOrDefault(Guid.Empty),
                active.ContainsKey(Guid.Empty), peers);
            return finished == 0 ? (label, hash, existing + bytes.Values.Sum(), sources)
                : (null, null, 0, sources);
        }
    }
}
