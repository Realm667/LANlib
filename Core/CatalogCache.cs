namespace LANlib;

public sealed record PlayerRating(string Nickname, int Stars)
{
    public static bool Invalid(PlayerRating? vote) => vote == null || vote.Stars is < 1 or > 5 ||
        string.IsNullOrWhiteSpace(vote.Nickname) || vote.Nickname.Length > 64 || vote.Nickname.Any(char.IsControl);
}
public sealed record RatingVote(int Stars, string? Ticket = null);

public sealed record CatalogListing(Release[] Games, HashSet<string> Hidden)
{
    public Dictionary<string, PlayerRating[]> Ratings { get; init; } = [];
    // Let clients match existing local copies without listing hidden package names.
    public static string Key(string id) => Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(id)));
}

// A first connection establishes the baseline. A refresh or a restart is not
// an acknowledgement of new titles, and viewing a title never clears an upgrade.
public sealed record CatalogCache(Release[] Games, HashSet<string> Unread, HashSet<string> Changed)
{
    public Dictionary<string, PlayerRating[]> Ratings { get; init; } = [];
    public HashSet<string> Hidden { get; init; } = [];
    public bool Visible(string id) => Hidden.Count == 0 || !Hidden.Contains(CatalogListing.Key(id));

    public static CatalogCache Refresh(CatalogCache? previous, Release[] games)
    {
        var unread = new HashSet<string>();
        var changed = new HashSet<string>();
        if (previous != null)
        {
            foreach (var item in games)
            {
                var id = item.Game.Id;
                if (id.StartsWith("runtime-", StringComparison.Ordinal)) continue;
                var before = previous.Games.FirstOrDefault(g => g.Game.Id == id);
                if (before == null || previous.Unread.Contains(id)) unread.Add(id);
                else if (previous.Changed.Contains(id) || Newer(item, before)) changed.Add(id);
            }
        }
        return new(games, unread, changed);
    }

    public bool Open(string id) => Unread.Remove(id) | Changed.Remove(id);

    public static bool Newer(Release candidate, Release local) => candidate.Game.Id == local.Game.Id &&
        Version.Parse(candidate.Game.Version) > Version.Parse(local.Game.Version);

    public static void CheckLaunch(Installed app, Installed? current, IEnumerable<Release> available)
    {
        if (current?.Slot != app.Slot || available.Any(r => Newer(r, app.Release)))
            throw new InvalidOperationException("Bitte die aktuelle Spielversion in der Bibliothek auswählen und vor dem Start aktualisieren.");
    }
}
