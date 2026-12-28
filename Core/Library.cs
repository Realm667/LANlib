using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;

namespace LANlib;

public record Installed(Release Release, Guid Slot);
public record Transfer(string Stage, long Done = 0, long Total = 0);

public partial class Library
{
    static readonly ConcurrentDictionary<(Guid Slot, int ProcessId), byte> activeScripts = new();
    readonly string root;
    public static string DefaultFolder => ClientProfile.Current.Games;
    public static string DefaultLocation => Path.Combine(AppContext.BaseDirectory, DefaultFolder);
    public string Location { get; }
    public string Root => root;
    bool IsDefault => Location.Equals(DefaultLocation, StringComparison.OrdinalIgnoreCase);
    public string SavedLocation => IsDefault ? DefaultFolder : PortableSettings.Relative(Location, AppContext.BaseDirectory);
    public string Player { get; set; } = Environment.UserName;
    public Library(string? location = null)
    {
        Location = string.IsNullOrWhiteSpace(location) ? DefaultLocation :
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(location, AppContext.BaseDirectory));
        var oldRoot = Path.Combine(Location, "LANlib");
        bool oldDefault = Location.Equals(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            StringComparison.OrdinalIgnoreCase);
        // Preserve installations, partial downloads and backups from the old layout.
        if ((oldDefault || IsDefault) && !HasGameData(oldRoot))
        {
            Location = DefaultLocation;
            root = DefaultLocation;
        }
        else root = oldRoot;
    }

    static bool HasGameData(string folder) => Directory.Exists(folder) &&
        new DirectoryInfo(folder).EnumerateDirectories().Any(dir =>
            !dir.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
            (File.Exists(Path.Combine(dir.FullName, "active.json")) ||
             File.Exists(Path.Combine(dir.FullName, "saved.json")) ||
             dir.EnumerateFiles("*.zip*").Any(file => file.Name.Length >= 68 &&
                 file.Name[..64].All(char.IsAsciiHexDigit))));

    string GameRoot(string id) => Path.Combine(root, id);
    string Pointer(string id) => Path.Combine(GameRoot(id), "active.json");
    public string Archive(Release item) => Path.Combine(GameRoot(item.Game.Id), item.Hash + ".zip");
    public string Folder(Installed app) => Path.Combine(GameRoot(app.Release.Game.Id), app.Slot.ToString("N"));

    public Dictionary<string, Installed> List()
    {
        Directory.CreateDirectory(root);
        var result = new Dictionary<string, Installed>();
        foreach (var folder in Directory.EnumerateDirectories(root))
        {
            var file = Path.Combine(folder, "active.json");
            if (!File.Exists(file)) continue;
            var app = Package.Read<Installed>(file);
            Connection.Validate(app.Release);
            if (app.Release.Game.Id == Path.GetFileName(folder)) result.Add(app.Release.Game.Id, app);
        }
        return result;
    }

    public Process Play(Installed app, string? profile = null)
    {
        var start = LaunchInfo(app, profile);
        if (GameNickname != null && !GameNames.IsTool(start.FileName))
            ApplyNickname(app);
        bool batch = Game.IsBatchFile(start.FileName);
        if (batch) PrepareBatch(start);
        var process = Process.Start(start) ?? throw new IOException("Start fehlgeschlagen.");
        if (batch) TrackScript(app.Slot, process.Id);
        return process;
    }

    static void PrepareBatch(ProcessStartInfo start)
    {
        if (!File.Exists(start.FileName)) throw new FileNotFoundException("Startskript fehlt. Bitte das Spiel reparieren.", start.FileName);
        Game.ValidateBatchArguments(start.ArgumentList);
        string arguments = string.Join(" ", start.ArgumentList.Select(arg => $"\"{arg}\""));
        // cmd expands these values once. Keep paths and arguments out of its command text.
        start.Environment["LANLIB_SCRIPT_FILE"] = start.FileName;
        start.Environment["LANLIB_SCRIPT_ARGS"] = arguments;
        start.FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        start.ArgumentList.Clear();
        start.Arguments = arguments.Length == 0 ? "/D /S /V:OFF /C \"\"%LANLIB_SCRIPT_FILE%\"\"" :
            "/D /S /V:OFF /C \"\"%LANLIB_SCRIPT_FILE%\" %LANLIB_SCRIPT_ARGS%\"";
    }

    static void TrackScript(Guid slot, int processId)
    {
        var key = (slot, processId);
        if (activeScripts.TryAdd(key, 0)) _ = WaitForScriptExit(key);
    }

    static async Task WaitForScriptExit((Guid Slot, int ProcessId) key)
    {
        // The client disposes the Process returned by Play as soon as the launch succeeds.
        try
        {
            using var process = Process.GetProcessById(key.ProcessId);
            await process.WaitForExitAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        finally { activeScripts.TryRemove(key, out _); }
    }

    internal ProcessStartInfo LaunchInfo(Installed app, string? profile = null)
    {
        var game = app.Release.Game;
        var dir = Folder(app);
        var executable = profile == null ? game.Exe : game.Launchers?[profile] ?? throw new InvalidDataException("Startprofil fehlt.");
        var start = new ProcessStartInfo(Path.Combine(dir, executable))
        {
            WorkingDirectory = Path.Combine(dir, game.WorkingDirectory ?? ""),
            UseShellExecute = false
        };
        // Scope LANcade's update handoff to this process and installation.
        if (game.Id == "lancade" && executable.Equals("LANcade.exe", StringComparison.OrdinalIgnoreCase))
            start.Environment["LANLIB_LANCADE_SLOT"] = app.Slot.ToString("N");
        foreach (var arg in game.Arguments ?? []) start.ArgumentList.Add(arg);
        if (profile != null && game.ProfileArguments?.TryGetValue(profile, out var extra) == true)
            foreach (var arg in extra) start.ArgumentList.Add(arg);
        if (GameNickname is { } nickname)
            GameNames.AddArguments(start, game.Id, nickname);
        return start;
    }

    public bool Running(Installed app) => activeScripts.Keys.Any(key => key.Slot == app.Slot) ||
        app.Release.Game.Executables.Any(name => !Game.IsBatchFile(name) && Running(Path.Combine(Folder(app), name)));

    static bool Running(string path)
    {
        string exe = Path.GetFullPath(path);
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
        {
            using (process)
            {
                try
                {
                    if (exe.Equals(process.MainModule?.FileName, StringComparison.OrdinalIgnoreCase)) return true;
                }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
        }
        return false;
    }

    public long RequiredSpace(Release item, bool downloadOnly)
    {
        if (!downloadOnly) return item.Expanded;
        string path = Archive(item);
        if (File.Exists(path)) return 0;
        // A sparse block file can already have its final length. Use a conservative estimate.
        var partial = new FileInfo(path + ".part");
        return Math.Max(0, item.Bytes - (partial.Exists ? partial.Length : 0));
    }

    public async Task Install(Release item, Connection? server, bool reset,
        Action<Transfer> report, CancellationToken token, PeerSession? session = null, bool prepare = false)
    {
        Connection.Validate(item);
        var game = item.Game;
        var folder = GameRoot(game.Id);
        Directory.CreateDirectory(folder);
        using var guard = new FileStream(Path.Combine(folder, "install.lock"), FileMode.OpenOrCreate,
            FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        var current = ReadSlot(game.Id, Pointer(game.Id));
        string archive = Archive(item);
        bool blockMode = session != null && item.Blocks != null;
        string partial = archive + (blockMode ? ".blocks" : ".part");
        if (blockMode && !File.Exists(archive) && !File.Exists(partial) && File.Exists(archive + ".part"))
            File.Move(archive + ".part", partial);
        long downloaded = File.Exists(archive) ? item.Bytes : File.Exists(partial) ? new FileInfo(partial).Length : 0;
        long required = checked((prepare ? 0 : item.Expanded) + item.Bytes - Math.Min(item.Bytes, downloaded));
        if (new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace < required)
            throw new IOException($"Zu wenig Speicher. Benötigt werden mindestens {required / 1048576:N0} MB.");

        if (!File.Exists(archive))
        {
            if (server == null) throw new IOException("Lokales Archiv fehlt. Zum erneuten Laden Server verbinden.");
            void Progress(long n) => report(new("Lädt", n, item.Bytes));
            if (session != null) await session.Download(item, partial, Progress, token);
            else await server.Download(item, partial, Progress, token);
            report(new("Prüft Download"));
            if (!await Verify(partial, item.Hash, token))
            {
                File.Delete(partial);
                throw new InvalidDataException("Prüfsumme ungültig. Bitte erneut laden.");
            }
            File.Move(partial, archive);
        }
        else
        {
            report(new("Prüft lokales Archiv"));
            if (!await Verify(archive, item.Hash, token))
            {
                File.Move(archive, archive + ".defekt", true);
                throw new InvalidDataException("Archiv beschädigt. Bei verbundener Bibliothek erneut reparieren.");
            }
        }

        if (!File.Exists(archive + ".json")) Package.Write(archive + ".json", item with { Picture = null });
        if (session != null) await session.Announce();
        if (prepare) return;
        var next = new Installed(item, Guid.NewGuid());
        var stage = Folder(next);
        Directory.CreateDirectory(stage);
        try
        {
            report(new("Entpackt"));
            using (var zip = ZipFile.OpenRead(archive))
            {
                long done = 0;
                foreach (var entry in zip.Entries)
                {
                    token.ThrowIfCancellationRequested();
                    Package.CheckPath(entry.FullName.TrimEnd('/'));
                    var target = Path.Combine(stage, entry.FullName);
                    if (entry.Name == "") { Directory.CreateDirectory(target); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    using var input = entry.Open();
                    using var output = new FileStream(target, FileMode.CreateNew);
                    await input.CopyToAsync(output, token);
                    done += entry.Length;
                    report(new("Entpackt", done, item.Expanded));
                }
            }
            if (game.Executables.Any(e => !File.Exists(Path.Combine(stage, e))) ||
                !Directory.Exists(Path.Combine(stage, game.WorkingDirectory ?? "")))
                throw new IOException("Startdatei oder Arbeitsordner fehlt.");
            foreach (string template in game.Templates ?? [])
            {
                var path = Path.Combine(stage, template);
                var content = File.ReadAllText(path).Replace("{Player}", GameNickname ?? Player)
                    .Replace("{Computer}", Environment.MachineName);
                File.WriteAllText(path, content);
            }
            if (current != null)
            {
                while (Running(current))
                {
                    report(new("Wartet auf Spielende"));
                    await Task.Delay(1000, token);
                }
                report(new("Übernimmt Spielstände"));
                var old = current.Release.Game;
                var keep = old.UserData.Concat(game.UserData);
                if (!reset) keep = keep.Concat(old.Preferences).Concat(game.Preferences);
                if (!reset && current.Release.Hash == item.Hash && Directory.Exists(Folder(current)))
                    CopyExtras(Folder(current), stage);
                foreach (string path in keep.Distinct(StringComparer.OrdinalIgnoreCase))
                    Preserve(Folder(current), stage, path);
            }
            if (current == null && ReadSlot(game.Id, Backup(game.Id)) is { } saved)
            {
                report(new("Stellt gesicherte Daten wieder her"));
                foreach (var path in game.UserData.Concat(game.Preferences))
                    Preserve(Folder(saved), stage, path);
            }
            token.ThrowIfCancellationRequested();
            if (GameNickname is { } nickname && NameSupportFor(next).Mode == NameMode.File)
                nameResults[game.Id] = ApplyNicknameToSlot(next, nickname);
            Package.Write(Pointer(game.Id), next);
        }
        catch
        {
            Directory.Delete(stage, true);
            throw;
        }

        if (current == null) return;
        try
        {
            if (Directory.Exists(Folder(current))) Directory.Delete(Folder(current), true);
            if (current.Release.Hash != item.Hash)
            {
                File.Delete(Archive(current.Release));
                File.Delete(Archive(current.Release) + ".json");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            report(new("Vorherige Version noch belegt"));
        }
    }

    static async Task<bool> Verify(string path, string expected, CancellationToken token)
    {
        using var stream = File.OpenRead(path);
        var hash = await System.Security.Cryptography.SHA256.HashDataAsync(stream, token);
        return Convert.ToHexString(hash) == expected;
    }

    static void CopyExtras(string from, string to)
    {
        foreach (var file in Directory.EnumerateFileSystemEntries(from))
        {
            var name = Path.GetFileName(file);
            var target = Path.Combine(to, name);
            if (File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Verknüpfung im Spielordner " + name);
            if (!Path.Exists(target)) Preserve(from, to, name);
            else if (Directory.Exists(file) && Directory.Exists(target)) CopyExtras(file, target);
        }
    }

    static void Preserve(string from, string to, string path)
    {
        Package.CheckPath(path);
        var source = from;
        foreach (var part in path.Split('/'))
        {
            source = Path.Combine(source, part);
            if (!Path.Exists(source)) return;
            if (File.GetAttributes(source).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Verknüpfung im Spielstandordner " + path);
        }
        var target = Path.Combine(to, path);
        if (Directory.Exists(source))
        {
            Directory.CreateDirectory(target);
            foreach (var child in Directory.EnumerateFileSystemEntries(source))
                Preserve(source, target, Path.GetFileName(child));
        }
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target, true);
        }
    }
}
