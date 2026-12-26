using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LANlib;

public record Game(string Id, string Title, string Version, string Exe,
    string Notes = "", string[]? Arguments = null, string[]? Saves = null,
    string[]? Settings = null, string? Cover = null, string? WorkingDirectory = null,
    string[]? Templates = null, string[]? Requires = null, bool Inbound = false,
    Dictionary<string, string>? Launchers = null, string[]? Processes = null,
    Dictionary<string, string[]>? ProfileArguments = null)
{
    public string[] UserData => Saves ?? [];
    public string[] Preferences => Settings ?? [];
    IEnumerable<string> LaunchFiles => (Launchers?.Values.AsEnumerable() ?? []).Append(Exe);
    public IEnumerable<string> Executables => LaunchFiles.Concat(Processes ?? []).Distinct(StringComparer.OrdinalIgnoreCase);

    public static bool IsBatchFile(string path) => path.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);

    internal static void ValidateBatchArguments(IEnumerable<string> arguments)
    {
        if (arguments.Any(arg => arg == null || arg.IndexOfAny(['"', '\r', '\n', '\0']) >= 0))
            throw new InvalidDataException("Argumente für CMD- und BAT-Startdateien dürfen keine Anführungszeichen, Zeilenumbrüche oder NUL-Zeichen enthalten.");
    }

    public void Validate()
    {
        if (!Regex.IsMatch(Id, @"\A[a-z0-9][a-z0-9_-]{0,59}\z") || string.IsNullOrWhiteSpace(Title)
            || !System.Version.TryParse(Version, out var version) || version.Build < 0 || version.ToString() != Version)
            throw new InvalidDataException("Spiel-ID, Titel oder Version ungültig. Beispielversion 1.0.0");
        Package.CheckPath(Id);
        foreach (var component in Requires ?? [])
            if (!SystemChecks.Known(component)) throw new InvalidDataException("Unbekannte Komponente " + component);
        if (Launchers is { Count: > 16 } || Launchers?.Keys.Any(string.IsNullOrWhiteSpace) == true)
            throw new InvalidDataException("Ungültige Startprofile.");
        if (ProfileArguments?.Any(p => Launchers?.ContainsKey(p.Key) != true || p.Value == null) == true)
            throw new InvalidDataException("Startparameter ohne passendes Profil.");
        if (LaunchFiles.Any(file => !file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !IsBatchFile(file)))
            throw new InvalidDataException("Startdatei muss eine EXE-, CMD- oder BAT-Datei sein.");
        if ((Processes ?? []).Any(file => !file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Zusätzliche Spielprozesse müssen EXE-Dateien sein.");
        foreach (var executable in Executables) Package.CheckPath(executable);
        if (LaunchFiles.Any(IsBatchFile)) ValidateBatchArguments(Arguments ?? []);
        foreach (var (profile, args) in ProfileArguments ?? [])
            if (IsBatchFile(Launchers![profile])) ValidateBatchArguments(args);
        if (WorkingDirectory != null) Package.CheckPath(WorkingDirectory);
        if (Cover != null) Package.CheckPath(Cover);
        foreach (var template in Templates ?? [])
        {
            Package.CheckPath(template);
            if (!Preferences.Any(path => Contains(path, template)) ||
                !new[] { ".ini", ".cfg", ".txt" }.Contains(Path.GetExtension(template).ToLowerInvariant()))
                throw new InvalidDataException("Vorlage muss eine deklarierte INI-, CFG- oder TXT-Einstellung sein.");
        }
        var paths = UserData.Concat(Preferences).ToArray();
        foreach (var path in paths)
        {
            Package.CheckPath(path);
            if (Executables.Any(e => Contains(path, e)) || paths.Count(other => Contains(other, path)) != 1)
                throw new InvalidDataException("Überlappende Datenpfade oder Startdatei im Datenpfad.");
        }
    }

    static bool Contains(string folder, string file) =>
        file.Equals(folder, StringComparison.OrdinalIgnoreCase) ||
        file.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase);
}

public record Release(Game Game, string Hash, long Bytes, long Expanded, string? Picture, string[]? Blocks = null,
    GameDetails? Details = null)
{
    public string Label => Game.Title + " " + Game.Version;
    [System.Text.Json.Serialization.JsonIgnore]
    public GameStatus Status => Details?.Status ?? GameStatus.Offen;
    public const int BlockSize = 8 * 1024 * 1024;
    public int Length(int block) => (int)Math.Min(BlockSize, Bytes - (long)block * BlockSize);
    public bool Matches(int block, ReadOnlySpan<byte> bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)) == Blocks![block];
}

