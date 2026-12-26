using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace LANlib;

public sealed partial class GameNames
{
    static string Dogs(string text, string name)
    {
        if (text.Length == 0) text = """{"Version":4,"PlayerTemplates":[]}""";
        if (JsonNode.Parse(text) is not JsonObject root || root["Version"]?.GetValue<int>() is not (>= 1 and <= 4)
            || root["PlayerTemplates"] is not JsonArray templates)
            throw new InvalidDataException("Unbekannte C-Dogs-Vorlagen");
        if (templates.Count == 0)
        {
            // Mirror the game's default first player (Jones). Other slots keep their game defaults.
            root["Version"] = 4;
            templates.Add(new JsonObject
            {
                ["Name"] = name, ["Face"] = "Jones", ["Skin"] = "f4944cff",
                ["Body"] = "5050a0ff", ["Arms"] = "5050a0ff", ["Legs"] = "5050a0ff", ["Feet"] = "5050a0ff",
                ["Hair"] = "00000000", ["Facehair"] = "00000000", ["Hat"] = "00000000", ["Glasses"] = "00000000"
            });
        }
        else
        {
            if (templates[0] is not JsonObject first || first["Name"]?.GetValue<string>() is not { } old)
                throw new InvalidDataException("Erste C-Dogs-Vorlage fehlt");
            if (old == name) return text;
            first["Name"] = name;
        }
        return root.ToJsonString();
    }

    static string Kart(string text, string name)
    {
        using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        var root = XElement.Load(reader, LoadOptions.SetLineInfo);
        var current = root.Element("current")?.Attribute("player");
        if (root.Name != "players" || current == null || current.Value == "")
            throw new InvalidDataException("Lokales Profil im Spiel auswählen");
        var players = root.Elements("player").ToList();
        var active = players.Where(p => (string?)p.Attribute("name") == current.Value).ToList();
        if (active.Count != 1 || players.Except(active).Any(p =>
                string.Equals((string?)p.Attribute("name"), name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Profil nicht eindeutig oder Name belegt");
        var player = active[0];
        if ((string?)player.Attribute("guest") is "true" or "1" ||
            (string?)player.Attribute("saved-session") is "true" or "1" ||
            (string?)player.Attribute("saved-user") is not (null or "" or "0") ||
            !string.IsNullOrEmpty((string?)player.Attribute("saved-token")) ||
            (string?)player.Attribute("last-was-online") is "true" or "1" ||
            !string.IsNullOrEmpty((string?)player.Attribute("last-online-name")))
            throw new InvalidDataException("Im Spiel ein lokales Offline-Profil wählen");
        if (current.Value == name) return text;
        // Only replace the two values. Keep all other XML, including game-specific escaping, byte-for-byte.
        var lines = text.Split('\n');
        if (lines.Any(line => line.TrimEnd('\r').Contains('\r')))
            throw new InvalidDataException("Unbekanntes Profilformat");
        foreach (var attribute in new[] { current, player.Attribute("name")! }.OrderByDescending(a => ((IXmlLineInfo)a).LinePosition))
        {
            var pos = (IXmlLineInfo)attribute;
            var line = lines[pos.LineNumber - 1];
            var match = Regex.Match(line[(pos.LinePosition - 1)..], "^" + attribute.Name + "=\"([^\"]*)\"");
            if (!match.Success) throw new InvalidDataException("Unbekanntes Profilformat");
            var value = match.Groups[1];
            int i = pos.LinePosition - 1 + value.Index;
            lines[pos.LineNumber - 1] = line[..i] + name + line[(i + value.Length)..];
        }
        return string.Join('\n', lines);
    }

    static void ReVolt(string dir, string name)
    {
        const string select = "Zuerst ein RVGL-Standardprofil wählen";
        if (!Directory.Exists(Path.Combine(dir, "profiles"))) throw new InvalidDataException(select);
        var profiles = Subfolder(dir, "profiles", false);
        var config = Utf8.GetString(File.Exists(Path.Combine(profiles, "rvgl.ini"))
            ? Read(profiles, "rvgl.ini")
            : Read(dir, "rvgl.ini"));
        var match = Regex.Match(config, @"(?im)^[ \t]*DefaultProfile[ \t]*=[ \t]*""?([^""\r\n]+)");
        var selected = match.Groups[1].Value.Trim();
        var candidates = new DirectoryInfo(profiles).EnumerateDirectories()
            .Where(d => !d.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
                (selected == "" || d.Name.Equals(selected, StringComparison.OrdinalIgnoreCase)) &&
                File.Exists(Path.Combine(d.FullName, "profile.ini"))).Take(2).ToList();
        if (candidates.Count != 1) throw new InvalidDataException(select);
        EditText(candidates[0].FullName, "profile.ini", t => SetKey(t, null, "PlayerName1", Quote(name), required: true));
    }

    static byte[] SeriousSam(byte[] data, string name)
    {
        // PLC4 stores two length-prefixed strings, a 16-byte GUID and 32 bytes of appearance data.
        const string invalid = "Unbekanntes Spielerprofil · im Spiel benennen";
        if (data.Length < 60 || !data.AsSpan(0, 4).SequenceEqual("PLC4"u8)) throw new InvalidDataException(invalid);
        var length = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
        if (length < 0 || length > data.Length - 60 ||
            BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(8 + length)) != data.Length - 60 - length)
            throw new InvalidDataException(invalid);
        var bytes = Encoding.ASCII.GetBytes(name);
        byte[] result = [..data[..8], ..bytes, ..data[(8 + length)..]];
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(4), bytes.Length);
        return result;
    }
}
