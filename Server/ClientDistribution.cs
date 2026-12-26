using LANlib;

// A release is self-contained. No client file is read from the writable game share.
static class ClientDistribution
{
    static Stream? Resource(string file) =>
        typeof(ClientDistribution).Assembly.GetManifestResourceStream("Distribution." + file);

    static readonly Lazy<UpdateInfo?> Included = new(() =>
    {
        using var manifest = Resource(Updates.Client + ".json");
        if (manifest == null) return null;
        var info = Updates.Read(manifest, Updates.Client);
        using var exe = Resource(Updates.Client);
        if (exe?.Length != info.Size || info.Version != Updates.Current.ToString())
            throw new InvalidDataException("Client und Server gehören nicht zum selben Release.");
        return info;
    });

    internal static bool Available => Included.Value != null;

    internal static void Map(WebApplication app)
    {
        if (!Available) return;
        app.MapGet("/updates/LANlib.exe.json", (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return Results.Json(Included.Value, Package.Json);
        });
        app.MapGet("/updates/LANlib.exe", () =>
            Results.Stream(Resource(Updates.Client)!, "application/octet-stream", Updates.Client, enableRangeProcessing: true));
    }
}
