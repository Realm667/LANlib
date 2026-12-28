using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LANlib;

public partial class MainWindow
{
    void OpenStorage(object sender, RoutedEventArgs e) => ShowStorage(null);

    async void ShowStorage(string? focus)
    {
        if (job != null) return;
        OpenOverlay("Speicher verwalten", maxHeight: 780, maxWidth: 1000);
        int session = overlayId;
        AddParagraph("Lese Bestand …");
        try
        {
            var (disk, versions, free) = await Task.Run(() =>
            {
                var releases = catalog.Concat(library.LocalArchives()).ToArray();
                return (library.Storage(releases).Where(row => cache?.Visible(row.Id) != false).ToArray(), releases.DistinctBy(r => r.Hash)
                    .ToDictionary(r => r.Hash, r => r.Game.Version), library.FreeSpace);
            });
            if (session != overlayId) return;
            ContentList.Children.Clear();
            RenderStorage(disk, versions, free, focus);
        }
        catch (Exception ex)
        {
            if (session != overlayId) return;
            ContentList.Children.Clear();
            AddParagraph(ex.GetBaseException().Message);
        }
    }

    static bool IsSetup(DiskGame row) => row.Id.StartsWith("runtime-", StringComparison.Ordinal);

    TextBlock StorageLabel(string text, string? color = null, double size = 14, bool right = false) => new()
    {
        Text = text, FontSize = size, Foreground = color == null ? Foreground : (Brush)FindResource(color),
        TextAlignment = right ? TextAlignment.Right : TextAlignment.Left,
        TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
    };

    static Grid StorageLine(FrameworkElement title, FrameworkElement status, FrameworkElement expanded,
        FrameworkElement archives, FrameworkElement actions)
    {
        var line = new Grid { Margin = new Thickness(12, 8, 12, 8) };
        void Column(FrameworkElement cell, double? width = null)
        {
            Grid.SetColumn(cell, line.ColumnDefinitions.Count);
            line.ColumnDefinitions.Add(new ColumnDefinition
                { Width = width.HasValue ? new GridLength(width.Value) : new GridLength(1, GridUnitType.Star) });
            line.Children.Add(cell);
        }
        Column(title);
        Column(status, 114);
        Column(expanded, 94);
        Column(archives, 94);
        Column(actions, 104);
        return line;
    }

    void RenderStorage(DiskGame[] disk, Dictionary<string, string> versions, long free, string? focus)
    {
        var summary = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        if (focus != null)
        {
            var all = ActionButton("Alle Pakete", () => ShowStorage(null));
            all.Margin = new Thickness(0);
            DockPanel.SetDock(all, Dock.Right);
            summary.Children.Add(all);
        }
        summary.Children.Add(StorageLabel($"{Size(free)} frei    ·    {Size(disk.Sum(d => d.ArchiveBytes))} in Archiven und Downloads", "Muted", 15));
        OverlayHeader.Children.Add(summary);
        var rows = disk.Where(d => focus == null || d.Id == focus).ToArray();
        if (rows.Length == 0) AddParagraph("Keine lokalen Spieldaten.");
        foreach (var group in rows.GroupBy(IsSetup).OrderBy(g => g.Key))
        {
            var heading = new DockPanel { Margin = new Thickness(0, 0, 0, 7) };
            string title = group.Key ? "Windows-Komponenten" : "Spiele";
            heading.Children.Add(new TextBlock { Text = $"{title}   ·   {group.Count()}", Style = (Style)FindResource("Heading"),
                Foreground = (Brush)FindResource(group.Key ? "Gold" : "Mint") });
            heading.Children.Add(StorageLabel($"{Size(group.Sum(d => d.ArchiveBytes))} Archivdaten", "Muted", right: true));
            ContentList.Children.Add(heading);
            if (group.Key)
            {
                var hint = StorageLabel("Du entfernst hier nur lokale Pakete. Installierte Windows-Komponenten bleiben erhalten.", "Muted");
                hint.TextWrapping = TextWrapping.Wrap;
                hint.Margin = new Thickness(0, 0, 0, 9);
                ContentList.Children.Add(hint);
            }
            var table = new StackPanel();
            table.Children.Add(new Border { Background = (Brush)FindResource("Line"), CornerRadius = new CornerRadius(8, 8, 0, 0),
                Child = StorageLine(StorageLabel("Titel / Version"), StorageLabel("Lokaler Status"),
                    StorageLabel("Entpackt", right: true), StorageLabel("Archive", right: true), StorageLabel("Aktionen", right: true)) });
            foreach (var row in group) AddStorageRow(table, row, versions, focus != null);
            ContentList.Children.Add(new Border { Child = table, Margin = new Thickness(0, 0, 0, 22),
                Background = new SolidColorBrush(Color.FromRgb(17, 16, 40)), CornerRadius = new CornerRadius(8) });
        }
    }

