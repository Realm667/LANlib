using LANlib;
using System.Net;
using System.Security.Cryptography;
using System.IO;

sealed class NetworkHub
{
    record Member(Presence Info, string Address, DateTime Seen, bool External);
    readonly Dictionary<Guid, Member> members = [];
    readonly string key = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    readonly object sync = new();
    readonly Catalog catalog;
    long saved;
    Policy policy;
    public int Transfers;
    public bool Busy => catalog.Importing || Volatile.Read(ref Transfers) > 0 ||
        Volatile.Read(ref catalog.ManagementWrites) > 0 || Status().Clients.Any(c => c.Activity != null);
    public RateGate Rate { get; } = new();

    public NetworkHub(Catalog catalog)
    {
        this.catalog = catalog;
        policy = catalog.Settings.Current.Network;
        Rate.Limit = policy.ServerLimit;
    }

    void Expire()
    {
        foreach (var id in members.Where(p => p.Value.Seen < DateTime.UtcNow.AddSeconds(-15)).Select(p => p.Key).ToList())
        {
            catalog.Log("Verbindung", members[id].Info.Name + " getrennt");
            members.Remove(id);
        }
    }

    public bool Change(Policy value)
    {
        if (value.ServerLimit is < 0 or > 10000) return false;
        lock (sync)
        {
            catalog.Settings.Change(options => options with { Network = value });
            policy = value;
            Rate.Limit = value.ServerLimit;
            return true;
        }
    }

    static Version? ClientVersion(string? text) =>
        text is { Length: >= 5 and <= 32 } && Version.TryParse(text, out var version) &&
        version.Build >= 0 && version.Revision < 0 && version.ToString() == text ? version : null;

    // Display data only. Client reports never supply names, addresses or routing targets.
    TransferSources? Sources(Presence info, bool external)
    {
        if (info.Sources is not { Hash.Length: 64, Peers.Length: <= 512 } report ||
            !catalog.Files.TryGetValue(report.Hash, out var item)) return null;
        bool live = info.ActiveHash != null;
        if (live && info.ActiveHash != report.Hash || !live && (info.Active != null || report.ServerActive)) return null;
        long remaining = live ? info.CompletedBytes : item.Info.Bytes;
        if (remaining < 0 || remaining > item.Info.Bytes || report.ServerBytes < 0 || report.ServerBytes > remaining) return null;
        remaining -= report.ServerBytes;
        var ids = new HashSet<Guid>();
        foreach (var peer in report.Peers)
        {
            if (peer == null || peer.Id == Guid.Empty || peer.Id == info.Id || !ids.Add(peer.Id) ||
                peer.Bytes < 0 || peer.Bytes > remaining || (!live && peer.Active) ||
                members.TryGetValue(peer.Id, out var source) && source.External != external) return null;
            remaining -= peer.Bytes;
        }
        return report;
    }

