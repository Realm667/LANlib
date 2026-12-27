using System.Xml.Linq;
using System.Globalization;

namespace LANlib;

[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<GameStatus>))]
public enum GameStatus { Offen, Funktioniert, Defekt }

public static class GameStatusExtensions
{
    public static string ColorHex(this GameStatus status) => status switch
    {
        GameStatus.Funktioniert => "#68E698",
        GameStatus.Defekt => "#FF747D",
        _ => "#B9BBC6"
    };
}

public record GameDetails(string Description, int? PlayersMin, int? PlayersMax, string Date, bool Favorite,
    string TitleArt, string[] Screenshots, string Video, int? Year, string Genre, string Revision,
    bool? Coop = null, bool? Pvp = null, bool? Team = null, bool? FreeForAll = null,
    bool? GameServer = null, bool? Controller = null, bool? Internet = null, string? Title = null,
    GameStatus Status = GameStatus.Offen, string? Logo = null, string? Website = null, string? VideoTitle = null,
    string? ImportantInfo = null);

public static class Sidecar
{
    static readonly string[] imageExtensions = [".jpg", ".png", ".jpeg"];
    public static string Folder(string file) => Path.ChangeExtension(file, null);
    public static string Xml(string file) => Path.Combine(Folder(file), "metadata.xml");
    public static GameStatus ReadStatus(XElement xml) => xml.Element("Status")?.Value.Trim() switch
    {
        nameof(GameStatus.Funktioniert) => GameStatus.Funktioniert,
        nameof(GameStatus.Defekt) => GameStatus.Defekt,
        _ => GameStatus.Offen
    };

    public static bool ImageName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name == Path.GetFileName(name) &&
        name.IndexOfAny(Path.GetInvalidFileNameChars()) == -1 &&
        Path.GetExtension(name).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg";

    public static string Asset(string file, string name)
    {
        if (!ImageName(name)) throw new InvalidDataException("Bildname prüfen.");
        var path = Path.Combine(Folder(file), name);
        var image = new FileInfo(path);
        if (!image.Exists || image.Length > 16 * 1024 * 1024 ||
            image.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            File.GetAttributes(Folder(file)).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("Bild fehlt oder überschreitet 16 MiB.");
        return path;
    }

    static bool IsArtwork(string? name, string role) => name is not null && ImageName(name) &&
        name.StartsWith(role + ".", StringComparison.OrdinalIgnoreCase);

    public static bool IsTitleArt(string? name) => IsArtwork(name, "titleart");
    public static bool IsLogo(string? name) => IsArtwork(name, "logo");

    static string ArtworkName(string file, XElement xml, string field, string role)
    {
        var element = xml.Element(field);
        string name = element?.Value.Trim() ?? "";
        if (name.Length > 0 && !ImageName(name)) throw new InvalidDataException("Bildname prüfen.");
        if (IsArtwork(name, role) && File.Exists(Path.Combine(Folder(file), name))) return name;
        if (role == "logo" && element != null && name.Length == 0) return "";
        return imageExtensions.Select(extension => role + extension)
            .FirstOrDefault(candidate => File.Exists(Path.Combine(Folder(file), candidate))) ?? "";
    }

    public static string TitleArtName(string file, XElement xml) => ArtworkName(file, xml, "TitleArt", "titleart");
    public static string LogoName(string file, XElement xml) => ArtworkName(file, xml, "Logo", "logo");

    public static void Create(string file, Release item, string? source = null)
    {
        string dir = Folder(file);
        Directory.CreateDirectory(dir);
        if (File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("Metadatenordner ist eine Verknüpfung.");
        if (File.Exists(Xml(file))) return;
        string cover = TitleArtName(file, new XElement("LANlib"));
        if (cover.Length == 0) cover = "titleart" + (item.Game.Cover == null ? ".png" : Path.GetExtension(item.Game.Cover));
        if (!ImageName(cover)) cover = "titleart.png";
        string art = Path.Combine(dir, cover);
        if (!File.Exists(art))
        {
            string staging = art + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var output = new FileStream(staging, FileMode.CreateNew))
            {
                if (item.Picture != null) output.Write(Convert.FromBase64String(item.Picture));
                else
                {
                    using var fallback = typeof(Sidecar).Assembly.GetManifestResourceStream("Default.png")!;
                    fallback.CopyTo(output);
                }
            }
            File.Move(staging, art);
        }
        var shots = new List<string>();
        if (source != null && Directory.Exists(Path.Combine(source, "screenshots")))
        {
            foreach (var image in Directory.GetFiles(Path.Combine(source, "screenshots")).Order().Take(24))
            {
                var name = Path.GetFileName(image);
                if (!ImageName(name) || name.Equals(cover, StringComparison.OrdinalIgnoreCase)) continue;
                string target = Path.Combine(dir, name);
                if (!File.Exists(target)) File.Copy(image, target);
                shots.Add(name);
            }
        }
        var xml = new XElement("LANlib", new XElement("Title", item.Game.Title),
            new XElement("Version", item.Game.Version), new XElement("ArchiveBytes", item.Bytes),
            new XElement("ExpandedBytes", item.Expanded), new XElement("Description", item.Game.Notes),
            new XElement("ImportantInfo"), new XElement("PlayersMin"), new XElement("PlayersMax"),
            new XElement("PackageDate", (File.Exists(file) ? File.GetLastWriteTime(file) : DateTime.Now).ToString("yyyy-MM-dd")),
            new XElement("Favorite", false), new XElement("Status", GameStatus.Offen), new XElement("TitleArt", cover),
            new XElement("Logo"), new XElement("Screenshots", shots.Select(name => new XElement("Image", name))),
            new XElement("YouTube"), new XElement("Year"), new XElement("Genre"),
            new XElement("Coop"), new XElement("Pvp"), new XElement("Team"), new XElement("FreeForAll"),
            new XElement("GameServer"), new XElement("Controller"), new XElement("Internet"));
        xml.Save(Xml(file) + ".tmp");
        File.Move(Xml(file) + ".tmp", Xml(file));
    }

    public static GameDetails Read(string file, Release release)
    {
        Create(file, release);
        return Parse(file, Sync(file, release));
    }

    public static GameDetails Parse(string file, XElement xml)
    {
        string Field(string key) => xml.Element(key)?.Value.Trim() ?? "";
        int? Number(string key) => Field(key) == "" ? null :
            int.TryParse(Field(key), out int number) && number > 0 ? number :
                throw new InvalidDataException(key + " prüfen.");
        bool? Flag(string key) => Field(key) == "" ? null : bool.TryParse(Field(key), out var value)
            ? value : throw new InvalidDataException(key + " muss true, false oder leer sein.");
        if (Number("PlayersMin") > Number("PlayersMax")) throw new InvalidDataException("Spielerzahl prüfen.");
        string video = Field("YouTube");
        if (video != "" && !IsVideo(video)) throw new InvalidDataException("YouTube-Link prüfen.");
        var shots = xml.Element("Screenshots")?.Elements("Image").Take(24).Select(x => x.Value.Trim()).ToArray() ?? [];
        string title = TitleArtName(file, xml);
        string logo = LogoName(file, xml);
        string website = Field("Website");
        // A replaced image or reordered gallery needs a new client cache key even on coarse file systems.
        var revisionData = new System.Text.StringBuilder(xml.ToString(SaveOptions.DisableFormatting));
        IEnumerable<string> artwork = shots;
        if (title.Length > 0) artwork = artwork.Prepend(title);
        if (logo.Length > 0) artwork = artwork.Prepend(logo);
        foreach (var image in artwork)
        {
            if (!ImageName(image)) throw new InvalidDataException("Bildname prüfen.");
            if (!File.Exists(Path.Combine(Folder(file), image)))
            {
                revisionData.Append('|').Append(image).Append(":missing");
                continue;
            }
            var asset = new FileInfo(Asset(file, image));
            revisionData.Append('|').Append(image).Append(':').Append(asset.LastWriteTimeUtc.Ticks).Append('/').Append(asset.Length);
        }
        var digest = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(revisionData.ToString()));
        long revision = BitConverter.ToInt64(digest) & long.MaxValue;
        return new(Field("Description"), Number("PlayersMin"), Number("PlayersMax"), Field("PackageDate"),
            bool.TryParse(Field("Favorite"), out bool flag) && flag, title, shots, video, Number("Year"), Field("Genre"),
            revision.ToString(CultureInfo.InvariantCulture), Flag("Coop"), Flag("Pvp"), Flag("Team"),
            Flag("FreeForAll"), Flag("GameServer"), Flag("Controller"), Flag("Internet"), Field("Title"), ReadStatus(xml),
            logo.Length > 0 ? logo : null, IsWebsite(website) ? website : null, Field("VideoTitle"),
            Field("ImportantInfo") is { Length: > 0 } info ? info : null);
    }

