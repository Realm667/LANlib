using LANlib;

partial class Catalog
{
    readonly object catalogLock = new();

    public Entry[] VersionsOf(Entry entry) => Files.Values
        .Where(e => e.Info.Game.Id == entry.Info.Game.Id).OrderBy(e => e.Path).ToArray();

    static void CheckSideFolder(DirectoryInfo folder)
    {
        var pending = new Stack<DirectoryInfo>();
        pending.Push(folder);
        while (pending.TryPop(out var dir))
        {
            foreach (var child in dir.EnumerateFileSystemInfos())
            {
                if (child.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("Verknüpfung im Side-Ordner gefunden. Bitte prüfen: " + child.FullName);
                if (child is DirectoryInfo subdir) pending.Push(subdir);
                else
                {
                    if (child.Attributes.HasFlag(FileAttributes.ReadOnly))
                        throw new IOException("Schreibgeschützte Datei im Side-Ordner: " + child.FullName);
                    using var check = File.Open(child.FullName, FileMode.Open, FileAccess.Read, FileShare.None);
                }
            }
        }
    }

    public void DeleteGame(Entry entry, Entry[] confirmed)
    {
        lock (catalogLock)
        {
            var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            if (!Ready || !confirmed.Contains(entry) || !confirmed.SequenceEqual(VersionsOf(entry)))
                throw new IOException("Katalog geändert. Bitte das Spiel erneut auswählen.");
            foreach (var target in confirmed)
            {
                var file = new FileInfo(target.Path);
                var side = new DirectoryInfo(Sidecar.Folder(file.FullName));
                if ((!string.Equals(file.DirectoryName, directory, StringComparison.OrdinalIgnoreCase) && !ManagedPath(file.FullName)) ||
                    !file.Name.EndsWith(".lanlib.zip", StringComparison.OrdinalIgnoreCase) ||
                    IsPending(target.Path) || !file.Exists || file.Length != target.Info.Bytes || file.LastWriteTimeUtc != target.Modified ||
                    (file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.ReadOnly)) != 0 ||
                    side.Exists && side.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("Pfad oder Paket wurde geändert. Bitte den Katalog prüfen.");
                if (side.Exists) CheckSideFolder(side);
            }

            // Explicit deletion must not be undone by the next automatic fetch.
            if (confirmed.Any(t => ManagedPath(t.Path))) EnableLancade(false);
            // Stage on the same volume. A locked archive must not cost the game its metadata.
            string staging = Path.Combine(directory, ".lanlib-delete-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            var restore = new Stack<Action>();
            try
            {
                foreach (var target in confirmed)
                {
                    var archive = Path.Combine(staging, Path.GetFileName(target.Path));
                    File.Move(target.Path, archive);
                    restore.Push(() => File.Move(archive, target.Path));
                    var side = Sidecar.Folder(target.Path);
                    if (!Directory.Exists(side)) continue;
                    Directory.Move(side, Sidecar.Folder(archive));
                    restore.Push(() => Directory.Move(Sidecar.Folder(archive), side));
                }
                var remaining = new Dictionary<string, Entry>(Files);
                foreach (var target in confirmed) remaining.Remove(target.Info.Hash);
                Package.Write(index, remaining);
                Files = remaining;
                Revision = Guid.NewGuid().ToString("N");
            }
            catch
            {
                var failed = false;
                foreach (var undo in restore)
                    try { undo(); } catch { failed = true; }
                if (failed) throw new IOException("Nicht vollständig wiederhergestellt. Bitte prüfen: " + staging);
                Directory.Delete(staging);
                throw;
            }
            finally { RefreshMetadata(); }
            try { Directory.Delete(staging, true); }
            catch (Exception ex) { throw new IOException($"Aus dem Katalog entfernt. Restdaten in {staging}\n{ex.Message}", ex); }
        }
    }
}
