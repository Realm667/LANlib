using System.Net;
using System.Net.NetworkInformation;
using System.Diagnostics;

namespace LANlib;

public record Sharing(bool Enabled = true, bool ServerOnly = false, int Download = 0, int Upload = 0,
    bool ReducePlaying = true, bool Background = true);
public record Policy(bool Enabled = true, int ServerLimit = 0);
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<PeerState>))]
public enum PeerState
{
    Unknown, Disabled, ServerDisabled, ServerOnly, Paused, Checking, LocalOnly,
    NoPeer, Unconfirmed, Unreachable, Reachable, Unavailable
}
public record Stock(string Hash, byte[]? Map = null)
{
    public bool Has(int index) => Map == null || (index / 8 < Map.Length && (Map[index / 8] & (1 << (index % 8))) != 0);
}
// Fixed-size BGRA thumbnail. Once acknowledged, only the ID travels with heartbeats.
public record PlayerAvatar(Guid Id, byte[]? Pixels)
{
    public const int Side = 64;
    public const int Stride = Side * 4;
    public const int ByteCount = Stride * Side;
}
public record PeerContribution(Guid Id, long Bytes, bool Active);
public record TransferSources(string Hash, long ServerBytes, bool ServerActive, PeerContribution[] Peers);
public record Presence(Guid Id, string Name, int Port, string Pin, Stock[] Offers, string? Active,
    long Down, long Up, long Received, string Status,
    string[]? Installed = null, string[]? Ready = null, string? RealName = null, string? Computer = null,
    string? PlayerColor = null, PlayerAvatar? Avatar = null,
    string? ClientVersion = null, string? UpdateVersion = null, string[]? Outdated = null,
    string? ActiveHash = null, long CompletedBytes = 0, bool Rtc = false,
    // Display only. Older LAN clients do not report the profile state.
    bool? LandashSignedIn = null, PeerState? PeerStatus = null, bool ServerOnly = false, TransferSources? Sources = null);
public record Source(Guid Id, string Address, int Port, string Pin, Stock[] Offers);
public record DirectoryReply(bool Enabled, Source[] Peers, string Key,
    Guid? AvatarId = null, string? CatalogRevision = null, Guid? RtcProbe = null, bool RtcInitiator = false);
public record ClientInfo(Guid Id, string Name, string Address, string[] Games, string? Activity,
    long Down, long Up, string Status, string[]? Installed = null, string[]? Ready = null, string[]? Complete = null,
    string? ClientVersion = null, string? UpdateVersion = null, string[]? Outdated = null,
    string? ActiveHash = null, long CompletedBytes = 0, bool External = false, bool? LandashSignedIn = null,
    PeerState PeerStatus = PeerState.Unknown, bool ServerOnly = false, TransferSources? Sources = null)
{
    // Only the local server window needs these fields. The public status endpoint omits them.
    [System.Text.Json.Serialization.JsonIgnore] public string? RealName { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public string? Computer { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public string? PlayerColor { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public PlayerAvatar? Avatar { get; init; }
}
public record Snapshot(Policy Policy, long Saved, ClientInfo[] Clients)
{
    public string Summary(string hash) =>
        $"{Clients.Count(c => c.Installed?.Contains(hash) == true)} installiert · " +
        $"{Clients.Count(c => c.Complete?.Contains(hash) == true)} Archive · " +
        $"{Clients.Count(c => c.Ready?.Contains(hash) == true)}/{Clients.Length} bereit";
}

public static class Lan
{
    public static bool Private(IPAddress? ip)
    {
        if (ip == null) return false;
        if (IPAddress.IsLoopback(ip)) return true;
        return ip.GetAddressBytes() is [10, _, _, _] or [192, 168, _, _] or [172, >= 16 and <= 31, _, _] or [169, 254, _, _];
    }

    public static bool Local(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return true;
        if (!Private(ip)) return false;
        return NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Any(local => local.Address.AddressFamily == ip.AddressFamily &&
                new System.Net.IPNetwork(NetworkAddress(local), local.PrefixLength).Contains(ip));
    }

    static IPAddress NetworkAddress(UnicastIPAddressInformation local)
    {
        var address = local.Address.GetAddressBytes();
        var mask = local.IPv4Mask.GetAddressBytes();
        for (int i = 0; i < address.Length; i++) address[i] &= mask[i];
        return new IPAddress(address);
    }
}

// One clock shared by all parallel streams for a given limit.
public sealed class RateGate
{
    readonly object sync = new();
    double next;
    public volatile int Limit;

    public async ValueTask Wait(int count, CancellationToken token)
    {
        int limit = Limit;
        if (limit <= 0) return;
        double delay;
        lock (sync)
        {
            double now = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
            next = Math.Max(next, now) + count / (limit * 1048576d);
            delay = next - now;
        }
        if (delay >= .002) await Task.Delay(TimeSpan.FromSeconds(delay), token);
    }
}
