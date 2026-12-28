using LANlib;

partial class Catalog
{
    internal record VisibilityChange(bool Visible);
    readonly string visibilityFile = Path.Combine(data, "hidden-games.json");
    // Published sets are immutable. An explicitly empty file means LANcade was enabled.
    volatile HashSet<string> hiddenGames = ["lancade"];

    internal bool Visible(string id) => !hiddenGames.Contains(id);

    internal CatalogListing Listing()
    {
        var hidden = hiddenGames;
        var games = Current().Where(r => !hidden.Contains(r.Game.Id)).ToArray();
        return new(games, hidden.Select(CatalogListing.Key).ToHashSet()) { Ratings = RatingsFor(games) };
    }

    void SetVisible(Entry item, bool visible)
    {
        var id = item.Info.Game.Id;
        if (id.StartsWith("runtime-", StringComparison.Ordinal))
            throw new InvalidDataException("Windows-Komponenten bleiben verfügbar.");
        if (Visible(id) == visible) return;
        var next = new HashSet<string>(hiddenGames);
        if (visible) next.Remove(id); else next.Add(id);
        Package.Write(visibilityFile, next);
        hiddenGames = next;
        Revision = Guid.NewGuid().ToString("N");
        Log("Katalog", item.Info.Game.Title + (visible ? " im Client eingeblendet" : " im Client ausgeblendet"));
    }
}