    public IResult Register(Presence info, IPAddress? remote, bool external = false)
    {
        if (remote == null || !external && !Lan.Private(remote) || info.Id == Guid.Empty || info.Port is < 0 or > 65535 ||
            info.Name is not { Length: > 0 and <= 80 } || info.Pin is not { Length: 0 or 64 } ||
            info.Offers == null || info.Offers.Any(x => x?.Hash == null) ||
            info.Received < 0 || info.Received > 1L << 52) return Results.BadRequest();
        string address = remote!.ToString();
        static string? DisplayName(string? value) =>
            !string.IsNullOrWhiteSpace(value) && value.Length <= 128 && !value.Any(char.IsControl) ? value.Trim() : null;
        var color = info.PlayerColor is { Length: 7 } hex && hex[0] == '#' && hex.AsSpan(1).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0
            ? hex : null;
        // Client releases and their bundled LAN server have the same version.
        // A PC can also have learned about a newer release directly from GitHub.
        var running = ClientVersion(info.ClientVersion);
        var pending = ClientVersion(info.UpdateVersion);
        var target = pending > Updates.Current ? pending : Updates.Current;
        lock (sync)
        {
            Expire();
            if (members.Count >= 512 && !members.ContainsKey(info.Id)) return Results.StatusCode(429);
            members.TryGetValue(info.Id, out var previous);
            if (previous != null && previous.External != external) return Results.Conflict();
            PlayerAvatar? avatar = null;
            if (info.Avatar is { } incoming && incoming.Id != Guid.Empty)
            {
                if (previous?.Info.Avatar is { } cached && cached.Id == incoming.Id) avatar = cached;
                else if (incoming.Pixels?.Length == PlayerAvatar.ByteCount) avatar = incoming;
            }
            info = info with { RealName = DisplayName(info.RealName), Computer = DisplayName(info.Computer),
                PlayerColor = color, Avatar = avatar, ClientVersion = running?.ToString(), Sources = Sources(info, external),
                UpdateVersion = running != null && target > running ? target.ToString() : null };
            var offers = info.Offers.Where(x => catalog.Files.TryGetValue(x.Hash, out var entry) &&
                catalog.Visible(entry.Info.Game.Id)).ToArray();
            saved += Math.Max(0, info.Received - (previous?.Info.Received ?? info.Received));
            if (previous == null) catalog.Log("Verbindung", info.Name + " verbunden");
            if (info.Active != null && previous?.Info.Active != info.Active)
                catalog.Log("Download", info.Name + " · " + info.Active);
            foreach (var offer in offers.Where(o => o.Map == null))
                if (previous != null && !previous.Info.Offers.Any(o => o.Hash == offer.Hash && o.Map == null))
                    catalog.Log("Download", info.Name + " · Paket lokal verfügbar · " + catalog.Files.GetValueOrDefault(offer.Hash)?.Info.Label);
            if (info.Status != previous?.Info.Status && info.Status?.Contains("Fehler") == true)
                catalog.Log("Fehler", info.Name + " · " + info.Status);
            members[info.Id] = new(info with { Offers = offers }, address, DateTime.UtcNow, external);
            if (external)
            {
                var rtc = policy.Enabled && info.Rtc ? members.Values.Where(m => m.External && m.Info.Rtc &&
                    m.Info.Id != info.Id && m.Seen > DateTime.UtcNow.AddSeconds(-8))
                    .Select(m => new Source(m.Info.Id, "", 0, "", m.Info.Offers)).ToArray() : [];
                var (partner, initiate) = ProbePartner(info, rtc);
                return Results.Json(new DirectoryReply(policy.Enabled, rtc, "", avatar?.Id, catalog.Revision, partner, initiate));
            }
            Source[] peers = policy.Enabled ? members.Values
                .Where(m => !m.External && m.Info.Id != info.Id && m.Info.Port > 0 && m.Info.Offers.Length > 0 &&
                    IPAddress.IsLoopback(IPAddress.Parse(m.Address)) == IPAddress.IsLoopback(remote))
                .Select(m => new Source(m.Info.Id, m.Address, m.Info.Port, m.Info.Pin, m.Info.Offers)).ToArray() : [];
            return Results.Json(new DirectoryReply(policy.Enabled, peers, key, avatar?.Id, catalog.Revision));
        }
    }

    // Pair compatible clients for a single data channel per pair, even without any shared packages.
    // A final unpaired client initiates one additional link to the first client.
    (Guid? Target, bool Initiate) ProbePartner(Presence info, Source[] peers)
    {
        if (peers.Length == 0 || info.PeerStatus is null or PeerState.Unavailable) return (null, false);
        var ids = peers.Where(p => members[p.Id].Info.PeerStatus is not (null or PeerState.Unavailable))
            .Select(p => p.Id).Append(info.Id).Order().ToArray();
        if (ids.Length < 2) return (null, false);
        int index = Array.IndexOf(ids, info.Id);
        if (index % 2 == 1) return (ids[index - 1], false);
        return (ids[(index + 1) % ids.Length], true);
    }

