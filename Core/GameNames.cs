using System.Diagnostics;
using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

namespace LANlib;

public enum NameMode { File, Launch, Manual }
public record NameSupport(NameMode Mode, string Detail);
public record NameResult(bool Success, string Message);

public partial class Library
{
    string? gameNickname;
    public string? GameNickname
    {
        get => gameNickname;
        set
        {
            if (value != null && !GameNames.Valid(value)) throw new ArgumentException(GameNames.Rules);
            if (gameNickname != value) nameResults.Clear();
            gameNickname = value;
        }
    }

    readonly ConcurrentDictionary<string, NameResult> nameResults = new();
    public NameResult? NameStatus(string id) => nameResults.GetValueOrDefault(id);
    public NameSupport NameSupportFor(Installed app) => GameNames.Describe(app.Release.Game.Id, Folder(app));

    internal GameNames Names { get; set; } = new(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));

    public NameResult ApplyNickname(Installed app)
    {
        var result = UpdateActiveProfile(app);
        nameResults[app.Release.Game.Id] = result;
        return result;
    }

    NameResult UpdateActiveProfile(Installed app)
    {
        var id = app.Release.Game.Id;
        var support = NameSupportFor(app);
        if (GameNickname is not { } name) return new(false, "Automatik aus");
        if (support.Mode != NameMode.File) return new(support.Mode == NameMode.Launch, support.Detail);
        try
        {
            Package.CheckPath(id);
            CheckDirectory(root);
            CheckDirectory(GameRoot(id));
            using var guard = new FileStream(Path.Combine(GameRoot(id), "install.lock"), FileMode.OpenOrCreate,
                FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            if (ReadSlot(id, Pointer(id))?.Slot != app.Slot)
                return new(false, "Installation geändert · beim nächsten Start");
            if (Running(app)) return new(false, "Läuft · beim nächsten Start");
            return ApplyNicknameToSlot(app, name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            return new(false, "Installation belegt oder nicht lesbar");
        }
    }

    NameResult ApplyNicknameToSlot(Installed app, string name)
    {
        var game = app.Release.Game;
        if (NameSupportFor(app).Mode != NameMode.File) return new(false, "");
        if (game.Id is "open1602" or "cdogs-sdl" or "supertuxkart")
        {
            // These profiles are shared with other installations in the same Windows account.
            var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(game.Exe));
            foreach (var process in processes) process.Dispose();
            if (processes.Length > 0) return new(false, "Läuft · beim nächsten Start");
        }
        return Names.Apply(game.Id, Folder(app), name);
    }
}

public sealed partial class GameNames(string roaming)
{
    public const string Rules = "1–16 Zeichen aus A–Z, 0–9, Punkt, Bindestrich und Unterstrich. Mindestens ein Buchstabe oder eine Zahl. Open und Closed sind reserviert.";
    public static bool Valid(string? value) => value is { Length: >= 1 and <= 16 } and not ("Open" or "Closed")
        && value.Any(char.IsAsciiLetterOrDigit) && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    const string CssIni = "SmartSteamEmu.ini";
    static readonly string[] CssFolders = ["css", "", "css/local", "local"];

    static string? CssProfile(string dir) =>
        CssFolders.FirstOrDefault(relative => File.Exists(Path.Combine(dir, relative, CssIni)));

    public static NameSupport Describe(string id, string? folder = null) => id switch
    {
        "openra" or "openhv" => new(NameMode.Launch, "Beim Spielstart · Player.Name"),
        "et-legacy" or "quake3-ioquake3" => new(NameMode.Launch, "Beim Spielstart · +set name"),
        "left-4-dead-2" => new(NameMode.Launch, "Beim Spielstart · Kartenwechsel kann Steam-Namen wiederherstellen"),
        "toybox-turbos" => new(NameMode.Manual, "Online · Steam-Profilname"),
        "among-us" => new(NameMode.Manual, "Im Spiel · Anzeigename im Among-Us-Konto"),
        "flatout-2" => new(NameMode.Manual, "Im Spiel · Fahrerprofil"),
        "golf-it" => new(NameMode.Manual, "Online · Steam-Profilname"),
        "wreckfest" => new(NameMode.Manual, "Mehrspieler · Steam-Profilname"),
        "blur" when folder == null || File.Exists(Path.Combine(folder, "DINPUT8.dll")) =>
            new(NameMode.File, "Fahrername · Driver"),
        "blur" => new(NameMode.Manual, "Namensmodul fehlt · Spiel reparieren"),
        "worms-world-party-remastered" => new(NameMode.Manual, "Im Spiel · Netzwerkname und Team bearbeiten"),
        "ut99" or "ut2004" => new(NameMode.File, "User.ini und Spiel-INI"),
        "open1602" => new(NameMode.File, "Mehrspieler · settings.cfg"),
        "reticulating-splines" => new(NameMode.File, "Mehrspieler · multiplayer-client.cfg"),
        "cdogs-sdl" => new(NameMode.File, "Erste Vorlage · players.cnf"),
        "serious-sam-first-encounter" or "serious-sam-second-encounter" => new(NameMode.File, "Spieler 1 · Player0.plr"),
        "supertuxkart" => new(NameMode.File, "Aktives lokales Profil · players.xml"),
        "rvgl" => new(NameMode.File, "Spieler 1 im Standardprofil · profile.ini"),
        "duck-game" => new(NameMode.File, "Lokaler Name · SteamConfig.ini"),
        "pummel-party" => new(NameMode.File, "Lokaler Name · account_name.txt"),
        "counter-strike-source" when folder != null && CssProfile(folder) != null =>
            new(NameMode.File, "Lokaler Name · SmartSteamEmu.ini"),
        "counter-strike-source" => new(NameMode.Manual, "Steam → Profil bearbeiten → Profilname"),
        "devilutionx" => new(NameMode.Manual, "Mehrspieler → neuen Helden benennen"),
        "trackmania-united-forever" => new(NameMode.Manual, "Profil → Spitzname"),
        _ => new(NameMode.Manual, "Im Spiel einstellen")
    };

