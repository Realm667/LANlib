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
    readonly List<(ImageSource Image, string Caption)> gallery = [];
    int imageIndex;

    void BackClick(object sender, RoutedEventArgs e)
    {
        if (Overlay.IsVisible) CloseOverlay(sender, e);
        if (Config.IsVisible) Dismiss(sender, e);
        ReturnToLibrary();
    }

    void GameKey(object sender, KeyEventArgs e)
    {
        if (GameView.Visibility != Visibility.Visible ||
            Config.Visibility == Visibility.Visible || Overlay.Visibility == Visibility.Visible) return;
        if (GalleryFrame.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Escape) CloseGallery(sender, e);
            else if (GameplayPlayer.Visibility == Visibility.Collapsed && e.Key is Key.Left or Key.Right)
                StepImage(e.Key == Key.Left ? PreviousImage : NextImage, e);
            else return;
        }
        else if (e.Key == Key.Escape) ReturnToLibrary();
        else return;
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
        HideMedia();
        GameView.Visibility = Visibility.Collapsed;
        LibraryView.Visibility = Visibility.Visible;
        galleryGeneration++;
        galleryKey = null;
        galleryIncomplete = false;
        Thumbnails.Children.Clear();
        gallery.Clear();
        Cover.Background = null;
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

    void ResizeDetails(object sender, SizeChangedEventArgs e)
    {
        bool narrow = e.NewSize.Width < 810;
        bool shortView = e.NewSize.Height < 530;
        bool spacious = e.NewSize.Width > 1100 && e.NewSize.Height > 660;
        StorageIcon.Visibility = CheckIcon.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        int gap = narrow ? 16 : 28;
        Summary.Margin = new Thickness(0, 0, gap, 0);
        ModePanel.Padding = new Thickness(gap, 0, 0, 0);
        GameTitle.FontSize = narrow || shortView ? 28 : spacious ? 46 : 38;
        ModesHeading.FontSize = AboutHeading.FontSize = MediaHeading.FontSize = narrow || shortView ? 21 : spacious ? 28 : 24;
        Description.FontSize = narrow || shortView ? 14 : spacious ? 17 : 15;
        Description.LineHeight = shortView ? 19 : spacious ? 26 : 22;
        Modes.SetValue(TextBlock.FontSizeProperty, spacious ? 16d : 14d);
        FactsBar.SetValue(TextBlock.FontSizeProperty, narrow ? 15d : 18d);
        FactsBar.Margin = new Thickness(0, shortView ? 8 : 15, 0, shortView ? 8 : 15);
        GameFooter.Margin = new Thickness(0, shortView ? 8 : 16, 0, 0);
        GameFooter.Padding = new Thickness(0, shortView ? 7 : 12, 0, 0);
    }

    void DescriptionChanged(object sender, ScrollChangedEventArgs e) =>
        More.Visibility = Synopsis.ScrollableHeight > 0 ? Visibility.Visible : Visibility.Collapsed;

    void ReadMore(object sender, RoutedEventArgs e)
    {
        OpenOverlay("Über das Spiel");
        AddParagraph(Description.Text);
    }

    void ReadImportantInfo(object sender, RoutedEventArgs e)
    {
        if (selected is not { } game) return;
        var text = game.Details?.ImportantInfo;
        if (string.IsNullOrWhiteSpace(text)) return;
        OpenOverlay("Wichtige Information", maxHeight: 490, maxWidth: 570);
        OverlayHeader.Children.Add(new TextBlock
        {
            Text = game.Game.Title, Foreground = (Brush)FindResource("Gold"), FontWeight = FontWeights.Bold,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12)
        });
        ContentList.Children.Add(new TextBlock
        {
            Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 15, LineHeight = 21,
            Margin = new Thickness(0, 0, 10, 0)
        });
    }

    void GameMetadata(GameDetails? meta)
    {
        ImportantButton.Visibility = string.IsNullOrWhiteSpace(meta?.ImportantInfo)
            ? Visibility.Collapsed : Visibility.Visible;
        GameFacts.Text = string.Join(" · ", new[] { meta?.Year?.ToString(), meta?.Genre?.Replace(", ", " · ") }
            .Where(s => !string.IsNullOrWhiteSpace(s)));
        Players.Text = (meta?.PlayersMin, meta?.PlayersMax) switch
        {
            (int a, int b) when a == b => $"{a} im LAN",
            (int a, int b) => $"{a}–{b} im LAN",
            (int a, null) => $"Ab {a} im LAN",
            (null, int b) => $"Bis {b} im LAN",
            _ => "Offen"
        };
        Modes.Children.Clear();
        foreach (var (label, flag) in new (string, bool?)[]
        {
            ("Koop", meta?.Coop), ("Controller", meta?.Controller), ("Internet nötig", meta?.Internet),
            ("Spielserver", meta?.GameServer), ("PvP", meta?.Pvp), ("Teamspiel", meta?.Team),
            ("Jeder gegen jeden", meta?.FreeForAll)
        })
        {
            var row = new Grid { VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(new TextBlock { Text = label, Foreground = (Brush)FindResource("Muted") });
            var value = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right,
                FontFamily = (FontFamily)FindResource("Strong"), FontWeight = FontWeights.Bold,
                Text = flag switch { true => "Ja", false => "Nein", _ => "Offen" } };
            if (flag != false) value.Foreground = (Brush)FindResource(flag == true ? "Mint" : "Muted");
            row.Children.Add(value);
            Modes.Children.Add(new Border { Child = row, BorderBrush = (Brush)FindResource("Line"),
                BorderThickness = new Thickness(0, Modes.Children.Count == 0 ? 0 : 1, 0, 0) });
        }
    }

    void Details()
    {
        if (GameView.Visibility != Visibility.Visible || selected is not { } game) return;
        var meta = game.Details;
        installed.TryGetValue(game.Game.Id, out var local);
        bool update = Update(game);
        bool cached = File.Exists(library.Archive(game));
        bool needsUpdate = update && local != null;
        var title = needsUpdate ? new[] { game.Game.Title } : game.Game.Title.Split(" – ", 2);
        GameTitle.Text = (meta?.Favorite == true ? "★  " : "") + title[0];
        GameTitle.ToolTip = game.Game.Title;
        ShowInstallation(InstallationBadge, local != null);
        InstallationBadge.Text = "●  " + InstallationBadge.Text;
        var edition = title.Length == 2 ? title[1].ToUpperInvariant() + "  ·  " : "";
        var prefix = local == null && cached ? "Vorgeladen   ·   " : edition == "" ? "VERSION  " : "";
        Tagline.Text = needsUpdate ? $"Update erforderlich   {local!.Release.Game.Version}  →  {game.Game.Version}" :
            edition + prefix + game.Game.Version;
        GameMetadata(meta);
        Description.Text = string.IsNullOrWhiteSpace(meta?.Description) ? game.Game.Notes : meta.Description;
        if (string.IsNullOrWhiteSpace(Description.Text)) Description.Text = "Keine Beschreibung hinterlegt.";
        ArchiveSize.Text = Size(game.Bytes);
        InstallSize.Text = Size(game.Expanded);
        PackageDate.Text = DateOnly.TryParse(meta?.Date, out var date) ? date.ToString("dd.MM.yyyy") : "Offen";
        ShowGameplay(game);
        WebsiteButton.Visibility = Sidecar.IsWebsite(meta?.Website ?? "") ? Visibility.Visible : Visibility.Collapsed;
        (ActionLabel.Text, ActionIcon.Text) = local == null ? ("Installieren", "\uE896") :
            update ? ("Aktualisieren", "\uE895") : ("Spielen", "\uE768");
        MainAction.IsEnabled = !updateRequired && job == null && (online || local != null && !update || cached);
        Repair.Visibility = Reset.Visibility = local != null && !update ? Visibility.Visible : Visibility.Collapsed;
        Repair.IsEnabled = Reset.IsEnabled = GameStorage.IsEnabled = job == null;
        LoadArchive.Visibility = online && !cached ? Visibility.Visible : Visibility.Collapsed;
        LoadArchive.IsEnabled = job == null;

        var key = ArtKey(game, "0");
        var tile = images.ContainsKey(key) || images.ContainsKey(ArtKey(game, "logo")) ? Picture(game) : room;
        Cover.Background = new ImageBrush(tile) { Stretch = Stretch.Uniform };
        if (galleryKey == key && (galleryOnline || !online))
        {
            gallery[0] = (tile, "Titelgrafik");
            if (imageIndex == 0) GameArt.Source = tile;
            return;
        }
        if (GameplayPlayer.Visibility != Visibility.Visible) HideMedia();
        galleryKey = key;
        galleryOnline = online;
        LoadGallery(game, tile, ++galleryGeneration);
    }

    async void LoadGallery(Release game, ImageSource cover, int generation)
    {
        Thumbnails.Children.Clear();
        gallery.Clear();
        gallery.Add((cover, "Titelgrafik"));
        imageIndex = 0;
        GameArt.Source = cover;
        galleryIncomplete = false;
        int count = game.Details?.Screenshots.Length ?? 0;
        GalleryStatus.Text = count == 0 ? "Keine Screenshots hinterlegt." : "Screenshots werden geladen …";
        GalleryStatus.Visibility = Visibility.Visible;
        PreviousImage.Visibility = NextImage.Visibility = Visibility.Collapsed;
        for (int i = 1; i <= count; i++)
        {
            var art = await LoadImage(game, i.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (generation != galleryGeneration) return;
            if (art == null) continue;
            GalleryStatus.Visibility = Visibility.Collapsed;
            PreviousImage.Visibility = NextImage.Visibility = Visibility.Visible;
            int index = gallery.Count;
            string caption = $"Screenshot {i}";
            gallery.Add((art, caption));
            if (index > Thumbnails.Columns) continue;
            var button = new Button { Style = (Style)Thumbnails.FindResource("ArtButton"), ToolTip = caption,
                Background = new ImageBrush(art) { Stretch = Stretch.UniformToFill }, Margin = new Thickness(3, 0, 3, 0) };
            System.Windows.Automation.AutomationProperties.SetName(button, caption);
            button.Click += (_, _) => ShowImage(index);
            Thumbnails.Children.Add(button);
        }
        galleryIncomplete = gallery.Count - 1 < count;
        if (galleryIncomplete && gallery.Count == 1)
            GalleryStatus.Text = online ? "Screenshots nicht verfügbar." : "Keine Screenshots lokal verfügbar.";
        int extra = gallery.Count - 1 - Thumbnails.Columns;
        if (extra > 0)
            ((Button)Thumbnails.Children[^1]).Content = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(210, 9, 9, 26)),
                CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 2, 6, 2),
                Child = new TextBlock { Text = $"+{extra}" }
            };
    }

    void OpenCover(object sender, RoutedEventArgs e) => ShowImage(0);

    void StepImage(object sender, RoutedEventArgs e) =>
        ShowImage((imageIndex + (sender == PreviousImage ? -1 : 1) + gallery.Count) % gallery.Count);

    void ShowImage(int index)
    {
        imageIndex = index;
        GameArt.Source = gallery[index].Image;
        MediaCaption.Text = gallery[index].Caption;
        ShowMedia();
    }

    void ShowMedia()
    {
        GameScroll.Visibility = Visibility.Collapsed;
        GalleryFrame.Visibility = Visibility.Visible;
        CloseMedia.Focus();
    }

    void HideMedia()
    {
        EndGameplay();
        GalleryFrame.Visibility = Visibility.Collapsed;
        GameScroll.Visibility = Visibility.Visible;
    }

    void CloseGallery(object sender, RoutedEventArgs e)
    {
        HideMedia();
        Cover.Focus();
    }
}
