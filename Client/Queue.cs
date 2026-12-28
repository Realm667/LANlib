using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LANlib;

public partial class MainWindow
{
    record Order(Release Item, bool Download);
    readonly List<Order> pending = [];
    readonly List<string> failures = [];
    bool queuePaused, pauseCurrent, queueRunning;
    List<Release> visibleGames = [];

    bool Queued(Release r) => active?.Game.Id == r.Game.Id || pending.Any(o => o.Item.Game.Id == r.Game.Id);

    void Enqueue(IEnumerable<Release> games, bool download)
    {
        if (updateRequired || job != null && !queueRunning) return;
        foreach (var item in games)
            if (cache?.Visible(item.Game.Id) != false && !Queued(item) && NextAction(item) == (download ? GameAction.Download : GameAction.Install))
                pending.Add(new(item, download));
        RunNext();
        Render();
    }

    void RunNext()
    {
        if (job != null) return;
        queueRunning = false;
        while (!queuePaused && !updateRequired && pending.Count > 0)
        {
            var order = pending[0];
            pending.RemoveAt(0);
            if (NextAction(order.Item) == GameAction.Play || order.Download && File.Exists(library.Archive(order.Item))) continue;
            if (catalog.Any(r => CatalogCache.Newer(r, order.Item)) ||
                !order.Download && !File.Exists(library.Archive(order.Item)))
            {
                failures.Add(order.Item.Label + " · Paket fehlt oder wurde inzwischen aktualisiert.");
                continue;
            }
            if (order.Download && (!online || !catalog.Any(r => r.Hash == order.Item.Hash)))
            {
                failures.Add(order.Item.Label + " · Paket aktuell nicht erreichbar.");
                continue;
            }
            queueRunning = true;
            StartJob(order.Item, false, order.Download);
            return;
        }
        Render();
        if (failures.Count == 0) return;
        var errors = string.Join("\n", failures.Take(10));
        failures.Clear();
        MessageBox.Show(this, errors, "Nicht abgeschlossene Aufträge", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    void PauseClick(object sender, RoutedEventArgs e)
    {
        if (job == null || !queueRunning) return;
        queuePaused = pauseCurrent = true;
        PauseJob.IsEnabled = false;
        job.Cancel();
    }

    string Forecast(IEnumerable<Release> games, bool download)
    {
        try
        {
            var items = games.ToList();
            long bytes = items.Sum(r => library.RequiredSpace(r, download));
            long free = library.FreeSpace - bytes;
            return $"{items.Count} gewählt   ·   Bedarf {Size(bytes)}   ·   " +
                (free < 0 ? $"{Size(-free)} fehlen" : $"danach ca. {Size(free)} frei");
        }
        catch (Exception) { return "Speicherprognose nicht verfügbar"; }
    }

    void SelectBatch(object sender, RoutedEventArgs e)
    {
        OpenOverlay("Mehrere Spiele auswählen");
        var choices = visibleGames.Where(r => !Queued(r) && NextAction(r) != GameAction.Play)
            .Select(r => (Game: r, Download: NextAction(r) == GameAction.Download, Box: new CheckBox {
                Content = r.Game.Title, Margin = new Thickness(4, 6, 0, 6), Foreground = Brushes.White
            })).ToList();
        if (choices.Count == 0) { AddParagraph("Keine weiteren Spiele in dieser Ansicht verfügbar."); return; }
        foreach (var group in choices.GroupBy(c => c.Download))
        {
            bool download = group.Key;
            var rows = group.ToArray();
            var selectAll = ActionButton(download ? "Alle Downloads auswählen" : "Alle Installationen auswählen", () =>
            {
                bool check = rows.Any(c => c.Box.IsChecked != true);
                foreach (var row in rows) row.Box.IsChecked = check;
            });
            ContentList.Children.Add(selectAll);
            foreach (var row in rows) ContentList.Children.Add(row.Box);
            var info = new TextBlock { Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0,6,0,10) };
            Release[] Chosen() => rows.Where(c => c.Box.IsChecked == true).Select(c => c.Game).ToArray();
            var start = ActionButton(download ? "Auswahl herunterladen" : "Auswahl installieren", () =>
            {
                CloseOverlay(this, new());
                Enqueue(Chosen(), download);
                ShowLibrary(); tab = LibraryTab.Downloads; Search.Clear(); Render();
            }, true);
            void UpdateSelection()
            {
                var chosen = Chosen();
                info.Text = download && !online ? "Für Downloads bitte den Server verbinden." : Forecast(chosen, download);
                start.IsEnabled = chosen.Length > 0 && (!download || online);
            }
            foreach (var row in rows)
                row.Box.Click += (_, _) => UpdateSelection();
            selectAll.Click += (_, _) => UpdateSelection();
            UpdateSelection();
            ContentList.Children.Add(info);
            ContentList.Children.Add(start);
        }
    }

    void RenderQueue()
    {
        if (active != null) TransferList.Children.Add(new TextBlock {
            Text = "Aktiv   ·   " + active.Label, Foreground = (Brush)FindResource("Mint"), Margin = new Thickness(0,4,0,14) });
        if (pending.Count == 0 && !queuePaused) return;
        if (queuePaused) TransferList.Children.Add(new TextBlock { Text = "Warteschlange pausiert", Margin = new Thickness(0,0,0,10), Foreground = (Brush)FindResource("Gold") });
        var pause = ActionButton(queuePaused ? "Fortsetzen" : "Nach diesem Auftrag pausieren", () =>
        {
            queuePaused = !queuePaused;
            RunNext(); Render();
        });
        pause.IsEnabled = !pauseCurrent && !updateRequired && (job == null || queueRunning);
        TransferList.Children.Add(pause);
        foreach (var order in pending)
        {
            var row = new DockPanel();
            void Button(string text, Action action, bool enabled = true)
            {
                var control = ActionButton(text, action);
                control.IsEnabled = enabled;
                control.Padding = new Thickness(11,6,11,6);
                DockPanel.SetDock(control, Dock.Right);
                row.Children.Add(control);
            }
            Button("Entfernen", () => { pending.Remove(order); if (pending.Count == 0) queuePaused = false; Render(); });
            Button("↑ Zuerst", () => { pending.Remove(order); pending.Insert(0, order); Render(); }, pending[0] != order);
            row.Children.Add(new TextBlock { Text = (order.Download ? "Download" : "Installation") + "   ·   " + order.Item.Label,
                TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0,5,8,0) });
            TransferList.Children.Add(row);
        }
    }
}
