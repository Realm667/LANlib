namespace LANlib;

public static class PortableData
{
    public static string Root => Path.Combine(AppContext.BaseDirectory, "data");
    public static string Legacy => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LANlib");
    public static string Client => Path.Combine(Root, ClientProfile.Current.Suffix.Length == 0
        ? "client" : "client-test-" + Updates.Current);
    public static string Server => Path.Combine(Root, "server");

    public static void InitializeClient()
    {
        if (ClientProfile.Current.Suffix.Length != 0) return;
        InitializeClient(Client, PortableSettings.ClientFile, Path.Combine(Legacy, "Client"));
    }

    internal static void InitializeClient(string target, string config, string legacy)
    {
        Initialize(target, config, legacy, (source, stage) =>
        {
            Copy(source, stage, "library.json", "catalog.json");
            foreach (var pattern in new[] { "catalog-*.json", "*.img" })
                foreach (string file in Directory.EnumerateFiles(source, pattern))
                    Copy(source, stage, Path.GetFileName(file));
        });
    }

    // Import once, only for an existing installation. Publish the entire folder atomically.
    // Never import login tokens, old settings, WebView profiles or arbitrary files.
    internal static void Initialize(string target, string config, string legacy, Action<string, string> import)
    {
        if (Directory.Exists(target)) return;
        if (!File.Exists(config) || !Directory.Exists(legacy))
        {
            Directory.CreateDirectory(target);
            return;
        }
        var parent = Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if ((parent.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Der Datenordner darf bei der Übernahme keine Verknüpfung sein.");
        var stage = parent.CreateSubdirectory(".import-" + Guid.NewGuid().ToString("N"));
        try
        {
            import(legacy, stage.FullName);
            Directory.Move(stage.FullName, target);
        }
        catch
        {
            if (stage.Exists) stage.Delete(true);
            throw;
        }
    }

    internal static void Copy(string source, string destination, params string[] names)
    {
        foreach (var name in names)
        {
            var file = new FileInfo(Path.Combine(source, name));
            if (file.Exists && !file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                file.CopyTo(Path.Combine(destination, name));
        }
    }
}
