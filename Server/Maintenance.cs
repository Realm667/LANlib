using LANlib;
using System.IO.Compression;
using System.Text.Json;

sealed class Maintenance(Catalog catalog, NetworkHub hub) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        catalog.Log("Server", "LANlib " + Updates.Current + " gestartet");
        var retry = DateTime.MinValue;
        try
        {
            while (!token.IsCancellationRequested)
            {
                _ = hub.Status(); // Also expire inactive PCs when no administrator is connected.
                catalog.FlushEvents();
                if (DateTime.UtcNow >= retry && catalog.Ready && catalog.BackupDue && catalog.Imports().Length == 0)
                {
                    retry = DateTime.UtcNow.AddMinutes(15);
                    await catalog.Backup(token);
                }
                await Task.Delay(3000, token);
            }
        }
        finally { catalog.FlushEvents(); }
    }
}

partial class Catalog
{
    record Notice(DateTimeOffset Time, string Kind, string Text);
    readonly object logLock = new();
    readonly string logPath = Path.Combine(data, "events.json");
    readonly string backups = Path.Combine(data, "backups");
    Queue<Notice>? notices;
    bool logDirty;
    int backupRunning;
    internal volatile string BackupStatus = "Noch keine Sicherung";
    string Today => Path.Combine(backups, $"LANlib-{DateTime.Now:yyyy-MM-dd}.zip");
    internal bool BackupDue => !File.Exists(Today);

    internal void Log(string kind, string text)
    {
        lock (logLock)
        {
            if (notices == null)
            {
                try { notices = File.Exists(logPath) ? new(Package.Read<Notice[]>(logPath).TakeLast(299)) : new(); }
                catch (Exception) { notices = new(); }
            }
            notices.Enqueue(new(DateTimeOffset.Now, kind, text[..Math.Min(text.Length, 320)]));
            while (notices.Count > 300) notices.Dequeue();
            logDirty = true;
        }
    }

    internal void FlushEvents()
    {
        lock (logLock)
        {
            if (!logDirty) return;
            try { Package.Write(logPath, notices); logDirty = false; }
            catch (Exception ex) { Console.Error.WriteLine(ex.Message); }
        }
    }

    string[] Snapshots() => Directory.Exists(backups) && !Linked(backups)
        ? Directory.GetFiles(backups, "LANlib-????-??-??.zip").OrderDescending().ToArray() : [];

    internal void MapTools(RouteGroupBuilder admin)
    {
        if (Snapshots().FirstOrDefault() is {} latest)
            BackupStatus = "Letzte Sicherung · " + File.GetLastWriteTime(latest).ToString("g");
        admin.MapGet("/events", () =>
        {
            lock (logLock) return Results.Json(notices?.Reverse().ToArray() ?? []);
        });
        admin.MapPost("/backup", async (HttpContext context) => await Backup(context.RequestAborted)
            ? Results.Ok() : Results.Text(BackupStatus, statusCode: 409));
        admin.MapGet("/backups", () => Results.Json(Snapshots().Select(Path.GetFileName)));
        admin.MapGet("/backups/{name}", IResult (string name) =>
        {
            var path = Snapshots().FirstOrDefault(p => Path.GetFileName(p) == name);
            if (path == null || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return Results.NotFound();
            return Results.File(path, "application/zip", name);
        });
        admin.MapPost("/wizard", (Func<HttpContext, Task<IResult>>)CreatePackage)
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(256L * 1024 * 1024 * 1024));
    }

    internal async Task<bool> Backup(CancellationToken token)
    {
        if (!Ready || Interlocked.Exchange(ref backupRunning, 1) != 0) return false;
        Interlocked.Increment(ref ManagementWrites);
        var tmp = Path.Combine(backups, Guid.NewGuid().ToString("N") + ".tmp");
        BackupStatus = "Sicherung läuft …";
        try
        {
            if (!Directory.Exists(root) || Linked(backups)) throw new IOException();
            Directory.CreateDirectory(backups);
            var snapshot = Files;
            await using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                async Task Add(string path, string name)
                {
                    if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new IOException();
                    using var input = File.OpenRead(path);
                    using var target = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
                    await input.CopyToAsync(target, token);
                }
                using (var config = zip.CreateEntry("server.json").Open())
                    await JsonSerializer.SerializeAsync(config, new { packageRoot = root, lancade = LancadeEnabled }, Package.Json, token);
                foreach (var name in new[] { "network.json", "versions.json" })
                {
                    var path = Path.Combine(data, name);
                    if (File.Exists(path)) await Add(path, name);
                }
                foreach (var entry in snapshot.Values)
                {
                    string side = Sidecar.Folder(entry.Path);
                    if (!AllowedPackage(entry.Path) || Linked(side)) throw new IOException();
                    var prefix = "games/" + Path.GetRelativePath(root, side).Replace('\\','/') + "/";
                    await Add(Sidecar.Xml(entry.Path), prefix + "metadata.xml");
                    foreach (var file in Directory.EnumerateFiles(side).Where(p => Sidecar.ImageName(Path.GetFileName(p))))
                        await Add(file, prefix + Path.GetFileName(file));
                }
            }
            token.ThrowIfCancellationRequested();
            if (snapshot != Files || Linked(backups) || Imports().Length > 0) throw new IOException();
            File.Move(tmp, Today, true);
            foreach (var obsolete in Snapshots().Skip(7)) File.Delete(obsolete);
            BackupStatus = "Letzte Sicherung · " + DateTime.Now.ToString("g");
            Log("Sicherung", $"{snapshot.Count} Pakete · Metadaten, Bilder und Einstellungen gesichert");
            return true;
        }
        catch (Exception ex)
        {
            BackupStatus = "Sicherung fehlgeschlagen · Speicher und Zugriffsrechte prüfen";
            Log("Fehler", BackupStatus);
            Console.Error.WriteLine(ex.Message);
            return false;
        }
        finally
        {
            Interlocked.Decrement(ref ManagementWrites);
            Interlocked.Exchange(ref backupRunning, 0);
            try { if (!Linked(backups)) File.Delete(tmp); } catch (Exception) { }
        }
    }
}
