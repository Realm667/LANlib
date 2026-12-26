using LANlib;
using System.Net;
using System.Security.Cryptography;
using System.IO;

sealed class NetworkHub
{
    record Member(Presence Info, string Address, DateTime Seen, Preparation? Pending);
    readonly Dictionary<Guid, Member> members = [];
    readonly string config;
    readonly string key = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    readonly object sync = new();
    readonly Catalog catalog;
    long saved;
    Policy policy;
    Poll? poll;
    Poll? CurrentPoll() => poll is { Winner: null } p ? p with
    {
        Votes = p.Hashes.Select(h => members.Values.Count(m => m.Info.Vote is { } v && v.Round == p.Id && v.Hash == h)).ToArray()
    } : poll;

    public bool Round(RoundCommand command)
    {
        lock (sync)
        {
            Expire();
            if (poll?.Id != command.Round) return false;
            var hashes = command.Hashes?.Distinct().ToArray() ?? [];
            var current = CurrentPoll();
            bool Listed(string hash) => catalog.Current().Any(r => r.Hash == hash);
            switch (command.Action)
            {
                case "open" when poll == null && hashes.Length is >= 1 and <= 32 && hashes.All(Listed):
                    poll = new(Guid.NewGuid(), hashes, new int[hashes.Length], hashes.Length == 1 ? hashes[0] : null);
                    return true;
                case "close" when current is { Winner: null }:
                    int max = current.Votes.Max();
                    var winners = current.Hashes.Where((_, i) => current.Votes[i] == max).ToArray();
                    var chosen = winners.Length == 1 ? winners[0] : hashes.Length == 1 ? hashes[0] : null;
                    if (chosen == null || !winners.Contains(chosen) || !Listed(chosen)) return false;
                    poll = current with { Winner = chosen };
                    return true;
                case "start" when current is { Winner: { } hash, Started: false } && Listed(hash):
                    poll = current with { Started = true };
                    return true;
                case "end":
                    poll = null;
                    return true;
                default: return false;
            }
        }
    }
    public RateGate Rate { get; } = new();

    public NetworkHub(string data, Catalog catalog)
    {
        this.catalog = catalog;
        config = Path.Combine(data, "network.json");
        policy = File.Exists(config) ? Package.Read<Policy>(config) : new();
        Rate.Limit = policy.ServerLimit;
    }

    void Expire()
    {
        foreach (var id in members.Where(p => p.Value.Seen < DateTime.UtcNow.AddSeconds(-15)).Select(p => p.Key).ToList())
            members.Remove(id);
        var files = catalog.Files;
        if (poll?.Hashes.Any(hash => !files.ContainsKey(hash)) == true) poll = null;
        foreach (var (id, member) in members)
            if (member.Pending?.Hashes.Any(hash => !files.ContainsKey(hash)) == true)
                members[id] = member with { Pending = null };
    }

    public bool Change(Policy value)
    {
        if (value.ServerLimit is < 0 or > 10000) return false;
        lock (sync)
        {
            Package.Write(config, value);
            policy = value;
            Rate.Limit = value.ServerLimit;
            return true;
        }
    }

    public bool Prepare(Assignment request)
    {
        lock (sync)
        {
            Expire();
            if (request.Hashes is not { Length: > 0 } || request.Clients is not { Length: > 0 } ||
                request.Hashes.Any(hash => hash == null || !catalog.Files.ContainsKey(hash)) ||
                request.Clients.Any(id => !members.TryGetValue(id, out var member) ||
                    !member.Info.CanPrepare || member.Pending != null)) return false;
            var job = new Preparation(Guid.NewGuid(), request.Hashes.Distinct().ToArray());
            foreach (var id in request.Clients) members[id] = members[id] with { Pending = job };
            return true;
        }
    }

    public IResult Register(Presence info, IPAddress? remote)
    {
        if (!Lan.Private(remote) || info.Port is < 0 or > 65535 ||
            info.Name is not { Length: > 0 and <= 80 } || info.Pin is not { Length: 0 or 64 } ||
            info.Offers == null || info.Offers.Any(x => x?.Hash == null) ||
            info.Received < 0 || info.Received > 1L << 52) return Results.BadRequest();
        string address = remote!.ToString();
        static string? DisplayName(string? value) =>
            !string.IsNullOrWhiteSpace(value) && value.Length <= 128 && !value.Any(char.IsControl) ? value.Trim() : null;
        var color = info.PlayerColor is { Length: 7 } hex && hex[0] == '#' && hex.AsSpan(1).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0
            ? hex : null;
        lock (sync)
        {
            Expire();
            if (members.Count >= 512 && !members.ContainsKey(info.Id)) return Results.StatusCode(429);
            members.TryGetValue(info.Id, out var previous);
            PlayerAvatar? avatar = null;
            if (info.Avatar is { } incoming && incoming.Id != Guid.Empty)
            {
                if (previous?.Info.Avatar is { } cached && cached.Id == incoming.Id) avatar = cached;
                else if (incoming.Pixels?.Length == PlayerAvatar.ByteCount) avatar = incoming;
            }
            info = info with { RealName = DisplayName(info.RealName), Computer = DisplayName(info.Computer),
                PlayerColor = color, Avatar = avatar };
            var pending = previous?.Pending;
            if (pending?.Job == info.Accepted) pending = null;
            var offers = info.Offers.Where(x => catalog.Files.ContainsKey(x.Hash)).ToArray();
            saved += Math.Max(0, info.Received - (previous?.Info.Received ?? info.Received));
            members[info.Id] = new(info with { Offers = offers }, address, DateTime.UtcNow, pending);
            Source[] peers = policy.Enabled ? members.Values
                .Where(m => m.Info.Id != info.Id && m.Info.Port > 0 && m.Info.Offers.Length > 0 &&
                    IPAddress.IsLoopback(IPAddress.Parse(m.Address)) == IPAddress.IsLoopback(remote))
                .Select(m => new Source(m.Info.Id, m.Address, m.Info.Port, m.Info.Pin, m.Info.Offers)).ToArray() : [];
            return Results.Json(new DirectoryReply(policy.Enabled, peers, key, pending, members.Count, CurrentPoll(), avatar?.Id));
        }
    }

    public Snapshot Status()
    {
        lock (sync)
        {
            Expire();
            return new(policy, saved, members.Values.Select(m =>
            {
                var info = m.Info;
                var games = info.Offers.Select(offer => (catalog.Files.GetValueOrDefault(offer.Hash)?.Info.Label ?? "") +
                    (offer.Map == null ? "" : " (teilweise)")).ToArray();
                return new ClientInfo(info.Id, info.Name, m.Address, games, info.Active, info.Down, info.Up,
                    info.CanPrepare && m.Pending == null, m.Pending != null ? "Auftrag gesendet" : info.Status,
                    info.Installed, info.Ready, info.Offers.Where(o => o.Map == null).Select(o => o.Hash).ToArray())
                    { RealName = info.RealName, Computer = info.Computer, PlayerColor = info.PlayerColor, Avatar = info.Avatar };
            }).ToArray(), CurrentPoll());
        }
    }
}

sealed class LimitedArchive(string path, RateGate gate) : FileStream(path, FileMode.Open, FileAccess.Read,
    FileShare.Read | FileShare.Delete, 65536, FileOptions.Asynchronous)
{
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
    {
        int count = await base.ReadAsync(buffer, token);
        await gate.Wait(count, token);
        return count;
    }

}