    internal static bool IsTool(string exe) => Path.GetFileName(exe).ToLowerInvariant() is
        "openra.server.exe" or "etlded.exe" or "ioq3ded.exe" or "ioq3ded.x86_64.exe" or
        "dedicatedserver.exe" or "cdogs-sdl-editor.exe";

    internal static void AddArguments(ProcessStartInfo start, string id, string name)
    {
        if (IsTool(start.FileName)) return;
        if (id is "openra" or "openhv") start.ArgumentList.Add("Player.Name=" + name);
        if (id == "left-4-dead-2")
        {
            start.ArgumentList.Add("--lanlib-nickname");
            start.ArgumentList.Add(name);
        }
        if (id is "et-legacy" or "quake3-ioquake3")
        {
            start.ArgumentList.Add("+set");
            start.ArgumentList.Add("name");
            start.ArgumentList.Add(name);
        }
    }

    internal NameResult Apply(string id, string dir, string name)
    {
        try
        {
            if (!Valid(name)) return new(false, Rules);
            switch (id)
            {
                case "counter-strike-source":
                    if (CssProfile(dir) is not { } relative) return new(false, Describe(id).Detail);
                    RejectLink(dir);
                    var folder = dir;
                    foreach (var part in relative.Split('/', StringSplitOptions.RemoveEmptyEntries))
                        folder = Subfolder(folder, part, false);
                    EditText(folder, CssIni, t => SetKey(t, "SmartSteamEmu", "PersonaName", name, required: true),
                        legacy: true);
                    break;
                case "ut99":
                case "ut2004":
                    var system = Subfolder(dir, "System", false);
                    var ini = id == "ut99" ? "UnrealTournament.ini" : "UT2004.ini";
                    if (!File.Exists(Path.Combine(system, ini)) || !File.Exists(Path.Combine(system, "User.ini")))
                        return new(false, "INI fehlt · Spiel reparieren");
                    RejectLink(Path.Combine(system, ini));
                    EditText(system, "User.ini", t => SetKey(t, "DefaultPlayer", "Name", name), legacy: true);
                    EditText(system, ini, t => SetKey(t, "URL", "Name", name), legacy: true);
                    break;
                case "open1602":
                    EditText(Subfolder(roaming, "Open1602"), "settings.cfg", t => SetKey(t, null, "player_name", name));
                    break;
                case "reticulating-splines":
                    EditText(Subfolder(dir, "data"), "multiplayer-client.cfg", t => SetKey(t, "client", "name", Quote(name)));
                    break;
                case "duck-game":
                    EditText(dir, "SteamConfig.ini", t => SetKey(t, "Settings", "PlayerName", name, required: true),
                        legacy: true);
                    break;
                case "pummel-party":
                    var plugins = Subfolder(Subfolder(dir, "PummelParty_Data", false), "Plugins", false);
                    if (Directory.Exists(Path.Combine(plugins, "x86_64", "steam_settings")))
                        plugins = Subfolder(Subfolder(plugins, "x86_64", false), "steam_settings", false);
                    else if (!File.Exists(Path.Combine(plugins, "local_save.txt")) || Read(plugins, "local_save.txt").Length != 0)
                        return new(false, "Lokales Paketprofil fehlt");
                    EditText(Subfolder(plugins, "settings"), "account_name.txt", _ => name);
                    break;
                case "cdogs-sdl":
                    if (CustomFolder("XDG_CONFIG_HOME") || CustomFolder("CDOGS_CONFIG_DIR"))
                        return new(false, "Eigener C-Dogs-Konfigurationspfad");
                    EditText(Subfolder(roaming, "C-Dogs SDL"), "players.cnf", t => Dogs(t, name));
                    break;
                case "supertuxkart":
                    if (CustomFolder("SUPERTUXKART_SAVEDIR"))
                        return new(false, "Eigener SuperTuxKart-Speicherort");
                    if (!File.Exists(Path.Combine(roaming, "supertuxkart", "config-0.10", "players.xml")))
                        return new(false, "Zuerst lokales Profil im Spiel anlegen");
                    EditText(Subfolder(Subfolder(roaming, "supertuxkart", false), "config-0.10", false),
                        "players.xml", t => Kart(t, name));
                    break;
                case "rvgl":
                    ReVolt(dir, name);
                    break;
                case "blur":
                    RejectLink(dir);
                    if (Describe(id, dir).Mode != NameMode.File) return new(false, Describe(id, dir).Detail);
                    EditText(dir, "Driver", _ => name);
                    break;
                case "serious-sam-first-encounter":
                case "serious-sam-second-encounter":
                    if (File.Exists(Path.Combine(dir, "Players", "Player0.plr")))
                        Edit(Subfolder(dir, "Players", false), "Player0.plr", b => SeriousSam(b, name));
                    else
                        EditText(Subfolder(Subfolder(dir, "Data", false), "Var", false), "DefaultPlayer.var", _ => name);
                    break;
                default: return new(false, "Im Spiel einstellen");
            }
            return new(true, "Übernommen");
        }
        catch (InvalidDataException ex) { return new(false, ex.Message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or System.Text.Json.JsonException or System.Xml.XmlException or InvalidOperationException)
        {
            return new(false, "Profildatei gesperrt oder unbekannt");
        }
    }

    static bool CustomFolder(string key) => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key));
    static string Quote(string value) => "\"" + value + "\"";

    static string Subfolder(string dir, string child, bool create = true)
    {
        RejectLink(dir);
        var path = Path.Combine(dir, child);
        if (create) Directory.CreateDirectory(path);
        RejectLink(path);
        return path;
    }

    static void RejectLink(string path)
    {
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("Verknüpftes Profil übersprungen");
    }

    static byte[] Read(string dir, string file)
    {
        var path = Path.Combine(dir, file);
        if (!File.Exists(path)) return [];
        RejectLink(path);
        if (new FileInfo(path).Length > 4 * 1024 * 1024)
            throw new InvalidDataException("Unerwartete Profilgröße");
        return File.ReadAllBytes(path);
    }

    static void Edit(string dir, string file, Func<byte[], byte[]> transform)
    {
        string path = Path.Combine(dir, file);
        var exists = File.Exists(path);
        var original = Read(dir, file);
        var changed = transform(original);
        if (changed.AsSpan().SequenceEqual(original)) return;
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream) stream.Write(changed);
            if (!exists) File.Move(tmp, path);
            else
            {
                if (!Read(dir, file).AsSpan().SequenceEqual(original)) throw new IOException();
                var backup = path + ".lanlib.bak";
                if (!File.Exists(backup)) File.Copy(path, backup);
                File.Replace(tmp, path, null);
            }
        }
        finally { File.Delete(tmp); }
    }

    static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    static void EditText(string dir, string file, Func<string, string> change, bool legacy = false)
    {
        Edit(dir, file, bytes =>
        {
            // A byte-preserving mapping also handles ANSI Unreal files. Inserted names are ASCII.
            Encoding encoding = legacy ? Encoding.Latin1 : Utf8;
            int offset = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? 3 : 0;
            if (bytes.AsSpan().StartsWith(Encoding.Unicode.Preamble)) { encoding = Encoding.Unicode; offset = 2; }
            if (bytes.AsSpan().StartsWith(Encoding.BigEndianUnicode.Preamble)) { encoding = Encoding.BigEndianUnicode; offset = 2; }
            var input = encoding.GetString(bytes, offset, bytes.Length - offset);
            if (input.Contains('\0')) throw new InvalidDataException("Unbekanntes Textformat");
            var output = change(input);
            if (input == output) return bytes;
            return [..bytes[..offset], ..encoding.GetBytes(output)];
        });
    }

    static string SetKey(string text, string? section, string key, string value, bool required = false)
    {
        var nl = text.Contains("\r\n") || text.Length == 0 ? "\r\n" : "\n";
        var lines = text.Split('\n').ToList();
        bool active = section == null;
        int header = -1, match = -1;
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i].Trim();
            if (section != null && line.StartsWith('['))
            {
                active = line.Equals("[" + section + "]", StringComparison.OrdinalIgnoreCase);
                if (active) header = i;
            }
            int eq = line.IndexOf('=');
            if (!active || eq < 0 || !line[..eq].Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
            if (match >= 0) throw new InvalidDataException("Mehrdeutige Namensfelder");
            match = i;
        }
        if (match >= 0)
        {
            var line = lines[match];
            var split = line.IndexOf('=') + 1;
            while (split < line.Length && line[split] is ' ' or '\t') split++;
            var suffix = Regex.Match(line[split..], @"(?:[ \t]+[;#][^\r]*|[ \t]*)\r?$");
            lines[match] = line[..split] + value + suffix.Value;
            return string.Join('\n', lines);
        }
        if (required) throw new InvalidDataException($"Feld {key} im Profil nicht gefunden");
        var entry = key + "=" + value;
        if (header >= 0) lines[header] = lines[header].TrimEnd('\r') + nl + entry + (lines[header].EndsWith('\r') ? "\r" : "");
        else return text + (text.Length != 0 && !text.EndsWith('\n') ? nl : "") +
            (section == null ? "" : "[" + section + "]" + nl) + entry + nl;
        return string.Join('\n', lines);
    }
}
