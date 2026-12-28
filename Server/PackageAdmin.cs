using LANlib;
using System.Security.Cryptography;
using System.Windows.Media.Imaging;
using System.Xml.Linq;

partial class Catalog
{
    internal int ManagementWrites;
    const int MaxImage = 16 * 1024 * 1024;
    internal record Confirmation(string Revision, string[] Hashes, bool Confirm);

    internal void MapManagement(RouteGroupBuilder admin)
    {
        admin.MapPost("/manage/{hash}/visibility", (string hash, VisibilityChange change) =>
            Write(() => Task.FromResult<Action<Entry>>(item => SetVisible(item, change.Visible)), hash));
        admin.MapGet("/manage/{hash}", IResult (string hash) =>
        {
            var revision = Revision;
            if (!Files.TryGetValue(hash, out var item)) return Results.NotFound();
            var info = item.Info;
            return Results.Json(new
            {
                revision, hash, info.Game.Title, info.Game.Version, info.Bytes, info.Expanded, info.Details,
                versions = VersionsOf(item).Select(v => new { v.Info.Hash, file = Path.GetFileName(v.Path) })
            });
        });
        admin.MapPost("/manage/{hash}", async (string hash, HttpContext ctx) =>
        {
            if (!ctx.Request.HasFormContentType) return Results.BadRequest();
            return await Write(async () =>
            {
                var form = await ctx.Request.ReadFormAsync(ctx.RequestAborted);
                return item => SaveDetails(item, form);
            }, hash);
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(26L * MaxImage + 1048576));
        admin.MapPost("/manage/{hash}/delete", (string hash, Confirmation confirmation) =>
            Write(() => Task.FromResult<Action<Entry>>(item =>
            {
                var targets = VersionsOf(item);
                if (!confirmation.Confirm || confirmation.Revision != Revision || confirmation.Hashes == null ||
                    !targets.Select(t => t.Info.Hash).SequenceEqual(confirmation.Hashes))
                    throw new IOException();
                DeleteGame(item, targets);
            }), hash));
    }

    async Task<IResult> Write(Func<Task<Action<Entry>>> prepare, string hash)
    {
        Interlocked.Increment(ref ManagementWrites);
        try
        {
            var commit = await prepare();
            if (!Monitor.TryEnter(catalogLock, 1000))
                return Results.Text("Paketprüfung läuft. Bitte gleich erneut versuchen.", statusCode: 409);
            try
            {
                if (!Ready || !Files.TryGetValue(hash, out var item) || IsPending(item.Path))
                    return Results.Conflict();
                commit(item);
                RefreshMetadata();
                return Results.Ok();
            }
            finally { Monitor.Exit(catalogLock); }
        }
        catch (InvalidDataException ex) { return Results.Text(ex.Message, statusCode: 400); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(ex.Message);
            return Results.Text("Paket geändert oder gesperrt. Bitte Schreibrechte prüfen und erneut öffnen.", statusCode: 409);
        }
        finally { Interlocked.Decrement(ref ManagementWrites); }
    }

    static void SaveDetails(Entry entry, IFormCollection form)
    {
        string path = entry.Path;
        using var archive = File.OpenRead(path);
        if (archive.Length != entry.Info.Bytes || File.GetLastWriteTimeUtc(path) != entry.Modified)
            throw new IOException();
        var original = Sidecar.Load(path);
        var current = Sidecar.Parse(path, original);
        if (form["revision"] != current.Revision) throw new IOException();
        var xml = new XElement(original);
        string Field(string name)
        {
            if (form[name].Count != 1) throw new InvalidDataException("Unvollständige Eingabe.");
            return form[name].ToString().Trim();
        }
        if (Field("Title") == "" || !Enum.GetNames<GameStatus>().Contains(Field("Status")))
            throw new InvalidDataException("Titel und Status prüfen.");
        if (!DateOnly.TryParseExact(Field("PackageDate"), "yyyy-MM-dd", out _))
            throw new InvalidDataException("Paketdatum prüfen.");
        if (Field("YouTube") != "" && !Sidecar.IsVideo(Field("YouTube")))
            throw new InvalidDataException("Bitte einen YouTube-Link mit https:// eingeben.");
        if (Field("Year") != "" && (!int.TryParse(Field("Year"), out int year) || year is < 1000 or > 9999))
            throw new InvalidDataException("Erscheinungsjahr prüfen.");
        // Older admin pages omit this field. Only an explicitly empty value clears it.
        if (form.ContainsKey("ImportantInfo")) xml.SetElementValue("ImportantInfo", Field("ImportantInfo"));
        foreach (var name in new[] { "Title", "Description", "Status", "Genre", "PackageDate", "YouTube",
                     "PlayersMin", "PlayersMax", "Year", "Favorite", "Coop", "Pvp", "Team", "FreeForAll",
                     "GameServer", "Controller", "Internet" })
            xml.SetElementValue(name, Field(name));
        var created = new List<string>();
        try
        {
            string Picture(string key, string prefix, string? existing)
            {
                if (form.Files.GetFile(key) is { } file) return StoreImage(path, file, prefix, created);
                var value = Field(key);
                if (value == "" && prefix != "titleart") return "";
                if (value == existing && !string.IsNullOrEmpty(existing))
                {
                    Sidecar.Asset(path, existing);
                    return existing;
                }
                throw new InvalidDataException("Bitte Grafik prüfen oder ersetzen.");
            }
            xml.SetElementValue("TitleArt", Picture("TitleArt", "titleart", current.TitleArt));
            xml.SetElementValue("Logo", Picture("Logo", "logo", current.Logo));
            if (!int.TryParse(Field("Count"), out int count) || count is < 0 or > 24)
                throw new InvalidDataException("Maximal 24 Screenshots.");
            var gallery = new XElement("Screenshots");
            for (int i = 0; i < count; i++)
            {
                var key = "Shot" + i;
                var existing = current.Screenshots.FirstOrDefault(x => x == form[key].ToString());
                var image = Picture(key, "bild", existing);
                if (image == "") throw new InvalidDataException("Screenshot fehlt.");
                gallery.Add(new XElement("Image", image));
            }
            xml.Element("Screenshots")?.Remove();
            xml.Add(gallery);
            var parsed = Sidecar.Parse(path, xml);
            if (parsed.PlayersMin > parsed.PlayersMax) throw new InvalidDataException("Spielerzahl prüfen.");
            if (!XNode.DeepEquals(original, Sidecar.Load(path))) throw new IOException();
            Sidecar.Save(path, xml);
        }
        catch
        {
            foreach (var file in created) File.Delete(file);
            throw;
        }
    }

    static string StoreImage(string path, IFormFile upload, string role, List<string> created)
    {
        if (upload.Length is <= 0 or > MaxImage) throw new InvalidDataException("Pro Bild sind bis zu 16 MiB erlaubt.");
        using var input = upload.OpenReadStream();
        var bytes = new byte[upload.Length];
        input.ReadExactly(bytes);
        string extension;
        try
        {
            using var image = new MemoryStream(bytes);
            var decoder = BitmapDecoder.Create(image, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None);
            extension = decoder switch { PngBitmapDecoder => ".png", JpegBitmapDecoder => ".jpg", _ => throw new FormatException() };
            var frame = decoder.Frames[0];
            if ((long)frame.PixelWidth * frame.PixelHeight > 50000000) throw new FormatException();
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException or ArgumentException or IOException)
        {
            throw new InvalidDataException("PNG oder JPEG mit maximal 50 Megapixeln auswählen.");
        }
        var name = role + "." + Convert.ToHexString(SHA256.HashData(bytes)) + extension;
        var folder = Sidecar.Folder(path);
        if (File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint)) throw new IOException();
        var target = Path.Combine(folder, name);
        if (File.Exists(target))
        {
            if (!File.ReadAllBytes(Sidecar.Asset(path, name)).AsSpan().SequenceEqual(bytes)) throw new IOException();
            return name;
        }
        using var stream = new FileStream(target, FileMode.CreateNew);
        created.Add(target);
        stream.Write(bytes);
        return name;
    }
}