    void AddStorageRow(Panel table, DiskGame row, Dictionary<string, string> versions, bool expanded)
    {
        var app = row.App?.Release;
        var name = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        var title = StorageLabel(row.Title, size: 15);
        title.ToolTip = row.Title;
        title.TextWrapping = TextWrapping.Wrap;
        title.LineHeight = 20;
        title.MaxHeight = 40;
        title.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        title.FontWeight = FontWeights.Bold;
        name.Children.Add(title);
        var hashes = row.Files.Select(f => f.Hash).Distinct().ToArray();
        var version = app?.Game.Version ?? (hashes.Length == 1 ? versions.GetValueOrDefault(hashes[0]) : null)
            ?? row.Saved?.Release.Game.Version;
        if (version != null || hashes.Length > 1)
            name.Children.Add(StorageLabel(version ?? $"{hashes.Length} Archivversionen", "Muted", 13));
        bool complete = row.Files.Any(f => f.Complete);
        var (status, color) = row switch
        {
            { App: not null } => (IsSetup(row) ? "Setup bereit" : "Installiert", "Green"),
            _ when complete => IsSetup(row) ? ("Nur Archiv", "Muted") : ("Heruntergeladen", "Gold"),
            { Saved: not null } => ("Sicherung", "Muted"),
            _ => ("Unvollständig", "Gold")
        };
        var details = new StackPanel { Margin = new Thickness(12, 0, 12, 8), Visibility = Visibility.Collapsed };
        var toggle = new Button { Content = "Details  ▾", FontSize = 14, Padding = new Thickness(9, 6, 9, 6),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, ToolTip = row.Title };
        void Toggle()
        {
            bool open = details.Visibility != Visibility.Visible;
            if (open && details.Children.Count == 0) FillStorageDetails(details, row, versions);
            details.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            toggle.Content = open ? "Details  ▴" : "Details  ▾";
        }
        toggle.Click += (_, _) =>
        {
            Toggle();
            if (details.Visibility == Visibility.Visible) details.BringIntoView();
        };
        if (expanded) Toggle();
        var line = StorageLine(name, StorageLabel(status, color),
            StorageLabel(app != null ? "≈ " + Size(app.Expanded) : "–", right: true),
            StorageLabel(hashes.Length > 0 ? Size(row.ArchiveBytes) : "–", right: true), toggle);
        table.Children.Add(new Border { Child = line, BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = (Brush)FindResource("Line") });
        table.Children.Add(details);
    }

    void FillStorageDetails(Panel details, DiskGame row, Dictionary<string, string> versions)
    {
        foreach (var files in row.Files.GroupBy(f => f.Hash))
        {
            bool complete = files.Any(f => f.Complete);
            string version = row.App?.Release.Hash == files.Key ? row.App.Release.Game.Version
                : versions.GetValueOrDefault(files.Key) ?? files.Key[..8];
            var archive = new DockPanel();
            var remove = ActionButton(complete ? "Archiv entfernen" : "Reste entfernen",
                () => RemoveFiles(row, Removal.Archive, files.Key));
            remove.Margin = new Thickness(12, 4, 0, 4);
            remove.Padding = new Thickness(12, 6, 12, 6);
            DockPanel.SetDock(remove, Dock.Right);
            archive.Children.Add(remove);
            var info = StorageLabel($"{version}   ·   {Size(files.Sum(f => f.Bytes))}   ·   " +
                (complete ? CopyHint(files.Key) : "Unvollständig oder beschädigt"), complete ? "Muted" : "Gold");
            info.TextWrapping = TextWrapping.Wrap;
            archive.Children.Add(info);
            details.Children.Add(archive);
        }
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        if (row.App != null)
            actions.Children.Add(IsSetup(row)
                ? ActionButton("Setup entfernen", () => RemoveFiles(row, Removal.Installation))
                : ActionButton("Deinstallieren", () => ConfirmUninstall(row)));
        var full = ActionButton("Vollständig entfernen …", () => ConfirmFull(row));
        full.Foreground = new SolidColorBrush(Color.FromRgb(255, 172, 179));
        actions.Children.Add(full);
        foreach (Button button in actions.Children)
        {
            button.Margin = new Thickness(8, 5, 0, 4);
            button.Padding = new Thickness(12, 6, 12, 6);
        }
        details.Children.Add(actions);
    }

