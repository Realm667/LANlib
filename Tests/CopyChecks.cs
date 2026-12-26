using LANlib;
using System.IO.Compression;
using System.Text.Json;

static class CopyChecks
{
    static byte[] Archive(string id, string version)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        {
            using (var manifest = zip.CreateEntry(Package.Manifest).Open())
                JsonSerializer.Serialize(manifest, new Game(id, id, version, "probe.exe"), Package.Json);
            using var payload = zip.CreateEntry("probe.exe", CompressionLevel.NoCompression).Open();
            payload.Write("payload-0123456789"u8);
        }
        return buffer.ToArray();
    }

    static void Check(bool success, string label)
    {
        if (!success) throw new Exception(label);
        Console.WriteLine("OK  " + label);
    }

    static async Task Wait(Func<bool> done, string label)
    {
        for (int i = 0; i < 100 && !done(); i++) await Task.Delay(100);
        Check(done(), label);
    }

    public static async Task Run(string root)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "games")).FullName;
        var path = Path.Combine(folder, "probe.lanlib.zip");
        var history = Path.Combine(root, "versions.json");
        var first = Archive("probe", "1.0.0");
        var update = Archive("probe", "2.0.0");
        using var catalog = new Catalog(folder, root, TimeSpan.FromSeconds(15));
        using (var writer = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite))
        {
            writer.Write(first.AsSpan(0, 40));
            writer.Flush();
            await catalog.StartAsync(default);
            await Wait(() => catalog.IsPending(path), "Teilkopie beim Serverstart erkannt");
            await Task.Delay(3200);
            Check(catalog.Files.Count == 0 && !File.Exists(history) && !Directory.Exists(Sidecar.Folder(path))
                && catalog.Errors.Length == 0, "Kopierpause ohne Import oder Fehlalarm");
            writer.Write(first.AsSpan(40));
            writer.Flush();
            File.WriteAllBytes(Path.Combine(folder, "other.lanlib.zip"), Archive("other", "1.0.0"));
            await Wait(() => catalog.Ready && catalog.Current().Any(g => g.Game.Id == "other"),
                "Unabhängiges Paket wird während der Kopie importiert");
            Check(catalog.Files.Count == 1 && !Directory.Exists(Sidecar.Folder(path)) &&
                !File.ReadAllText(history).Contains("probe") && catalog.Errors.Length == 0,
                "Auch vollständige ZIP bleibt bei offenem Schreibzugriff gesperrt");
        }
        await Wait(() => catalog.Files.Count == 2 && !catalog.IsPending(path), "Automatischer Import nach Freigabe");
        var revision = catalog.Revision;
        var original = File.ReadAllText(Sidecar.Xml(path));
        var versions = File.ReadAllText(history);
        void Unchanged(string label) => Check(catalog.Revision == revision && catalog.IsPending(path) &&
            catalog.Current().Any(g => g.Game.Id == "probe" && g.Game.Version == "1.0.0") &&
            File.ReadAllText(Sidecar.Xml(path)) == original && File.ReadAllText(history) == versions, label);

        File.WriteAllBytes(path, update[..^24]);
        await Wait(() => catalog.Errors.Any(s => s.Contains("unvollständig")), "Abgebrochene Kopie erkannt");
        Unchanged("Katalog, Versionshistorie und Metadaten bleiben erhalten");
        var broken = update.ToArray();
        broken[broken.AsSpan().IndexOf("payload-"u8)] ^= 1;
        File.WriteAllBytes(path, broken);
        await Wait(() => catalog.Errors.Any(s => s.Contains("CRC")), "Fehlende Nutzdaten trotz voller Größe erkannt");
        Unchanged("Beschädigtes Update wird nicht verteilt");
        var timestamp = File.GetLastWriteTimeUtc(path);
        File.WriteAllBytes(path, update);
        File.SetLastWriteTimeUtc(path, timestamp);
        await Wait(() => !catalog.IsPending(path) && catalog.Revision != revision && catalog.Errors.Length == 0 &&
            catalog.Current().Any(g => g.Game.Id == "probe" && g.Game.Version == "2.0.0"),
            "Fortsetzung mit gleicher Größe und Zeit wird ohne Neustart übernommen");
        await catalog.StopAsync(default);
    }
}