    public static XElement Load(string file)
    {
        string path = Xml(file);
        var info = new FileInfo(path);
        if (info.Length > 262144 || info.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            File.GetAttributes(Folder(file)).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("Ungültige metadata.xml.");
        using var reader = System.Xml.XmlReader.Create(path, new() { DtdProcessing = System.Xml.DtdProcessing.Prohibit });
        return XElement.Load(reader);
    }

    public static XElement Sync(string file, Release item)
    {
        var xml = Load(file);
        bool updated = (string?)xml.Element("Version") != item.Game.Version;
        if (!updated && (string?)xml.Element("ArchiveBytes") == item.Bytes.ToString() &&
            (string?)xml.Element("ExpandedBytes") == item.Expanded.ToString()) return xml;
        if (string.IsNullOrWhiteSpace((string?)xml.Element("Title"))) xml.SetElementValue("Title", item.Game.Title);
        xml.SetElementValue("Version", item.Game.Version);
        xml.SetElementValue("ArchiveBytes", item.Bytes);
        xml.SetElementValue("ExpandedBytes", item.Expanded);
        if (updated) xml.SetElementValue("PackageDate", File.GetLastWriteTime(file).ToString("yyyy-MM-dd"));
        Save(file, xml);
        return xml;
    }

    public static void Save(string file, XElement xml)
    {
        string path = Xml(file);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            xml.Save(temp);
            if (new FileInfo(temp).Length > 262144) throw new InvalidDataException("Metadaten sind zu groß.");
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    public static bool IsVideo(string link) => Uri.TryCreate(link, UriKind.Absolute, out var url)
        && url.Scheme == "https" && url.Host is "youtube.com" or "www.youtube.com" or "youtu.be" or "m.youtube.com";

    public static bool IsWebsite(string link) => Uri.TryCreate(link, UriKind.Absolute, out var url) &&
        url.Scheme is "https" or "http" && url.Host.Length > 0 && url.UserInfo.Length == 0;
}
