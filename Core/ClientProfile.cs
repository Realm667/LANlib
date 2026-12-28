using System.Security.Cryptography;
using System.Text;

namespace LANlib;

public sealed record ClientProfile(string Suffix, string Games)
{
    public static readonly ClientProfile Current = For(AppContext.BaseDirectory, Updates.Current);

    internal static ClientProfile For(string folder, Version version)
    {
        if (!File.Exists(Path.Combine(folder, "LANlib.test"))) return new("", "games");

        // A fresh test library for every release, without deleting saves or touching custom paths.
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(folder.ToUpperInvariant()));
        return new($"-Test-{Convert.ToHexString(hash.AsSpan(0, 8))}-{version}", Path.Combine("games", version.ToString()));
    }
}
