using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LANlib;

public partial class MainWindow
{
    record History(bool Favorite = false, DateTimeOffset? Last = null, long Seconds = 0);
    record Personal(Dictionary<string, History> Games);
    Personal personal = new([]);
    string PersonalPath => Path.Combine(data, "library.json");
    readonly Dictionary<string, (Process Process, Installed App, long Tick)> sessions = [];
    string sort = "";
    bool descending;
    History Stats(Release r) => personal.Games.GetValueOrDefault(r.Game.Id) ?? new();
    bool IsFavorite(Release r) => Stats(r).Favorite;
    static string Duration(long seconds) => seconds < 60 ? $"{seconds} s" : $"{seconds / 3600} h {seconds / 60 % 60} min";
    static string LastPlayed(History entry) => entry.Last?.LocalDateTime.ToString("g") ?? "Noch nie";

    void LoadPersonal()
    {
        try { if (File.Exists(PersonalPath)) personal = Package.Read<Personal>(PersonalPath); }
        catch (Exception ex) { ShowError(ex); }
        Closed += (_, _) => UpdatePlaytime(true);
    }

    void SavePersonal()
    {
        try { Package.Write(PersonalPath, personal); }
        catch (Exception ex) { ShowError(ex); }
    }

    void TrackPlay(Installed app, string? profile = null)
    {
        var item = app.Release;
        var process = library.Play(app, profile);
        if (sessions.Remove(item.Game.Id, out var previous)) previous.Process.Dispose();
        sessions[item.Game.Id] = (process, app, Environment.TickCount64);
        personal.Games[item.Game.Id] = Stats(item) with { Last = DateTimeOffset.Now };
        SavePersonal();
        Render();
    }

    void UpdatePlaytime(bool close = false)
    {
        bool changed = false;
        foreach (var (id, session) in sessions.ToArray())
        {
            long seconds = (Environment.TickCount64 - session.Tick) / 1000;
            bool ended = close || session.Process.HasExited && !library.Running(session.App);
            if (!ended && seconds < 15) continue;
            var old = Stats(session.App.Release);
            personal.Games[id] = old with { Seconds = old.Seconds + seconds };
            if (ended) { sessions.Remove(id); session.Process.Dispose(); }
            else sessions[id] = (session.Process, session.App, session.Tick + seconds * 1000);
            changed = true;
        }
        if (!changed) return;
        SavePersonal();
        if (!close) Render();
    }

    void PersonalDetails(Release game, GameAction action)
    {
        var stats = Stats(game);
        PersonalMenu.Content = stats.Favorite ? "★  ⋯" : "☆  ⋯";
        PersonalMenu.Foreground = (Brush)FindResource(stats.Favorite ? "Gold" : "Mint");
        PersonalStats.Text = action == GameAction.Play ? Duration(stats.Seconds) : SpaceAfter(game, action);
        PersonalStats.ToolTip = $"Zuletzt gespielt · {LastPlayed(stats)}\nSpielzeit · {Duration(stats.Seconds)}";
        bool queued = Queued(game);
        if (queued) { ActionLabel.Text = active?.Game.Id == game.Game.Id ? "In Arbeit" : "Vorgemerkt"; ActionIcon.Text = "\uE823"; }
        MainAction.IsEnabled = !queued && !updateRequired && (job == null || queueRunning && action != GameAction.Play)
            && (online || action != GameAction.Download);
    }

    string SpaceAfter(Release game, GameAction action)
    {
        try
        {
            long free = library.FreeSpace - library.RequiredSpace(game, action == GameAction.Download);
            return free < 0 ? Size(-free) + " fehlen" : "Danach ca. " + Size(free) + " frei";
        }
        catch (IOException) { return ""; }
    }

    void OpenPersonal(object sender, RoutedEventArgs e)
    {
        if (selected is not { } game) return;
        var entry = Stats(game);
        OpenOverlay("Mein Spiel", 460, 530);
        AddParagraph(game.Game.Title);
        AddParagraph($"Zuletzt gespielt   ·   {LastPlayed(entry)}\nSpielzeit   ·   {Duration(entry.Seconds)}");
        ContentList.Children.Add(ActionButton(entry.Favorite ? "Aus Favoriten entfernen" : "Zu Favoriten hinzufügen", () =>
        {
            personal.Games[game.Game.Id] = Stats(game) with { Favorite = !entry.Favorite };
            SavePersonal(); CloseOverlay(this, e); Render();
        }, true));
        if (installed.ContainsKey(game.Game.Id))
            ContentList.Children.Add(ActionButton("Desktop-Verknüpfung erstellen", () =>
            {
                try { CreateShortcut(game); AddParagraph("Die Verknüpfung liegt auf dem Desktop."); }
                catch (Exception ex) { ShowError(ex); }
            }));
    }

    static void CreateShortcut(Release game)
    {
        Package.CheckPath(game.Game.Id);
        string title = string.Concat(game.Game.Title.Where(c => !Path.GetInvalidFileNameChars().Contains(c)));
        string folder = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string file = Path.Combine(folder, "LANlib – " + title[..Math.Min(90, title.Length)] + ".lnk");
        if (File.Exists(file)) throw new IOException("Eine gleichnamige Verknüpfung ist bereits vorhanden.");
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!;
        dynamic link = shell.CreateShortcut(file);
        link.TargetPath = Environment.ProcessPath!;
        link.WorkingDirectory = AppContext.BaseDirectory;
        link.Arguments = "--play " + game.Game.Id;
        link.Save();
    }

