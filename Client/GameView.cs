using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace LANlib;

public partial class MainWindow
{
    string? galleryKey;
    int galleryGeneration;
    bool galleryOnline, galleryIncomplete;
    Border? currentThumb;
    Image? coverThumb;

    void BackClick(object sender, RoutedEventArgs e) => ReturnToLibrary();

    void GameKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || GameView.Visibility != Visibility.Visible ||
            Config.Visibility == Visibility.Visible || Overlay.Visibility == Visibility.Visible) return;
        ReturnToLibrary();
        e.Handled = true;
    }

    void ReturnToLibrary()
    {
        ShowLibrary();
        Render();
    }

    void ShowLibrary()
    {
        if (GameView.Visibility != Visibility.Visible) return;
        ResetGameplay();
        GameView.Visibility = Visibility.Collapsed;
        LibraryView.Visibility = Visibility.Visible;
        galleryGeneration++;
        galleryKey = null;
        galleryIncomplete = false;
        Thumbnails.Children.Clear();
        currentThumb = null;
        coverThumb = null;
        GameArt.Source = room;
    }

    void ManageGame(object sender, RoutedEventArgs e) => ShowStorage(selected?.Game.Id);
    void PreloadGame(object sender, RoutedEventArgs e)
    {
        if (selected is { } game && online) PrepareOne(game);
    }

    void OpenWebsite(object sender, RoutedEventArgs e)
    {
        if (selected?.Details?.Website is not { } link || !Sidecar.IsWebsite(link)) return;
        OpenLink(link);
    }

    void OpenLink(string link)
    {
        try { Process.Start(new ProcessStartInfo(link) { UseShellExecute = true }); }
        catch (Exception ex) { ShowError(ex); }
    }

    static string? PlayerRange(GameDetails? meta) => (meta?.PlayersMin, meta?.PlayersMax) switch
    {
        (int a, int b) when a == b => $"{a} Spieler",
        (int a, int b) => $"{a}–{b} Spieler",
        (int a, null) => $"Ab {a} Spielern",
        (null, int b) => $"Bis zu {b} Spieler",
        _ => null
    };

    void MetadataRow(Panel section, string label, string value, Brush? accent = null)
    {
        var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.Children.Add(new TextBlock { Text = label, FontSize = 14, TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("Muted") });
        var text = new TextBlock { Text = value, FontSize = 14, TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Right, Margin = new Thickness(8, 0, 0, 0) };
        if (accent != null) text.Foreground = accent;
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        section.Children.Add(row);
    }

    void GameMetadata(GameDetails? meta)
    {
        GameFacts.Children.Clear();
        MetadataRow(GameFacts, "Genre", string.IsNullOrWhiteSpace(meta?.Genre) ? "Offen" : meta.Genre);
        MetadataRow(GameFacts, "Erscheinungsjahr", meta?.Year?.ToString() ?? "Offen");
        MetadataRow(GameFacts, "Spielerzahl", PlayerRange(meta) ?? "Offen");
        Modes.Children.Clear();
        foreach (var (label, flag) in new (string, bool?)[]
        {
            ("Koop", meta?.Coop), ("PvP", meta?.Pvp), ("Teamspiel", meta?.Team),
            ("Jeder gegen jeden", meta?.FreeForAll), ("Spielserver", meta?.GameServer),
            ("Controller", meta?.Controller), ("Internet nötig", meta?.Internet)
        })
            MetadataRow(Modes, label, flag switch { true => "Ja", false => "Nein", _ => "Offen" },
                (Brush)FindResource(flag == true ? "Mint" : "Muted"));
    }

    void Details()
    {
        if (GameView.Visibility != Visibility.Visible || selected is not { } game) return;
        var meta = game.Details;
        installed.TryGetValue(game.Game.Id, out var local);
        bool update = Update(game);
        bool cached = File.Exists(library.Archive(game));
        GameTitle.Text = (meta?.Favorite == true ? "★  " : "") + game.Game.Title;
        ShowInstallation(InstallationBadge, local != null);
        Tagline.Text = update && local != null ? $"Update erforderlich   {local.Release.Game.Version}  →  {game.Game.Version}" :
            (local == null && cached ? "Vorgeladen   ·   " : "Version ") + game.Game.Version;
        GameMetadata(meta);
        Description.Text = string.IsNullOrWhiteSpace(meta?.Description) ? game.Game.Notes : meta.Description;
        About.Visibility = string.IsNullOrWhiteSpace(Description.Text) ? Visibility.Collapsed : Visibility.Visible;
        ArchiveSize.Text = Size(game.Bytes);
        InstallSize.Text = Size(game.Expanded);
        PackageDate.Text = DateOnly.TryParse(meta?.Date, out var date) ? date.ToString("dd.MM.yyyy") : "Offen";
        ShowGameplay(game);
        WebsiteButton.Visibility = Sidecar.IsWebsite(meta?.Website ?? "") ? Visibility.Visible : Visibility.Collapsed;
        MainAction.Content = update && local != null ? "Aktualisieren" : local == null ? "Installieren" : "▶   Spielen";
        MainAction.IsEnabled = !updateRequired && job == null && (online || local != null && !update || cached);
        Repair.Visibility = Reset.Visibility = local != null && !update ? Visibility.Visible : Visibility.Collapsed;
        Repair.IsEnabled = Reset.IsEnabled = GameStorage.IsEnabled = job == null;
        LoadArchive.Visibility = online && !cached ? Visibility.Visible : Visibility.Collapsed;
        LoadArchive.IsEnabled = job == null;

        var key = ArtKey(game, "0");
        if (galleryKey == key && (galleryOnline || !online))
        {
            var tile = Picture(game);
            if (coverThumb != null) coverThumb.Source = tile;
            if (coverThumb == null || currentThumb?.Child == coverThumb) GameArt.Source = tile;
            return;
        }
        galleryKey = key;
        galleryOnline = online;
        LoadGallery(game, ++galleryGeneration);
    }

    void GallerySizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged)
        {
            double railWidth = Math.Clamp(e.NewSize.Width * .2, 120, 194);
            GalleryRail.Width = railWidth;
            GalleryFrame.Height = Math.Clamp((e.NewSize.Width - railWidth) * 9 / 16, 260, 470);
        }
        GalleryFrame.Clip = new RectangleGeometry(new Rect(e.NewSize), 12, 12);
    }

    async void LoadGallery(Release game, int generation)
    {
        Thumbnails.Children.Clear();
        ThumbnailScroll.ScrollToTop();
        galleryIncomplete = false;
        currentThumb = null;
        coverThumb = null;
        GameArt.Source = Picture(game);
        MediaCaption.Text = "Titelgrafik";
        int count = game.Details?.Screenshots.Length ?? 0;
        GalleryStatus.Text = count == 0 ? "Keine Screenshots hinterlegt." : "Screenshots werden geladen …";
        GalleryStatus.Visibility = Visibility.Visible;
        coverThumb = AddThumbnail(GameArt.Source, "Titelgrafik").Image;
        if (count == 0) return;

        var screenshots = Enumerable.Range(1, count).Select(i => AddThumbnail(null, $"Screenshot {i}")).ToArray();
        int available = 0;
        for (int i = 0; i < count; i++)
        {
            var art = await LoadImage(game, (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (generation != galleryGeneration) return;
            if (art == null) continue;
            screenshots[i].Image.Source = art;
            screenshots[i].Button.IsEnabled = true;
            available++;
        }
        galleryIncomplete = available < count;
        GalleryStatus.Visibility = galleryIncomplete ? Visibility.Visible : Visibility.Collapsed;
        GalleryStatus.Text = online ? $"{available} von {count} Screenshots verfügbar." :
            $"{available} von {count} Screenshots lokal verfügbar.";
    }

    (Image Image, Button Button) AddThumbnail(ImageSource? source, string title)
    {
        var image = new Image { Source = source, Stretch = Stretch.UniformToFill };
        var border = new Border { Child = image, BorderThickness = new Thickness(2), Background = (Brush)FindResource("Panel"),
            CornerRadius = new CornerRadius(5), Height = 55, Padding = new Thickness(2) };
        var tile = new StackPanel();
        tile.Children.Add(border);
        tile.Children.Add(new TextBlock { Text = title, FontSize = 11, TextAlignment = TextAlignment.Center,
            Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(2, 4, 2, 4) });
        var button = new Button { Content = tile, ToolTip = title, Margin = new Thickness(0, 0, 0, 7),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(2), IsEnabled = source != null };
        void Select()
        {
            if (currentThumb != null) currentThumb.BorderBrush = null;
            currentThumb = border;
            if (!GameplayPlayer.IsVisible) border.BorderBrush = (Brush)FindResource("Mint");
            GameArt.Source = image.Source;
            MediaCaption.Text = title;
        }
        button.Click += (_, _) =>
        {
            EndGameplay();
            Select();
        };
        if (currentThumb == null) Select();
        Thumbnails.Children.Add(button);
        return (image, button);
    }
}