    string CopyHint(string hash) => peers?.OtherCopies(hash) switch
    {
        null => "P2P-Quellen unbekannt",
        0 => "Keine weitere vollständige P2P-Quelle bekannt",
        int n => $"Weitere vollständige P2P-Quellen: {n}"
    };

    void ConfirmUninstall(DiskGame row)
    {
        if (row.App == null || job != null) return;
        var release = row.App.Release;
        var package = row.Files.FirstOrDefault(f => f.Hash == release.Hash && f.Complete);
        OpenOverlay("Spiel deinstallieren");
        AddParagraph($"{row.Title}   ·   Version {release.Game.Version}");
        AddParagraph("Die Installation wird entfernt. LANlib sichert deklarierte Spielstände und Einstellungen. Andere Dateien im Installationsordner gehen verloren.");
        RadioButton? delete = null;
        if (package != null)
        {
            RadioButton Option(string title, bool selected)
            {
                var button = new RadioButton { Content = title, IsChecked = selected, Foreground = Brushes.White,
                    Margin = new Thickness(0, 0, 0, 12), VerticalContentAlignment = VerticalAlignment.Center };
                ContentList.Children.Add(button);
                return button;
            }
            Option("Paket behalten und später offline installieren", true);
            delete = Option($"Paket löschen und {Size(package.Bytes)} zusätzlich freigeben", false);
            AddParagraph(CopyHint(package.Hash));
        }
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        actions.Children.Add(ActionButton("Abbrechen", () => ShowStorage(row.Id)));
        actions.Children.Add(ActionButton("Deinstallieren", () => ApplyRemoval(row,
            delete?.IsChecked == true ? Removal.InstallationAndArchive : Removal.Installation), true));
        OverlayFooter.Children.Add(actions);
    }

    void ConfirmFull(DiskGame row)
    {
        OpenOverlay(row.Title);
        AddParagraph(IsSetup(row)
            ? "Lokale Setup-Dateien, Archive und Teil-Downloads entfernen. Die Windows-Komponente bleibt erhalten."
            : "Installation, Archive und Teil-Downloads entfernen. Externe Spielstände bleiben unberührt.");
        var erase = new CheckBox { Content = IsSetup(row) ? "Auch lokale Einstellungen und Sicherung löschen"
            : "Auch deklarierte Spielstände, Einstellungen und Sicherung löschen",
            Foreground = Brushes.White, Margin = new Thickness(0, 8, 0, 20) };
        ContentList.Children.Add(erase);
        ContentList.Children.Add(ActionButton("Weiter …", () => RemoveFiles(row, Removal.Everything, erase: erase.IsChecked == true)));
    }

    void RemoveFiles(DiskGame row, Removal mode, string? hash = null, bool erase = false)
    {
        if (job != null) return;
        bool removeApp = mode != Removal.Archive && row.App != null;
        var files = row.Files.Where(f => mode != Removal.Installation && (hash == null || hash == f.Hash)).ToArray();
        string text = row.Title + "\n";
        if (IsSetup(row))
        {
            if (removeApp) text += "Die entpackten Setup-Dateien werden entfernt.\n";
            if (erase) text += "Lokale Einstellungen und Sicherung werden endgültig gelöscht.\n";
            text += "Die Windows-Komponente bleibt erhalten.\n";
        }
        else
        {
            if (removeApp) text += "Das Spiel wird deinstalliert. Nicht deklarierte Dateien im Installationsordner gehen verloren.\n";
            if (erase) text += "Auch gespeicherte Spielstände und Einstellungen werden endgültig gelöscht.\n";
            else if (removeApp) text += "Deklarierte Spielstände und Einstellungen werden gesichert.\n";
            else if (mode == Removal.Archive) text += "Die Installation bleibt erhalten. Ohne Archiv ist keine Offline-Reparatur möglich.\n";
        }
        if (files.Length != 0) text += $"Archivdaten entfernen und {Size(files.Sum(f => f.Bytes))} freigeben.\n";
        foreach (var file in files.Where(f => f.Complete)) text += CopyHint(file.Hash) + "\n";
        if (MessageBox.Show(this, text + "Fortfahren?", "Speicher verwalten", MessageBoxButton.YesNo,
            MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        ApplyRemoval(row, mode, hash, erase);
    }

    async void ApplyRemoval(DiskGame row, Removal mode, string? hash = null, bool erase = false)
    {
        if (job != null) return;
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
