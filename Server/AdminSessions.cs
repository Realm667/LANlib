using LANlib;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

// Only the browser has the bearer token. Server updates keep the data directory
// and TLS identity, so a valid session can resume without storing credentials.
sealed class AdminSessions
{
    // Keep the 0.4.17 file format. Only an unexpired legacy cookie presented
    // by its owner can be upgraded to a session without a time limit.
    static readonly DateTimeOffset Permanent = DateTimeOffset.MaxValue;
    readonly string file, fingerprint;
    readonly object gate = new();
    readonly TimeProvider clock;
    readonly Dictionary<string, DateTimeOffset> refreshed = [];
    Dictionary<string, DateTimeOffset> entries;

    public AdminSessions(string data, string fingerprint, TimeProvider? clock = null)
    {
        this.fingerprint = fingerprint;
        this.clock = clock ?? TimeProvider.System;
        file = Path.Combine(data, "admin-sessions.json");
        try
        {
            entries = File.Exists(file) ? Package.Read<Dictionary<string, DateTimeOffset>>(file) : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            entries = [];
        }
    }

    string? Key(string? token) => token is { Length: 64 } && token.All(char.IsAsciiHexDigit)
        ? Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(fingerprint + ":" + token))) : null;

    public bool Valid(string? token, out bool refreshCookie)
    {
        refreshCookie = false;
        if (Key(token) is not { } key) return false;
        lock (gate)
        {
            var now = clock.GetUtcNow();
            if (!entries.TryGetValue(key, out var end) || end <= now) return false;
            if (end != Permanent) Save(null, key);
            // Browsers limit persistent cookies. Renew on first use after a
            // restart and once per day, not on every two-second status poll.
            if (!refreshed.TryGetValue(key, out var last) || now - last >= TimeSpan.FromDays(1))
            {
                refreshed[key] = now;
                refreshCookie = true;
            }
            return true;
        }
    }

    public string Login(string? previous)
    {
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var key = Key(token)!;
        lock (gate)
        {
            Save(Key(previous), key);
            refreshed[key] = clock.GetUtcNow();
        }
        return token;
    }

    public void Logout(string token)
    {
        lock (gate) Save(Key(token), null);
    }

    void Save(string? previous, string? key)
    {
        var now = clock.GetUtcNow();
        var next = entries.Where(p => p.Value > now).ToDictionary();
        if (previous != null) next.Remove(previous);
        if (key != null) next[key] = Permanent;
        // Replace the on-disk snapshot before acknowledging login or logout.
        Package.Write(file, next);
        entries = next;
        if (previous != null) refreshed.Remove(previous);
    }
}
