using LANlib;
using System.IO.Compression;
using System.Text.Json;

static class CopyChecks
{
    static byte[] Archive(string id, string version, int extraBytes = 0)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        {
            using (var manifest = zip.CreateEntry(Package.Manifest).Open())
                JsonSerializer.Serialize(manifest, new Game(id, id, version, "probe.exe"), Package.Json);
            using var payload = zip.CreateEntry("probe.exe", CompressionLevel.NoCompression).Open();
            payload.Write("payload-0123456789"u8);
            if (extraBytes > 0) payload.Write(new byte[extraBytes]);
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
        using (var stream = new MemoryStream(Archive("large", "1.0.0", Release.BlockSize + 1024)))
        {
            var steps = new List<PackageProgress>();
            var result = Catalog.InspectCopy("large.lanlib.zip", stream, default, steps.Add);
            Check(steps[0].Percent == 0 && steps[^1].Percent == 100 &&
                steps.All(s => s.Total == result.Bytes + result.Expanded && !s.Indeterminate) &&
                steps.Any(s => s.Phase == "ZIP prüfen" && s.Percent > 0) &&
                steps.Any(s => s.Phase == "SHA-256 prüfen" && s.Bytes > result.Expanded && s.Percent < 100) &&
                steps.Zip(steps.Skip(1)).All(pair => pair.First.Bytes <= pair.Second.Bytes),
                "ZIP- und SHA-256-Fortschritt durchgehend von 0 bis 100 Prozent");
        }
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
            Check(catalog.Imports() is [{ FileName: "probe.lanlib.zip", Phase: "Kopieren",
                Bytes: 40, Indeterminate: true, Label: "" }], "Kopie mit Dateigröße ohne geschätzte Prozentzahl");
            Check(catalog.Files.Count == 0 && !File.Exists(history) && !Directory.Exists(Sidecar.Folder(path))
                && catalog.Errors.Length == 0, "Kopierpause ohne Import oder Fehlalarm");
            writer.Write(first.AsSpan(40));
            writer.Flush();
            File.WriteAllBytes(Path.Combine(folder, "other.lanlib.zip"), Archive("other", "1.0.0"));
            await Wait(() => catalog.Imports() is { Length: 2 } rows &&
                rows.Any(r => r.FileName == "probe.lanlib.zip" && r.Bytes == first.Length) &&
                rows.Any(r => r.FileName == "other.lanlib.zip"), "Zwei Importe und Größenänderungen live sichtbar");
            await Wait(() => catalog.Ready && catalog.Current().Any(g => g.Game.Id == "other"),
                "Unabhängiges Paket wird während der Kopie importiert");
            Check(catalog.Files.Count == 1 && !Directory.Exists(Sidecar.Folder(path)) &&
                !File.ReadAllText(history).Contains("probe") && catalog.Errors.Length == 0,
                "Auch vollständige ZIP bleibt bei offenem Schreibzugriff gesperrt");
        }
        await Wait(() => catalog.Files.Count == 2 && !catalog.IsPending(path), "Automatischer Import nach Freigabe");
        Check(catalog.Imports().Length == 0, "Fertige Pakete verschwinden aus dem Fortschrittsbereich");
        var revision = catalog.Revision;
        var original = File.ReadAllText(Sidecar.Xml(path));
        var versions = File.ReadAllText(history);
        void Unchanged(string label) => Check(catalog.Revision == revision && catalog.IsPending(path) &&
            catalog.Current().Any(g => g.Game.Id == "probe" && g.Game.Version == "1.0.0") &&
            File.ReadAllText(Sidecar.Xml(path)) == original && File.ReadAllText(history) == versions, label);

        File.WriteAllBytes(path, update[..^24]);
        await Wait(() => catalog.Errors.Any(s => s.Contains("unvollständig")), "Abgebrochene Kopie erkannt");
        Check(catalog.Imports().Length == 0, "Fehler bleibt nicht als aktiver Import stehen");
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
        var components = Directory.CreateDirectory(Path.Combine(folder, "components")).FullName;
        var setup = Path.Combine(components, "runtime-test.lanlib.zip");
        var misplaced = Path.Combine(components, "game.lanlib.zip");
        File.WriteAllBytes(setup, Archive("runtime-test", "1.0.0"));
        File.WriteAllBytes(misplaced, Archive("misplaced", "1.0.0"));
        await Wait(() => catalog.Current().Any(g => g.Game.Id == "runtime-test") &&
            catalog.Errors.Any(e => e.Contains("nur Windows-Komponenten")), "Nur Komponenten im Setup-Ordner zugelassen");
        Check(!catalog.Current().Any(g => g.Game.Id == "misplaced"), "Falsch abgelegtes Spiel bleibt außerhalb des Katalogs");
        File.Delete(misplaced);
        await catalog.StopAsync(default);
        using var restarted = new Catalog(folder, root, TimeSpan.FromSeconds(15));
        await restarted.StartAsync(default);
        await Wait(() => restarted.Ready && restarted.Current().Any(g => g.Game.Id == "runtime-test"),
            "Komponenten überstehen einen Katalogneustart");
        var entry = restarted.Files.Values.Single(e => e.Info.Game.Id == "runtime-test");
        restarted.DeleteGame(entry, [entry]);
        Check(!File.Exists(setup) && !Directory.Exists(Sidecar.Folder(setup)) && File.Exists(path),
            "Komponente mit Side-Ordner separat entfernt");
        await restarted.StopAsync(default);
    }
}
