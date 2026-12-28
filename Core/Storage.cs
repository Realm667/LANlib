namespace LANlib;

public record ArchiveInfo(string Hash, long Bytes, bool Complete);
public record DiskGame(string Id, string Title, Installed? App, Installed? Saved, ArchiveInfo[] Files)
{
    public long ArchiveBytes => Files.Sum(f => f.Bytes);
}

public enum Removal { Archive, Installation, Everything, InstallationAndArchive }

public partial class Library
{
    string Backup(string id) => Path.Combine(GameRoot(id), "saved.json");
    public long FreeSpace => new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace;

    static void CheckDirectory(string path)
    {
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Keine Änderungen in verknüpften Ordnern. " + path);
    }

    Installed? ReadSlot(string id, string path)
    {
        if (!File.Exists(path)) return null;
        var app = Package.Read<Installed>(path);
        Connection.Validate(app.Release);
        if (app.Release.Game.Id != id || app.Slot == Guid.Empty) throw new InvalidDataException("Ungültige Spielzuordnung.");
        if (Directory.Exists(Folder(app))) CheckDirectory(Folder(app));
        return app;
    }

    public IEnumerable<Release> LocalArchives()
    {
        if (!Directory.Exists(root)) yield break;
        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            if (File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint)) continue;
            foreach (var path in Directory.EnumerateFiles(dir, "*.zip.json"))
            {
                if (!File.Exists(Path.ChangeExtension(path, null))) continue;
                var item = Package.Read<Release>(path);
                Connection.Validate(item);
                if (Archive(item) + ".json" == path) yield return item;
            }
        }
    }

    static readonly string[] suffixes = [".zip", ".zip.part", ".zip.blocks", ".zip.defekt"];
    DiskGame Inventory(string id, string title)
    {
        Package.CheckPath(id);
        var dir = GameRoot(id);
        CheckDirectory(root);
        CheckDirectory(dir);
        var app = ReadSlot(id, Pointer(id));
        var saved = ReadSlot(id, Backup(id));
        if (saved != null && saved.Slot == app?.Slot) throw new InvalidDataException("Ungültige Sicherung.");
        var files = new List<ArchiveInfo>();
        foreach (var file in new DirectoryInfo(dir).EnumerateFiles())
        {
            if (file.Name.Length <= 64 || !suffixes.Contains(file.Name[64..]) || !file.Name[..64].All(char.IsAsciiHexDigit)) continue;
            if (file.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Verknüpftes Archiv.");
            files.Add(new(file.Name[..64], file.Length, file.Name[64..] == ".zip"));
        }
        return new(id, app?.Release.Game.Title ?? saved?.Release.Game.Title ?? title, app, saved, files.ToArray());
    }

    public DiskGame[] Storage(IEnumerable<Release> games)
    {
        if (!Directory.Exists(root)) return [];
        var titles = games.GroupBy(r => r.Game.Id).ToDictionary(g => g.Key, g => g.First().Game.Title);
        return new DirectoryInfo(root).EnumerateDirectories()
            .Where(d => !d.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
                System.Text.RegularExpressions.Regex.IsMatch(d.Name, @"\A[a-z0-9][a-z0-9_-]{0,59}\z"))
            .Select(d => Inventory(d.Name, titles.GetValueOrDefault(d.Name, d.Name)))
            .Where(d => d.App != null || d.Saved != null || d.Files.Length != 0).OrderBy(d => d.Title).ToArray();
    }

    public void Remove(DiskGame expected, Removal mode, bool eraseSaves = false, string? hash = null)
    {
        if (!Enum.IsDefined(mode) || eraseSaves && mode != Removal.Everything) throw new ArgumentException();
        if (!System.Text.RegularExpressions.Regex.IsMatch(expected.Id, @"\A[a-z0-9][a-z0-9_-]{0,59}\z"))
            throw new InvalidDataException("Ungültige Spiel-ID.");
        string id = expected.Id;
        var dir = GameRoot(id);
        CheckDirectory(root);
        CheckDirectory(dir);
        using var guard = new FileStream(Path.Combine(dir, "install.lock"), FileMode.OpenOrCreate,
            FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        var state = Inventory(id, expected.Title);
        if (state.App?.Slot != expected.App?.Slot || state.Saved?.Slot != expected.Saved?.Slot ||
            !state.Files.OrderBy(f => f.Hash).ThenBy(f => f.Bytes).SequenceEqual(expected.Files.OrderBy(f => f.Hash).ThenBy(f => f.Bytes)))
            throw new IOException("Speicherbestand wurde geändert. Bitte erneut prüfen.");
        if (mode == Removal.InstallationAndArchive)
            hash = state.App?.Release.Hash ?? throw new IOException("Das Spiel ist nicht mehr installiert.");
        if (state.App is { } app && mode != Removal.Archive)
        {
            if (Running(app)) throw new IOException("Bitte zuerst das Spiel beenden.");
            if (!eraseSaves)
            {
                var copy = new Installed(app.Release, Guid.NewGuid());
                var target = Folder(copy);
                Directory.CreateDirectory(target);
                try
                {
                    if (state.Saved != null) CopyExtras(Folder(state.Saved), target);
                    foreach (var path in app.Release.Game.UserData.Concat(app.Release.Game.Preferences))
                    {
                        if (Directory.Exists(Path.Combine(target, path))) Directory.Delete(Path.Combine(target, path), true);
                        else if (File.Exists(Path.Combine(target, path))) File.Delete(Path.Combine(target, path));
                        Preserve(Folder(app), target, path);
                    }
                    Package.Write(Backup(id), copy);
                }
                catch { Directory.Delete(target, true); throw; }
                if (state.Saved != null && Directory.Exists(Folder(state.Saved))) Directory.Delete(Folder(state.Saved), true);
            }
            if (Directory.Exists(Folder(app))) Directory.Delete(Folder(app), true);
            File.Delete(Pointer(id));
        }
        if (mode == Removal.Installation) return;
        foreach (string key in state.Files.Select(f => f.Hash).Distinct())
        {
            if (mode != Removal.Everything && hash != null && key != hash) continue;
            foreach (var suffix in suffixes) File.Delete(Path.Combine(dir, key + suffix));
            File.Delete(Path.Combine(dir, key + ".zip.json"));
        }
        if (eraseSaves && state.Saved != null)
        {
            if (Directory.Exists(Folder(state.Saved))) Directory.Delete(Folder(state.Saved), true);
            File.Delete(Backup(id));
        }
    }
}
