namespace LANlib;

public record Preferences(string Location, Connection? Server, Sharing? Network = null, string? GameNickname = null,
    ServerAddresses? Addresses = null, bool List = false, bool GameNicknameDisabled = false)
{
    // Only a manual override belongs in settings. Resolve the profile name from the current session.
    public string? ResolveGameNickname(string? nickname)
    {
        if (GameNicknameDisabled) return null;
        var value = GameNickname ?? nickname;
        return GameNames.Valid(value) ? value : null;
    }
}

public static class PortableSettings
{
    public static string ClientName => ClientProfile.Current.Suffix.Length == 0
        ? "LANlib.Client" : TestName(Updates.Current);

    internal static string TestName(Version version) => "LANlib.Client.test-" + version;
    public static string ClientFile => Path.Combine(AppContext.BaseDirectory, ClientName + ".json");

    public static string Relative(string path, string directory)
    {
        var full = Path.GetFullPath(path, directory);
        var relative = Path.GetRelativePath(directory, full);
        return relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar) ? full : relative;
    }

    // Import only preferences. Never migrate sessions from another installation.
    public static void InitializeClient(string file, string profile, string defaultGames)
    {
        if (File.Exists(file)) return;
        var legacy = Path.Combine(profile, "settings.json");
        var prefs = File.Exists(legacy) ? Package.Read<Preferences>(legacy) : new Preferences(defaultGames, null);
        var library = Path.Combine(profile, "library.json");
        bool list = false;
        try { if (File.Exists(library)) list = Package.Read<Layout>(library).List; }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or InvalidDataException)
        { /* A damaged history does not prevent setup. */ }
        Package.Write(file, prefs with
        {
            Location = Relative(string.IsNullOrWhiteSpace(prefs.Location) ? defaultGames : prefs.Location,
                Path.GetDirectoryName(Path.GetFullPath(file))!),
            Network = prefs.Network ?? new Sharing(),
            List = list
        });
    }

    record Layout(bool List);
}
