using LANlib;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

// Only the browser has the bearer token. Server updates keep the data directory
// and TLS identity, so a valid session can resume without storing credentials.
sealed class AdminSessions
{
    static readonly TimeSpan Lifetime = TimeSpan.FromHours(4);
    readonly string file, fingerprint;
    readonly object gate = new();
    readonly TimeProvider clock;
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

    public bool Valid(string? token)
    {
        if (Key(token) is not { } key) return false;
        lock (gate)
        {
            var now = clock.GetUtcNow();
            return entries.TryGetValue(key, out var end) && end > now && end <= now + Lifetime;
        }
    }

    public (string Token, DateTimeOffset Expires) Login(string? previous)
    {
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var expires = clock.GetUtcNow() + Lifetime;
        Change(previous, token, expires);
        return (token, expires);
    }

    public void Logout(string token) => Change(token, null, default);

    void Change(string? previous, string? token, DateTimeOffset expires)
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            var next = entries.Where(p => p.Value > now && p.Value <= now + Lifetime).ToDictionary();
            if (Key(previous) is { } old) next.Remove(old);
            if (Key(token) is { } key) next.Add(key, expires);
            // Replace the on-disk snapshot before acknowledging login or logout.
            Package.Write(file, next);
            entries = next;
        }
    }
}