    PeerState PeerStatus(Member member, int rtcCount, DateTime cutoff)
    {
        var info = member.Info;
        if (!policy.Enabled) return PeerState.ServerDisabled;
        if (info.PeerStatus is not { } state || !Enum.IsDefined(state)) return PeerState.Unknown;
        if (state is PeerState.Disabled or PeerState.Paused or PeerState.Unavailable) return state;
        if (member.Seen < cutoff) return PeerState.Unconfirmed;
        if (member.External)
        {
            if (info.ServerOnly) return PeerState.ServerOnly;
            if (!info.Rtc || state == PeerState.LocalOnly) return PeerState.Unconfirmed;
            if (rtcCount < 2) return PeerState.NoPeer;
        }
        else if (info.Port == 0 || info.Pin.Length != 64) return PeerState.Unavailable;
        return state;
    }

    // Only the calling LAN client's registered listener. Never take a destination from the request.
    public async Task<IResult> CheckPeer(Guid id, ConnectionInfo connection, CancellationToken token)
    {
        var remote = connection.RemoteIpAddress;
        if (remote == null || !Lan.Local(remote)) return Results.BadRequest();
        string pin;
        int port;
        lock (sync)
        {
            Expire();
            if (!policy.Enabled || !members.TryGetValue(id, out var member) || member.External ||
                member.Address != remote.ToString() || member.Info.Pin.Length != 64) return Results.BadRequest();
            port = member.Info.Port;
            pin = member.Info.Pin;
        }
        if (IPAddress.IsLoopback(remote) || remote.Equals(connection.LocalIpAddress) ||
            System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().Any(n =>
                n.GetIPProperties().UnicastAddresses.Any(a => a.Address.Equals(remote)))) return Results.Conflict();
        if (port != PeerSession.LanPort) return Results.BadRequest();
        return await PeerSession.VerifyListener(remote, PeerSession.LanPort, id, pin, key, token)
            ? Results.NoContent() : Results.StatusCode(StatusCodes.Status502BadGateway);
    }

    public bool CanSignal(Guid sender, Guid target)
    {
        lock (sync)
        {
            bool Active(Guid id) => members.TryGetValue(id, out var member) && member.External &&
                member.Info.Rtc && member.Seen > DateTime.UtcNow.AddSeconds(-8);
            return policy.Enabled && sender != target && Active(sender) && Active(target);
        }
    }

    public void Disconnect(Guid id)
    {
        lock (sync)
        {
            if (members.TryGetValue(id, out var member) && member.External) members.Remove(id);
        }
    }

    public Snapshot Status()
    {
        lock (sync)
        {
            Expire();
            var cutoff = DateTime.UtcNow.AddSeconds(-8);
            int rtcCount = members.Values.Count(m => m.External && m.Info.Rtc && m.Seen >= cutoff);
            return new(policy, saved, members.Values.Select(m =>
            {
                var info = m.Info;
                var games = info.Offers.Select(offer => (catalog.Files.GetValueOrDefault(offer.Hash)?.Info.Label ?? "") +
                    (offer.Map == null ? "" : " (teilweise)")).ToArray();
                return new ClientInfo(info.Id, info.Name, m.Address, games, info.Active, info.Down, info.Up,
                    info.Status,
                    info.Installed, info.Ready, info.Offers.Where(o => o.Map == null).Select(o => o.Hash).ToArray(),
                    info.ClientVersion, info.UpdateVersion, info.Outdated, info.ActiveHash, info.CompletedBytes, m.External,
                    m.External ? true : info.LandashSignedIn, PeerStatus(m, rtcCount, cutoff), info.ServerOnly, info.Sources)
                    { RealName = info.RealName, Computer = info.Computer, PlayerColor = info.PlayerColor, Avatar = info.Avatar };
            }).ToArray());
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
