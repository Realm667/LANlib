namespace LANlib;

internal static class ClientCatalog
{
    internal static bool IsGame(string id) => !id.StartsWith("runtime-", StringComparison.Ordinal);

    internal static IEnumerable<Release> PlayerGames(IEnumerable<Release> installed, IEnumerable<Release> catalog,
        IEnumerable<Release> archived) =>
        installed.Concat(catalog).Concat(archived).Where(r => IsGame(r.Game.Id))
            .DistinctBy(r => r.Game.Id).OrderBy(r => r.Game.Title);

    internal static List<Release> ByRating(IEnumerable<Release> games, CatalogCache? cache, bool descending) =>
        games.Select(game => (game, score: cache?.Ratings.GetValueOrDefault(game.Game.Id) is { Length: > 0 } votes
                ? votes.Average(v => v.Stars) : (double?)null))
            .OrderBy(item => item.score == null)
            .ThenBy(item => descending ? -item.score : item.score)
            .ThenBy(item => item.game.Game.Title, StringComparer.CurrentCultureIgnoreCase)
            .Select(item => item.game).ToList();

    internal static CatalogCache Refresh(CatalogCache? previous, CatalogListing listing) =>
        CatalogCache.Refresh(previous, listing.Games) with { Hidden = listing.Hidden, Ratings = listing.Ratings };

    internal static Dictionary<string, Installed> InstalledGames(Library library, CatalogCache? cache) =>
        library.List().Where(pair => cache?.Visible(pair.Key) != false).ToDictionary();
}
