namespace LANlib;

internal static class ClientCatalog
{
    internal static CatalogCache Refresh(CatalogCache? previous, CatalogListing listing) =>
        CatalogCache.Refresh(previous, listing.Games) with { Hidden = listing.Hidden, Ratings = listing.Ratings };

    internal static Dictionary<string, Installed> InstalledGames(Library library, CatalogCache? cache) =>
        library.List().Where(pair => cache?.Visible(pair.Key) != false).ToDictionary();
}
