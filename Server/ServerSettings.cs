using LANlib;
using System.Text.Json;

internal sealed record LinkSetting(string Host, int Port, bool Automatic = false);
internal sealed record ServerOptions(string PackageRoot, Policy Network, bool InternetEnabled,
    LinkSetting? ExternalLink, HashSet<string> HiddenGames);

// Each executable owns its configuration. The service worker has its own protected runtime directory.
internal sealed class ServerSettings
{
    internal const string Name = "LANlib.Server.json";
    readonly string file;
    readonly object gate = new();
    volatile ServerOptions current;
    internal ServerOptions Current => current;
    internal string Folder => Path.GetFullPath(current.PackageRoot, Path.GetDirectoryName(file)!);

    ServerSettings(string path, ServerOptions options) => (file, current) = (path, options);

    internal static ServerSettings Open(string directory, string legacy, string? explicitRoot = null)
    {
        directory = Path.GetFullPath(directory);
        string file = Path.Combine(directory, Name);
        try
        {
            bool exists = File.Exists(file);
            var value = exists ? Package.Read<ServerOptions>(file) : Import(directory, legacy);
            if (explicitRoot != null)
                value = value with { PackageRoot = PortableSettings.Relative(explicitRoot, directory) };
            if (string.IsNullOrWhiteSpace(value.PackageRoot) || value.Network == null ||
                value.Network.ServerLimit is < 0 or > 10000 || value.HiddenGames == null ||
                value.HiddenGames.Any(string.IsNullOrWhiteSpace) ||
                value.ExternalLink is { } link && (link.Port is < 1 or > 65535 ||
                    !link.Automatic && ServerAddresses.PublicLink(link.Host, link.Port) == null))
                throw new InvalidDataException("Ungültige Servereinstellungen.");
            var settings = new ServerSettings(file, value);
            if (!exists) Package.Write(file, value);
            return settings;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or ArgumentException)
        {
            throw new IOException($"Bitte Einstellungen und Schreibrechte prüfen.\n{file}\n{ex.Message}");
        }
    }

    record InternetSwitch(bool Enabled);
    static ServerOptions Import(string directory, string legacy)
    {
        T? Read<T>(string name) where T : class
        {
            var path = Path.Combine(legacy, name);
            return File.Exists(path) ? Package.Read<T>(path) : null;
        }
        string previous = Path.Combine(legacy, "folder.txt");
        var folder = File.Exists(previous) ? File.ReadAllText(previous).Trim() : "";
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder) && Directory.Exists(Path.Combine(directory, "games")))
            folder = "games";
        return new(PortableSettings.Relative(folder, directory), Read<Policy>("network.json") ?? new(),
            Read<InternetSwitch>("internet.json")?.Enabled ?? false, Read<LinkSetting>("internet-link.json"),
            Read<HashSet<string>>("hidden-games.json") ?? ["lancade"]);
    }

    internal void Change(Func<ServerOptions, ServerOptions> change)
    {
        lock (gate)
        {
            var next = change(current);
            Package.Write(file, next);
            current = next;
        }
    }
}
