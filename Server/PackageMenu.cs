using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using LANlib;

public partial class ServerWindow
{
    void GameMenuOpened(object sender, RoutedEventArgs args)
    {
        var menu = (ContextMenu)sender;
        menu.Tag = null;
        if (menu.PlacementTarget is DataGridRow { Item: Choice { Info: PackageInfo item } } &&
            catalog?.Files.TryGetValue(item.Hash, out var entry) == true)
            menu.Tag = entry;
        else menu.IsOpen = false;
    }

    // Keep the clicked row independent of the checkboxes used for preloads.
    void OnPackage(object sender, Action<Entry> action)
    {
        try
        {
            if (sender is not MenuItem { Parent: ContextMenu { Tag: Entry entry } } ||
                catalog?.Files.GetValueOrDefault(entry.Info.Hash) != entry)
                throw new IOException("Der Katalog wurde geändert. Bitte erneut auswählen.");
            action(entry);
        }
        catch (Exception ex) { Hint.Text = ex.Message; }
    }

    void EditPackage(object sender, RoutedEventArgs e) => OnPackage(sender, Edit);
    void RevealPackage(object sender, RoutedEventArgs e) => OnPackage(sender, entry =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{entry.Path}\"")));
    void OpenSideFolder(object sender, RoutedEventArgs e) => OnPackage(sender, entry =>
    {
        var folder = Sidecar.Folder(entry.Path);
        if (!Directory.Exists(folder)) throw new IOException("Side-Ordner fehlt.");
        Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
    });
    void CopyPackagePath(object sender, RoutedEventArgs e) => OnPackage(sender, entry =>
    {
        Clipboard.SetText(entry.Path);
        Hint.Text = "Paketpfad kopiert.";
    });
    void DeletePackage(object sender, RoutedEventArgs e) => OnPackage(sender, ConfirmDelete);

    async void ConfirmDelete(Entry entry)
    {
        if (catalog is not { } source) return;
        var targets = source.VersionsOf(entry);
        var paths = string.Join("\n\n", targets.Select(t => t.Path + "\n" + Sidecar.Folder(t.Path)));
        var question = $"„{entry.Info.Game.Title}“ vollständig vom Server löschen?\n\n" +
            $"Alle aufgeführten Archive und Side-Ordner samt Inhalt werden endgültig gelöscht.\n\n{paths}\n\n" +
            "Lokale Kopien auf den Clients bleiben erhalten.";
        if (MessageBox.Show(this, question, "Spiel löschen", MessageBoxButton.YesNo, MessageBoxImage.Warning,
            MessageBoxResult.No) != MessageBoxResult.Yes || source != catalog) return;
        try
        {
            Packages.IsEnabled = Power.IsEnabled = false;
            Hint.Text = "Spiel wird gelöscht …";
            await Task.Run(() => source.DeleteGame(entry, targets));
            Hint.Text = $"„{entry.Info.Game.Title}“ vom Server gelöscht.";
            Render();
        }
        catch (Exception ex)
        {
            Hint.Text = ex.Message;
            MessageBox.Show(this, ex.Message, "Löschen", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { Packages.IsEnabled = Power.IsEnabled = true; }
    }
}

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
