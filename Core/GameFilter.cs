namespace LANlib;

public record GameFilter(int? Players = null, bool Group = false, string? Genre = null,
    int? FirstYear = null, int? LastYear = null, decimal? MinGB = null, decimal? MaxGB = null,
    int Mode = 0, int Teams = 0, int Storage = 0, bool? Server = null, bool? Controller = null, bool? Internet = null)
{
    public static IEnumerable<string> Genres(Release r) =>
        (r.Details?.Genre ?? "").Split([',', ';', '/'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public bool Matches(Release r, bool installed, bool preloaded, int? connected)
    {
        var d = r.Details;
        int? count = Group ? connected : Players;
        if (Group && count == null) return false;
        if (count != null && !(d?.PlayersMin <= count && count <= d.PlayersMax)) return false;
        if (Genre != null && !Genres(r).Contains(Genre, StringComparer.CurrentCultureIgnoreCase)) return false;
        if (FirstYear != null && !(d?.Year >= FirstYear) || LastYear != null && !(d?.Year <= LastYear)) return false;
        decimal size = r.Expanded / 1073741824m;
        if (size < MinGB || size > MaxGB) return false;
        if (Mode == 1 && d?.Coop != true || Mode == 2 && d?.Pvp != true) return false;
        if (Teams == 1 && d?.Team != true || Teams == 2 && d?.FreeForAll != true) return false;
        if (Storage == 1 && !installed || Storage == 2 && !preloaded || Storage == 3 && (installed || preloaded)) return false;
        return (Server == null || d?.GameServer == Server) && (Controller == null || d?.Controller == Controller)
            && (Internet == null || d?.Internet == Internet);
    }
}
