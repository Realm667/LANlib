using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace LANlib;

public partial class MainWindow
{
    void OpenStorage(object sender, RoutedEventArgs e) => ShowStorage(null);

    async void PrepareOne(Release game)
    {
        if (job != null) return;
        CloseOverlay(this, new());
        await RunQueue([game], false, true);
    }

    async void ShowStorage(string? focus)
    {
        if (job != null) return;
        OpenOverlay("Speicher verwalten", false);
        int session = overlayId;
        AddParagraph("Lese Bestand …");
        try
        {
            var disk = await Task.Run(() => library.Storage(catalog.Concat(library.LocalArchives())));
            if (session != overlayId) return;
            ContentList.Children.Clear();
            AddParagraph($"{Size(library.FreeSpace)} frei   ·   {Size(disk.Sum(d => d.ArchiveBytes))} in Archiven und Downloads");
            if (focus != null) ContentList.Children.Add(ActionButton("Alle Spiele anzeigen", () => ShowStorage(null)));
            var rows = disk.Where(d => focus == null || d.Id == focus).ToArray();
            if (rows.Length == 0) AddParagraph("Keine lokalen Spieldaten.");
            foreach (var row in rows)
            {
                AddParagraph(row.Title + (row.App == null ? row.Saved == null ? "" : "   ·   Sicherung" :
                    $"   ·   installiert, ca. {Size(row.App.Release.Expanded)}"));
                foreach (var files in row.Files.GroupBy(f => f.Hash))
                {
                    bool complete = files.Any(f => f.Complete);
                    string name = row.App?.Release.Hash == files.Key ? "Installation" :
                        catalog.FirstOrDefault(g => g.Hash == files.Key)?.Game.Version ?? files.Key[..8];
                    string info = complete ? CopyHint(files.Key) : "Unvollständig oder beschädigt";
                    AddParagraph($"{name}   ·   {Size(files.Sum(f => f.Bytes))}   ·   {info}");
                    ContentList.Children.Add(ActionButton(complete ? "Archiv entfernen" : "Reste entfernen",
                        () => RemoveFiles(row, Removal.Archive, files.Key)));
                }
                var actions = new WrapPanel();
                if (row.App != null)
                    actions.Children.Add(ActionButton("Deinstallieren", () => RemoveFiles(row, Removal.Installation)));
                actions.Children.Add(ActionButton("Vollständig entfernen …", () => ConfirmFull(row)));
                ContentList.Children.Add(actions);
                ContentList.Children.Add(new Separator { Margin = new Thickness(0, 0, 0, 16) });
            }
        }
        catch (Exception ex) { if (session == overlayId) AddParagraph(ex.GetBaseException().Message); }
    }

    string CopyHint(string hash) => peers?.OtherCopies(hash) switch
    {
        null => "P2P-Quellen unbekannt",
        0 => "Keine weitere vollständige P2P-Quelle bekannt",
        int n => $"Weitere vollständige P2P-Quellen: {n}"
    };

    void ConfirmFull(DiskGame row)
    {
        OpenOverlay(row.Title, false);
        AddParagraph("Installation, Archive und Teil-Downloads entfernen. Externe Spielstände bleiben unberührt.");
        var erase = new CheckBox { Content = "Auch deklarierte Spielstände, Einstellungen und Sicherung löschen",
            Foreground = System.Windows.Media.Brushes.White, Margin = new Thickness(0, 8, 0, 20) };
        ContentList.Children.Add(erase);
        ContentList.Children.Add(ActionButton("Weiter …", () => RemoveFiles(row, Removal.Everything, erase: erase.IsChecked == true)));
    }

    async void RemoveFiles(DiskGame row, Removal mode, string? hash = null, bool erase = false)
    {
        if (job != null) return;
        bool removeApp = mode != Removal.Archive && row.App != null;
        var files = row.Files.Where(f => mode != Removal.Installation && (hash == null || hash == f.Hash)).ToArray();
        string text = row.Title + "\n";
        if (removeApp) text += "Das Spiel wird deinstalliert. Nicht deklarierte Dateien im Installationsordner gehen verloren.\n";
        if (erase) text += "Auch gespeicherte Spielstände und Einstellungen werden endgültig gelöscht.\n";
        else if (removeApp) text += "Deklarierte Spielstände und Einstellungen werden gesichert.\n";
        else if (mode == Removal.Archive) text += "Die Installation bleibt erhalten. Ohne Archiv ist keine Offline-Reparatur möglich.\n";
        if (files.Length != 0) text += $"Archivdaten entfernen und {Size(files.Sum(f => f.Bytes))} freigeben.\n";
        foreach (var file in files.Where(f => f.Complete)) text += CopyHint(file.Hash) + "\n";
        if (MessageBox.Show(this, text + "Fortfahren?", "Speicher verwalten", MessageBoxButton.YesNo,
            MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes || job != null) return;
        using var busy = new CancellationTokenSource();
        job = busy;
        Overlay.IsEnabled = false;
        try
        {
            await Task.Run(() => library.Remove(row, mode, erase, hash));
            if (peers != null) await peers.Announce();
        }
        catch (Exception e) { ShowError(e); }
        finally
        {
            job = null;
            Overlay.IsEnabled = true;
            Render();
            ShowStorage(null);
        }
    }
}