    public async Task Shortcut(string id)
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        if (prefs.Server != null) await Refresh();
        if (job != null || updateRequired || Overlay.IsVisible || Config.IsVisible || !installed.TryGetValue(id, out var app))
        {
            MessageBox.Show(this, "Dieses Spiel ist nicht installiert oder LANlib ist gerade beschäftigt.");
            return;
        }
        var game = catalog.Concat(archived).Append(app.Release).Where(r => r.Game.Id == id)
            .MaxBy(r => Version.Parse(r.Game.Version))!;
        OpenGame(game);
        if (NextAction(game) == GameAction.Play) Launch(this, new());
    }

    void ToggleLayout(object sender, RoutedEventArgs e)
    {
        try
        {
            // Preserve a saved external fingerprint even while the user is logged out.
            var stored = Package.Read<Preferences>(SettingsPath);
            Package.Write(SettingsPath, stored with { List = !prefs.List });
            prefs = prefs with { List = !prefs.List };
            Render();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    void SortByRating(object sender, RoutedEventArgs e)
    {
        if (sort != "Bewertung") { sort = "Bewertung"; descending = true; }
        else if (descending) descending = false;
        else sort = "";
        Render();
        LibraryScroll.ScrollToTop();
    }

    void RenderLibrary(List<Release> games)
    {
        visibleGames = games;
        TransferList.Children.Clear(); TableView.Children.Clear();
        bool transfers = tab == LibraryTab.Downloads;
        ConfigureBatchButton();
        LayoutToggle.Visibility = BatchButton.Visibility = Search.Visibility = FilterButton.Visibility = RatingSort.Visibility =
            transfers ? Visibility.Collapsed : Visibility.Visible;
        bool rated = sort == "Bewertung";
        RatingSort.Content = "★ Bewertung" + (rated ? descending ? " ↓" : " ↑" : "");
        RatingSort.Foreground = (Brush)FindResource(rated ? "Gold" : "Muted");
        RatingSort.ToolTip = !rated ? "Beste Bewertung zuerst" : descending ? "Niedrigste Bewertung zuerst" : "Standardsortierung wiederherstellen";
        BatchButton.IsEnabled = !updateRequired && (job == null || queueRunning);
        LayoutToggle.Content = prefs.List ? "Kacheln" : "Liste";
        if (transfers) { GameCount.Text = (pending.Count + (active != null ? 1 : 0)).ToString(); RenderQueue(); return; }
        if (!prefs.List) { foreach (var game in games) AddCard(game); return; }
        Grid Row()
        {
            var grid = new Grid();
            foreach (var width in new[] { 2.8, 1.65, 1.55, 1.1, 1.15, .85, 1.2 })
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width, GridUnitType.Star) });
            return grid;
        }
        string[] columns = ["Titel", "Status", "Bewertung", "Spieler", "Archiv", "Jahr", "Spielzeit"];
        string State(Release r) => Update(r) ? "Update" : NextAction(r) switch
        { GameAction.Play => "Installiert", GameAction.Install => "Heruntergeladen", _ => "Verfügbar" };
        IComparable Key(Release r) => sort switch {
            "Status" => State(r), "Spieler" => r.Details?.PlayersMax ?? 0, "Archiv" => r.Bytes,
            "Jahr" => r.Details?.Year ?? 0, "Spielzeit" => Stats(r).Seconds, _ => r.Game.Title };
        var header = Row();
        foreach (var column in columns)
        {
            var b = new Button { Content = column + (sort == column ? descending ? " ↓" : " ↑" : ""),
                Padding = new Thickness(2,7,2,7), FontSize = 13, Foreground = (Brush)FindResource("Mint") };
            if (column == "Bewertung") b.Click += SortByRating;
            else b.Click += (_, _) => { descending = sort == column && !descending; sort = column; Render(); };
            Grid.SetColumn(b, header.Children.Count); header.Children.Add(b);
        }
        TableView.Children.Add(header);
        IEnumerable<Release> ordered = sort == "" || rated ? games : descending ? games.OrderByDescending(Key) : games.OrderBy(Key);
        foreach (var r in ordered)
        {
            var row = Row();
            var votes = Ratings(r);
            foreach (var text in new[] { (IsFavorite(r) ? "★  " : "") + r.Game.Title, State(r),
                votes.Length > 0 ? $"★ {Score(votes)}" : "–",
                r.Details?.PlayersMax?.ToString() ?? "–", Size(r.Bytes), r.Details?.Year?.ToString() ?? "–", Duration(Stats(r).Seconds) })
            {
                var cell = new TextBlock { Text = text, Margin = new Thickness(7,11,4,11), FontSize = 13,
                    TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = text,
                    TextAlignment = row.Children.Count == 0 ? TextAlignment.Left : TextAlignment.Center };
                if (row.Children.Count == 2)
                {
                    cell.Foreground = (Brush)FindResource(votes.Length > 0 ? "Gold" : "Muted");
                    cell.ToolTip = RatingLabel(votes);
                }
                Grid.SetColumn(cell, row.Children.Count); row.Children.Add(cell);
            }
            var button = new Button { Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(0), Margin = new Thickness(0,3,0,0), Background = (Brush)FindResource("Panel") };
            button.Click += (_, _) => OpenGame(r);
            TableView.Children.Add(button);
        }
    }
}