public static class Package
{
    public const string Manifest = "lanlib.json";
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        IgnoreReadOnlyProperties = true
    };

    public static T Read<T>(string file) =>
        JsonSerializer.Deserialize<T>(File.ReadAllText(file), Json) ?? throw new InvalidDataException(file);

    public static void Write<T>(string file, T value)
    {
        string temp = file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value, Json));
        File.Move(temp, file, true);
    }

    public static void CheckPath(string path)
    {
        foreach (string part in path.Split('/'))
        {
            if (string.IsNullOrWhiteSpace(part) || part.EndsWith('.') || part.EndsWith(' ') ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                Regex.IsMatch(part, @"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³]) *(?:\.|$)", RegexOptions.IgnoreCase))
                throw new InvalidDataException("Ungültiger Paketpfad " + path);
        }
    }

    public static Release Inspect(Stream stream, CancellationToken token = default, Action<long>? hashed = null)
    {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var blocks = new List<string>();
        var bytes = new byte[Math.Min(stream.Length, Release.BlockSize)];
        while (stream.Position < stream.Length)
        {
            token.ThrowIfCancellationRequested();
            int count = stream.ReadAtLeast(bytes, bytes.Length, false);
            if (count == 0) throw new EndOfStreamException();
            digest.AppendData(bytes, 0, count);
            blocks.Add(Convert.ToHexString(SHA256.HashData(bytes.AsSpan(0, count))));
            hashed?.Invoke(stream.Position);
        }
        string hash = Convert.ToHexString(digest.GetHashAndReset());
        stream.Position = 0;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, true);
        var manifest = zip.GetEntry(Manifest);
        if (manifest == null || manifest.Length > 256 * 1024)
            throw new InvalidDataException("lanlib.json fehlt oder ist zu groß.");
        using var input = manifest.Open();
        var game = JsonSerializer.Deserialize<Game>(input, Json) ?? throw new InvalidDataException(Manifest);
        game.Validate();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long size = 0;
        string? picture = null;
        foreach (var entry in zip.Entries)
        {
            string path = entry.FullName.TrimEnd('/');
            CheckPath(path);
            if (!names.Add(path)) throw new InvalidDataException("Doppelter Pfad " + path);
            size = checked(size + entry.Length);
            if (entry.FullName == game.Cover)
            {
                if (entry.Length > 512 * 1024) throw new InvalidDataException("Cover maximal 512 KiB.");
                using var buffer = new MemoryStream();
                using var cover = entry.Open();
                cover.CopyTo(buffer);
                picture = Convert.ToBase64String(buffer.ToArray());
            }
        }
        if (game.Executables.Any(e => zip.GetEntry(e) == null) || game.Cover != null && picture == null)
            throw new InvalidDataException("Startdatei oder Cover fehlt.");
        foreach (string template in game.Templates ?? [])
            if (zip.GetEntry(template) is not { Length: <= 1048576 })
                throw new InvalidDataException("Vorlage fehlt oder ist größer als 1 MiB.");
        return new(game, hash, stream.Length, size, picture, blocks.ToArray());
    }

    public static void Pack(string source, string destination)
    {
        var root = Path.GetFullPath(source);
        var game = Read<Game>(Path.Combine(root, Manifest));
        game.Validate();
        Directory.CreateDirectory(destination);
        string file = Path.GetFullPath(Path.Combine(destination, $"{game.Id}.lanlib.zip"));
        if (!Path.GetRelativePath(root, file).StartsWith(@"..\") &&
            !Path.IsPathRooted(Path.GetRelativePath(root, file)))
            throw new IOException("Zielordner außerhalb des Spielordners wählen.");
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            ZipFile.CreateFromDirectory(root, temp, CompressionLevel.Fastest, false);
            Release release;
            using (var stream = File.OpenRead(temp)) release = Inspect(stream);
            if (File.Exists(file))
            {
                using var existing = File.OpenRead(file);
                var previous = Inspect(existing);
                if (previous.Game.Id != game.Id || Version.Parse(previous.Game.Version) >= Version.Parse(game.Version))
                    throw new IOException("Eine höhere Version des gleichen Spiels angeben.");
            }
            Sidecar.Create(file, release, root);
            File.Move(temp, file, true);
            Sidecar.Sync(file, release);
            Console.WriteLine(file);
        }
        finally { File.Delete(temp); }
    }
}
