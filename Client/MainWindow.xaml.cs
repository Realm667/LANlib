using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace LANlib;

public partial class MainWindow : Window
{
    readonly string data = App.ClientData;
    enum LibraryTab { All, Installed, Downloaded, Updates, Downloads, Favorites, Recent, Recommended }
    readonly ImageSource room;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(30) };
    Preferences prefs;
    Library library;
    Dictionary<string, Installed> installed = [];
    Release[] archived = [];
    Release[] catalog = [];
    Release? selected, active;
    Border? activeOutline;
    CancellationTokenSource? job;
    bool online, updateRequired;
    Task? refreshTask;
    string? catalogError;
    readonly UpdateCheck clientUpdates = new();
    string? catalogRevision;
    CatalogCache? cache;
    LibraryTab tab;

    string SettingsPath => PortableSettings.ClientFile;
    string CachePath => Path.Combine(data, "catalog.json");

    string CatalogFile(Connection server)
    {
        if (server.Fingerprint.Length != 64 || !server.Fingerprint.All(char.IsAsciiHexDigit))
            throw new InvalidDataException("Ungültiger Serverfingerabdruck.");
        return Path.Combine(data, "catalog-" + server.Fingerprint + ".json");
    }

    CatalogCache? ReadCache(Connection server)
    {
        var path = CatalogFile(server);
        if (File.Exists(path)) return Package.Read<CatalogCache>(path);
        if (server == prefs.Server && File.Exists(CachePath))
            return CatalogCache.Refresh(null, Package.Read<Release[]>(CachePath));
        return null;
    }

    void AcceptCatalog(Connection server, CatalogListing releases, string? revision)
    {
        var next = ClientCatalog.Refresh(server == prefs.Server ? cache : ReadCache(server), releases);
        Package.Write(CatalogFile(server), next);
        cache = next;
        catalog = next.Games;
        pending.RemoveAll(order => !next.Visible(order.Item.Game.Id));
        if (active != null && !next.Visible(active.Game.Id)) job?.Cancel();
        catalogRevision = revision;
        failedTiles.Clear();
        online = true;
        catalogError = null;
    }

    public MainWindow()
    {
        InitializeComponent();
        WindowPlacement.Attach(this, AppContext.BaseDirectory, PortableSettings.ClientName, data);
        DataObject.AddPastingHandler(ExternalAddress, (_, e) =>
        {
            if (!ServerAddresses.TrySplitPublicLink(e.DataObject.GetData(DataFormats.UnicodeText) as string, out var uri)
                || uri == null) return;
            e.CancelCommand();
            ExternalAddress.Text = uri.Host;
            ExternalAddress.CaretIndex = ExternalAddress.Text.Length;
            ExternalPort.Text = uri.Port.ToString();
        });
        Title = "LANlib · " + Updates.Current + (App.IsTest ? " · Testprofil" : "");
        HeaderVersion.Text = "Client " + Updates.Current;
        room = GameArt.Source;
        PreviewKeyDown += GameKey;
        Directory.CreateDirectory(data);
        bool firstStart = !File.Exists(SettingsPath);
        var fallback = new Preferences(Library.DefaultFolder, null);
        try
        {
            PortableSettings.InitializeClient(SettingsPath, data, Library.DefaultFolder);
            prefs = LoadSettings(SettingsPath);
            library = new Library(prefs.Location);
            if (prefs.Server != null) cache = ReadCache(prefs.Server);
            catalog = cache?.Games ?? [];
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Bitte die Einstellungen und Schreibrechte prüfen.\n{SettingsPath}\n{ex.Message}", "LANlib");
            prefs = fallback;
            library = new Library(prefs.Location);
        }
        LoadPersonal();
        LoadProfile();
        Closed += (_, _) =>
        {
            loginCancel?.Cancel();
            ResetGameplay();
        };
        Render();
        Loaded += async (_, _) =>
        {
            _ = CompleteProfileName();
            if (prefs.Server == null)
            {
                Configure(this, new());
                if (firstStart) ShowFirstSteps(this, new());
            }
            else await Refresh();
        };
        timer.Tick += async (_, _) =>
        {
            if (prefs.Server == null && Config.IsVisible && Config.IsEnabled) SearchLan(this, new());
            else await Refresh();
        };
        timer.Start();
        StartNetworkTimer();
        StartupUpdate.Monitor(this, UpdateNotice, clientUpdates, CheckUpdates, UpdateFeedback, () => new Updates(Updates.Client, prefs.Server),
            () => job != null || applyingName || !Config.IsEnabled || peers?.Uploading == true || installed.Values.Any(library.Running),
            () => [], () =>
            {
                updateRequired = true;
                MainAction.IsEnabled = false;
            });
        Closing += (_, e) =>
        {
            if (job == null) return;
            queuePaused = true;
            job.Cancel();
            e.Cancel = true;
        };
    }

    async void RefreshClick(object sender, RoutedEventArgs e)
    {
        if (prefs.Server == null) Configure(sender, e);
        else await Refresh(true);
    }

    Task Refresh(bool feedback = false) => refreshTask is { IsCompleted: false }
        ? refreshTask : refreshTask = RefreshCore(feedback);

    async Task RefreshCore(bool feedback)
    {
        if (!Config.IsEnabled || prefs.Server == null) return;
        var server = prefs.Server;
        try
        {
            string? revision = null;
            if (server.InternetToken != null && await Reconnect(server)) { Render(); return; }
            var releases = await server.Listing(value => revision = value);
            if (!Config.IsEnabled || server != prefs.Server) return;
            AcceptCatalog(server, releases, revision);
            await SyncPeers();
        }
        catch (Exception ex)
        {
            if (server != prefs.Server) return;
            online = false;
            catalogError = ex switch
            {
                HttpRequestException { StatusCode: System.Net.HttpStatusCode.ServiceUnavailable } => "Katalog wird geladen",
                OperationCanceledException => "Keine Antwort erhalten",
                _ => "Katalog nicht erreichbar"
            };
            try
            {
                if (server.InternetToken == null && ex is (HttpRequestException or TaskCanceledException)) await Reconnect(server);
            }
            catch (Exception error) { Debug.WriteLine(error.Message); }
            if (!online && feedback) ShowError(ex);
        }
        Render();
    }

    void ShowFirstSteps(object sender, RoutedEventArgs e)
    {
        FirstSteps.Visibility = Visibility.Visible;
        ContinueSetup.Content = sender == FirstStepsButton ? "Zurück zu den Einstellungen" : "Zur Einrichtung";
        FirstStepsScroll.ScrollToTop();
        ContinueSetup.Focus();
    }

    void CloseFirstSteps(object sender, RoutedEventArgs e)
    {
        FirstSteps.Visibility = Visibility.Collapsed;
        Address.Focus();
    }

    void Configure(object sender, RoutedEventArgs e)
    {
        if (job != null || !Config.IsEnabled || updateRequired) return;
        if (Overlay.IsVisible) CloseOverlay(this, e);
        var addresses = prefs.Addresses ?? ServerAddresses.FromLegacy(prefs.Server);
        Address.Text = addresses.Lan ?? "";
        var endpoint = addresses.Internet == null ? null : new Uri(addresses.Internet);
        ExternalAddress.Text = endpoint?.Host ?? "";
        ExternalPort.Text = (endpoint?.Port ?? 8745).ToString();
        AutomaticMode.IsChecked = addresses.Mode == ConnectionMode.Automatic;
        LanMode.IsChecked = addresses.Mode == ConnectionMode.Lan;
        InternetMode.IsChecked = addresses.Mode == ConnectionMode.Internet;
        Location.Text = library.Location;
        var options = prefs.Network ?? new();
        UsePeers.IsChecked = options.Enabled;
        OnlyServer.IsChecked = options.ServerOnly;
        Reduce.IsChecked = options.ReducePlaying;
        BackgroundShare.IsChecked = options.Background;
        DownLimit.Text = options.Download.ToString();
        UpLimit.Text = options.Upload.ToString();
        Feedback.Text = "";
        Config.Visibility = Visibility.Visible;
        ConfigScroll.ScrollToTop();
        Address.Focus();
        SearchLan(this, e);
    }

    void Browse(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Speicherort auswählen", InitialDirectory = Location.Text };
        if (dialog.ShowDialog(this) == true) Location.Text = dialog.FolderName;
    }

    void DefaultStorage(object sender, RoutedEventArgs e) => Location.Text = Library.DefaultLocation;

    void Dismiss(object sender, RoutedEventArgs e) => Config.Visibility = Visibility.Collapsed;

    async void Connect(object sender, RoutedEventArgs e)
    {
        if (!Config.IsEnabled || job != null) return;
        if (clientUpdates.Status.Busy || updateRequired)
        {
            Feedback.Text = "Bitte zuerst die Updateprüfung abschließen.";
            return;
        }
        Config.IsEnabled = Sidebar.IsEnabled = false;
        Feedback.Text = "Verbindung wird geprüft …";
        try
        {
            if (!int.TryParse(DownLimit.Text, out int download) || download is < 0 or > 10000 ||
                !int.TryParse(UpLimit.Text, out int upload) || upload is < 0 or > 10000)
                throw new ArgumentException("Limits zwischen 0 und 10000 MB/s eingeben.");
            var options = new Sharing(UsePeers.IsChecked == true, OnlyServer.IsChecked == true, download, upload,
                Reduce.IsChecked == true, BackgroundShare.IsChecked == true);
            var mode = InternetMode.IsChecked == true ? ConnectionMode.Internet :
                LanMode.IsChecked == true ? ConnectionMode.Lan : ConnectionMode.Automatic;
            var addresses = ServerAddresses.Parse(Address.Text, ExternalAddress.Text, ExternalPort.Text, mode);
            var server = await ChooseEndpoint(addresses);
            bool externalRoute = server.Address == addresses.Internet;
            bool login = sender == AccountLogin || externalRoute && (profile == null || legacyProfile);
            // A logout clears the active session but does not revoke trust in the saved certificate.
            string? knownPin = prefs.Server?.Fingerprint;
            if (knownPin == null && prefs.Addresses != null && File.Exists(SettingsPath))
                knownPin = Package.Read<Preferences>(SettingsPath).Server?.Fingerprint;
            bool newServer = knownPin == null;
            // The login button accepts the displayed first pin. A changed pin still needs explicit confirmation.
            if (server.Fingerprint != knownPin && !(login && newServer))
            {
                string message = server.Address + "\n\nSHA-256\n" + server.Fingerprint[..32] + "\n" +
                    server.Fingerprint[32..] + "\n\nStimmt der Fingerabdruck mit Fingerprint.txt auf dem Server überein?";
                if (MessageBox.Show(this, message, "Server bestätigen", MessageBoxButton.YesNo,
                    MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                {
                    Feedback.Text = "Verbindung abgebrochen.";
                    return;
                }
            }
            if (login && SignIn(default, server, newServer) == null)
            {
                Feedback.Text = "";
                return;
            }
            if (externalRoute)
            {
                var external = await ConnectExternal(server);
                if (external == null) { Feedback.Text = ""; return; }
                server = external;
            }
            if (server.Fingerprint != prefs.Server?.Fingerprint || server.InternetToken != prefs.Server?.InternetToken)
            {
                if (!StartupUpdate.Allow(Updates.Client, [], server))
                {
                    Application.Current.Shutdown();
                    return;
                }
            }
            string? revision = null;
            var releases = await server.Listing(value => revision = value);
            var next = new Library(Location.Text);
            next.List();
            var settings = new Preferences(next.SavedLocation, server, options, prefs.GameNickname, addresses, prefs.List);
            var previous = (cache, catalog, catalogRevision, online);
            AcceptCatalog(server, releases, revision);
            try { Package.Write(SettingsPath, settings); }
            catch
            {
                (cache, catalog, catalogRevision, online) = previous;
                throw;
            }
            if (server.Fingerprint != prefs.Server?.Fingerprint || next.Root != library.Root) { pending.Clear(); queuePaused = false; }
            prefs = settings;
            library = next;
            ConfigurePlayer();
            await SyncPeers(true);
            Config.Visibility = Visibility.Collapsed;
            Render();
        }
        catch (Exception ex) { Feedback.Text = ex.GetBaseException().Message; }
        finally { Config.IsEnabled = Sidebar.IsEnabled = true; }
    }

    bool Update(Release game)
    {
        if (installed.TryGetValue(game.Game.Id, out var local)) return CatalogCache.Newer(game, local.Release);
        var archive = archived.Where(a => a.Game.Id == game.Game.Id).MaxBy(a => Version.Parse(a.Game.Version));
        return archive != null ? CatalogCache.Newer(game, archive) : cache?.Changed.Contains(game.Game.Id) == true;
    }

    void GuardLaunch(Installed app)
    {
        if (updateRequired) throw new InvalidOperationException("Bitte zuerst das LANlib-Pflichtupdate abschließen.");
        CatalogCache.CheckLaunch(app, installed.GetValueOrDefault(app.Release.Game.Id), catalog.Concat(archived));
    }

    static string Size(long bytes) => bytes switch
    {
        >= 1073741824 => $"{bytes / 1073741824d:N1} GB",
        >= 1048576 => $"{bytes / 1048576d:N1} MB",
        _ => $"{bytes / 1024d:N1} KB"
    };

    void Render()
    {
        RefreshDownloadTotal();
        activeOutline = null;
        tileTargets.Clear();
        tileQueue.Clear();
        try
        {
            installed = ClientCatalog.InstalledGames(library, cache);
            archived = library.LocalArchives().Where(g => cache?.Visible(g.Game.Id) != false).ToArray();
        }
        catch (Exception ex)
        {
            installed = [];
            ShowLibrary();
            Hint.Visibility = Visibility.Visible;
            Hint.Text = "Speicherort prüfen. " + ex.Message;
            MainAction.IsEnabled = Repair.IsEnabled = Reset.IsEnabled = false;
            SettingsButton.IsEnabled = job == null;
            Cards.Children.Clear();
            return;
        }
        NetworkLabel.Text = prefs.Server == null ? "Server verbinden" :
            (online ? prefs.Server.InternetToken == null ? "● LAN  ·  " : "● Internet  ·  " : "Offline  ·  ") + new Uri(prefs.Server.Address).Host;
        Network.ToolTip = prefs.Server?.Address;
        Network.Foreground = (Brush)FindResource(online ? "Green" : "Muted");
        int gameCount = installed.Keys.Count(id => !id.StartsWith("runtime-", StringComparison.Ordinal));
        Storage.Text = Path.GetPathRoot(library.Root) + "   ·   " + gameCount + (gameCount == 1 ? " Spiel" : " Spiele");
        Storage.ToolTip = library.Root;
        SettingsButton.IsEnabled = job == null;
        var notices = new List<string>();
        int fresh = cache?.Unread.Count ?? 0;
        int upgrades = catalog.Count(r => !r.Game.Id.StartsWith("runtime-", StringComparison.Ordinal) && Update(r));
        if (fresh > 0) notices.Add($"{fresh} neu");
        if (upgrades > 0) notices.Add(upgrades == 1 ? "1 Update" : $"{upgrades} Updates");
        CatalogNotice.Text = string.Join("   ·   ", notices);
        CatalogNotice.Visibility = notices.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        var available = catalog.Concat(installed.Values.Select(app => app.Release)).Concat(archived)
            .Where(g => !g.Game.Id.StartsWith("runtime-", StringComparison.Ordinal))
            .GroupBy(g => g.Game.Id).Select(g => g.MaxBy(r => Version.Parse(r.Game.Version))!)
            .OrderBy(g => g.Game.Title).ToList();
        var downloaded = available.Where(g => !installed.ContainsKey(g.Game.Id) && NextAction(g) == GameAction.Install)
            .Select(g => g.Game.Id).ToHashSet();
        (LibraryTab Id, string Title, string Icon, int Count)[] tabs =
        [
            (LibraryTab.All, "Alle Spiele", "\uECA5", 0),
            (LibraryTab.Installed, "Installiert", "\uE73E", gameCount),
            (LibraryTab.Downloaded, "Heruntergeladen", "\uE8B7", downloaded.Count),
            (LibraryTab.Updates, "Updates", "\uE895", upgrades),
            (LibraryTab.Downloads, "Downloads", "\uE896", pending.Count + (active == null ? 0 : 1)),
            (LibraryTab.Favorites, "Favoriten", "\uE734", available.Count(IsFavorite)),
            (LibraryTab.Recent, "Zuletzt gespielt", "\uE81C", 0),
            (LibraryTab.Recommended, "Empfohlen", "\uE8E1", 0)
        ];
        Navigation.Children.Clear();
        foreach (var (id, title, icon, count) in tabs)
        {
            if (id == tab) Section.Text = title;
            var label = new StackPanel { Orientation = Orientation.Horizontal };
            label.Children.Add(new TextBlock { FontFamily = new FontFamily("Segoe MDL2 Assets"),
                Text = icon, Margin = new Thickness(0, 3, 10, 0) });
            label.Children.Add(new TextBlock { Text = count > 0 || id == LibraryTab.Downloaded ? $"{title}   {count}" : title });
            var button = new Button
            {
                Content = new Viewbox { Child = label, StretchDirection = StretchDirection.DownOnly },
                BorderBrush = id == tab ? new SolidColorBrush(Color.FromRgb(36, 81, 83)) : Brushes.Transparent,
                Foreground = (Brush)FindResource(id == tab ? "Mint" : "Muted"),
                Background = id == tab ? new SolidColorBrush(Color.FromRgb(16, 45, 50)) : Brushes.Transparent,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 0, 3), Padding = new Thickness(12, 7, 8, 7)
            };
            button.Click += (_, args) =>
            {
                if (Overlay.IsVisible) CloseOverlay(this, args);
                if (Config.IsVisible) Dismiss(this, args);
                ShowLibrary();
                tab = id;
                Search.Clear();
                Render();
            };
            Navigation.Children.Add(button);
        }
        FilterButton.Content = filter == new GameFilter() ? "Filter" : "Filter aktiv";
        FilterButton.Foreground = (Brush)FindResource(filter == new GameFilter() ? "Muted" : "Mint");
        DiskLink.IsEnabled = job == null;
        var recent = available.Where(g => Stats(g).Last != null).OrderByDescending(g => Stats(g).Last).Take(5).ToList();
        var games = (tab == LibraryTab.Recent ? recent : available).Where(g => tab switch
            {
                LibraryTab.Installed => installed.ContainsKey(g.Game.Id),
                LibraryTab.Downloaded => downloaded.Contains(g.Game.Id),
                LibraryTab.Updates => Update(g),
                LibraryTab.Downloads => g.Game.Id == active?.Game.Id,
                LibraryTab.Favorites => IsFavorite(g),
                LibraryTab.Recommended => g.Details?.Favorite == true,
                _ => true
            }).Where(g => g.Game.Title.Contains(Search.Text, StringComparison.CurrentCultureIgnoreCase))
            .Where(g => tab == LibraryTab.Downloads || filter.Matches(g, installed.ContainsKey(g.Game.Id),
                filter.Storage > 1 && NextAction(g) == GameAction.Install)).ToList();
        if (sort == "Bewertung" && tab != LibraryTab.Downloads)
            games = ClientCatalog.ByRating(games, cache, descending);
        GameCount.Text = games.Count.ToString();
        // A download or installation can move the game out of the active filter.
        // Keep its detail view open so the next action is still available.
        selected = (GameView.Visibility == Visibility.Visible ? available : games)
            .FirstOrDefault(g => g.Game.Id == selected?.Game.Id);
        if (selected == null) ShowLibrary();
        selected ??= games.FirstOrDefault();
        Cards.Children.Clear();
        RenderLibrary(games);
        ScheduleTiles();
        Hint.Visibility = games.Count > 0 || tab == LibraryTab.Downloads && pending.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        Hint.Text = games.Count > 0 ? "" : tab != LibraryTab.Downloads && filter != new GameFilter() ?
            "Keine Treffer. Prüfe die Filter und die Angaben in den Spielmetadaten." : Search.Text.Length > 0 ? "Keine Treffer für diese Suche." :
            tab switch {
                LibraryTab.Installed => "Noch keine Spiele installiert.",
                LibraryTab.Downloaded => "Keine heruntergeladenen Spiele zur Installation bereit.",
                LibraryTab.Updates => "Keine bekannten Updates.",
                LibraryTab.Favorites => "Klicke in der Spieleansicht auf den Stern, um einen Favoriten hinzuzufügen.",
                LibraryTab.Recent => "Starte ein Spiel über LANlib, damit es hier erscheint.",
                LibraryTab.Recommended => "Noch keine Empfehlungen vom Server.",
                LibraryTab.Downloads => "Kein aktiver Download.", _ => prefs.Server == null ?
                "Wähle deinen LANlib-Server und den Speicherort für Spiele und Archive." :
                "Der Katalog ist leer. Lege ein Paket im Serverordner ab und aktualisiere die Ansicht." };
        Details();
    }

    void SearchChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded) Render();
    }

    enum GameAction { Download, Install, Play }

    GameAction NextAction(Release game)
    {
        if (installed.TryGetValue(game.Game.Id, out var local) && !CatalogCache.Newer(game, local.Release))
            return GameAction.Play;
        return File.Exists(library.Archive(game)) ? GameAction.Install : GameAction.Download;
    }

    void ShowInstallation(TextBlock label, GameAction action, bool isInstalled)
    {
        var (text, color) = action == GameAction.Install ? ("Heruntergeladen", "Gold") :
            isInstalled ? ("Installiert", "Mint") : ("Nicht installiert", "Muted");
        label.Text = text;
        label.Foreground = (Brush)FindResource(color);
    }

    void CardsSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) Cards.Columns = Math.Max(1, (int)(e.NewSize.Width / 224));
    }

    void ContentScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource != sender || e.ViewportWidth <= 0) return;
        var scroll = (ScrollViewer)sender;
        if (scroll == LibraryScroll && (e.VerticalChange != 0 || e.ViewportWidthChange != 0)) ScheduleTiles();
        double gutter = Math.Max(0, scroll.ActualWidth - e.ViewportWidth);
        if (Math.Abs(scroll.Margin.Right + gutter) > .5) scroll.Margin = new Thickness(0, 0, -gutter, 0);
    }

    ImageSource GrayTile(Release game, ImageSource art)
    {
        var key = ArtKey(game, "gray");
        if (images.TryGetValue(key, out var cached)) return cached;
        // Flatten logo and artwork together once, keeping the same crop as the colour layer.
        var scale = 360 / Math.Max(art.Width, art.Height);
        var width = Math.Max(1, (int)Math.Round(art.Width * scale));
        var height = Math.Max(1, (int)Math.Round(art.Height * scale));
        var visual = new DrawingVisual();
        using (var draw = visual.RenderOpen())
        {
            var rect = new Rect(0, 0, width, height);
            draw.DrawRectangle((Brush)FindResource("Panel"), null, rect);
            draw.DrawImage(art, rect);
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var gray = new FormatConvertedBitmap(bitmap, PixelFormats.Gray8, null, 0);
        gray.Freeze();
        return images[key] = gray;
    }

    static void Fade(UIElement element, double opacity, int milliseconds)
    {
        double from = element.Opacity;
        element.Opacity = opacity;
        element.BeginAnimation(OpacityProperty, new DoubleAnimation(from, opacity, TimeSpan.FromMilliseconds(milliseconds))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop
        });
    }

    void AddCard(Release game)
    {
        var layout = new StackPanel();
        var local = installed.GetValueOrDefault(game.Game.Id);
        var status = new TextBlock { FontSize = 13, FontWeight = FontWeights.Bold };
        ShowInstallation(status, NextAction(game), local != null);
        var color = new ImageBrush { Stretch = Stretch.UniformToFill };
        var grayscale = new ImageBrush { Stretch = Stretch.UniformToFill };
        void SetArtwork(ImageSource artwork)
        {
            color.ImageSource = artwork;
            if (local == null) grayscale.ImageSource = GrayTile(game, artwork);
        }
        var key = ArtKey(game, "tile");
        if (images.TryGetValue(key, out var cached)) SetArtwork(cached);
        tileTargets[key] = SetArtwork;
        var layers = new Grid();
        layout.Children.Add(new Border
        {
            Height = 122, CornerRadius = new CornerRadius(10, 10, 0, 0),
            Child = layers, Background = color
        });
        layers.Children.Add(new Border
        {
            Child = status, Background = new SolidColorBrush(Color.FromArgb(232, 9, 9, 26)),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            CornerRadius = new CornerRadius(5), Margin = new Thickness(7), Padding = new Thickness(7, 3, 7, 3)
        });
        layout.Children.Add(new TextBlock
        {
            Text = (IsFavorite(game) ? "★  " : "") + game.Game.Title,
            FontFamily = (FontFamily)FindResource("Head"), FontWeight = FontWeights.ExtraBold, FontSize = 23, TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(14, 9, 12, 2)
        });
        bool update = Update(game);
        var footer = new Grid { Margin = new Thickness(12, 0, 12, 12), Height = 20 };
        for (int i = 0; i < 3; i++) footer.ColumnDefinitions.Add(new ColumnDefinition());
        footer.SetValue(TextBlock.FontSizeProperty, 14d);
        var stars = CardRating(game);
        Grid.SetColumn(stars, 1);
        footer.Children.Add(stars);
        if (game.Details?.PlayersMax is int max && max > 0)
        {
            var players = new Viewbox { HorizontalAlignment = HorizontalAlignment.Right, StretchDirection = StretchDirection.DownOnly,
                ToolTip = "Maximale Spielerzahl", Child = new TextBlock { Text = $"{max} Spieler", Foreground = (Brush)FindResource("Muted") } };
            Grid.SetColumn(players, 2);
            footer.Children.Add(players);
        }
        string info = local == null ? Size(game.Bytes) : update ? "Update" : $"v{local.Release.Game.Version}";
        var package = new TextBlock
        {
            Text = info, ToolTip = update && local != null ? "Update erforderlich" : info,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = update ? (Brush)FindResource("Gold") : (Brush)FindResource("Muted"),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        footer.Children.Add(local != null ? package : new Viewbox { HorizontalAlignment = HorizontalAlignment.Left,
            StretchDirection = StretchDirection.DownOnly, Child = package });
        layout.Children.Add(footer);
        var face = new Grid();
        face.Children.Add(layout);
        if (update || cache?.Unread.Contains(game.Game.Id) == true)
            face.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                CornerRadius = new CornerRadius(5), Margin = new Thickness(7), Padding = new Thickness(8, 3, 8, 3),
                Background = update ? (Brush)FindResource("Gold") : (Brush)FindResource("Mint"),
                Child = new TextBlock { Text = update ? "Update" : "Neu", FontSize = 12,
                    FontWeight = FontWeights.Bold, Foreground = (Brush)FindResource("Panel") }
            });
        var outline = new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(2),
            BorderBrush = (Brush)FindResource("Mint"), IsHitTestVisible = false,
            Visibility = selected?.Game.Id == game.Game.Id ? Visibility.Visible : Visibility.Hidden };
        face.Children.Add(outline);
        var button = new Button { Content = face, Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(7, 0, 7, 15),
            Background = (Brush)FindResource("Panel"), ToolTip = game.Game.Title };
        if (outline.Visibility == Visibility.Visible) activeOutline = outline;
        if (local == null)
        {
            button.Opacity = .82;
            const double desaturation = .5;
            var gray = new Border { CornerRadius = new CornerRadius(10, 10, 0, 0), Opacity = desaturation,
                Background = grayscale,
                IsHitTestVisible = false };
            layers.Children.Insert(0, gray);
            button.MouseEnter += (_, _) => { Fade(button, 1, 180); Fade(gray, 0, 180); };
            button.MouseLeave += (_, _) => { Fade(button, .82, 240); Fade(gray, desaturation, 240); };
        }
        button.Click += (_, _) =>
        {
            if (activeOutline != null) activeOutline.Visibility = Visibility.Hidden;
            activeOutline = outline;
            outline.Visibility = Visibility.Visible;
            OpenGame(game);
        };
        Cards.Children.Add(button);
    }

    void OpenGame(Release game)
    {
        selected = game;
        if (cache?.Open(game.Game.Id) == true && prefs.Server != null)
        {
            try { Package.Write(CatalogFile(prefs.Server), cache); }
            catch (Exception ex) { ShowError(ex); }
        }
        LibraryView.Visibility = Visibility.Collapsed;
        GameView.Visibility = Visibility.Visible;
        GameScroll.ScrollToTop();
        BackButton.Focus();
        Details();
    }

    void Act(object sender, RoutedEventArgs e)
    {
        if (selected == null || updateRequired) return;
        var action = NextAction(selected);
        if (action == GameAction.Play) { if (job == null) Launch(sender, e); }
        else Enqueue([selected], action == GameAction.Download);
    }

    void Launch(object sender, RoutedEventArgs e)
    {
        try
        {
            var app = installed[selected!.Game.Id];
            if (library.Running(app)) { MessageBox.Show(this, "Dieses Spiel läuft bereits."); return; }
            CheckedPlay(app);
        }
        catch (Exception ex) { ShowError(ex); }
    }

    void RepairClick(object sender, RoutedEventArgs e)
    {
        bool reset = sender == Reset;
        string message = reset
            ? "Das Setup wird zurückgesetzt. Nur deklarierte Spielstände bleiben erhalten. Fortfahren?"
            : "Spieldateien aus dem Archiv wiederherstellen? Zusätzliche Dateien und deklarierte Benutzerdaten bleiben erhalten.";
        if (MessageBox.Show(this, message, "LANlib", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
            StartJob(installed[selected!.Game.Id].Release, reset);
    }

    async void StartJob(Release item, bool reset, bool downloadOnly = false, bool installAfter = false)
    {
        if (updateRequired)
        {
            MessageBox.Show(this, "LANlib wird aktualisiert. Bitte den Neustart abwarten.");
            return;
        }
        if (job != null) return;
        using var cancel = new CancellationTokenSource();
        job = cancel;
        Activity.Visibility = Visibility.Visible;
        PauseJob.IsEnabled = true;
        PauseJob.Visibility = downloadOnly ? Visibility.Visible : Visibility.Collapsed;
        try
        {
            if (catalog.Any(r => CatalogCache.Newer(r, item)))
                throw new InvalidOperationException("Es gibt ein neueres Paket. Bitte die aktuelle Version auswählen.");
            active = item;
            activeDownload = downloadOnly;
            activeBytes = 0;
            if (queueRunning && !downloadOnly && !File.Exists(library.Archive(item)))
                throw new IOException("Das lokale Paket fehlt.");
            await RunItem(item, reset, cancel, downloadOnly: downloadOnly);
            if (downloadOnly) { completedDownloads++; completedBytes += item.Bytes; }
            if (installAfter && !cancel.IsCancellationRequested && cache?.Visible(item.Game.Id) != false)
                pending.Insert(0, new(item, false));
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            if (peers != null) peers.Message = pauseCurrent ? "Pausiert" : "Abgebrochen";
        }
        catch (Exception ex)
        {
            if (peers != null) peers.Message = "Fehler beim Laden";
            if (queueRunning) failures.Add(item.Game.Title + " · " + ex.GetBaseException().Message);
            else ShowError(ex);
        }
        finally
        {
            active = null;
            activeDownload = false;
            job = null;
            Activity.Visibility = PauseJob.Visibility = Visibility.Collapsed;
            if (pauseCurrent) pending.Insert(0, new(item, true, installAfter));
            pauseCurrent = false;
            SpeedLine.Text = "";
            if (tab == LibraryTab.Updates) tab = LibraryTab.All;
            Render();
            RunNext();
        }
    }

    async Task RunItem(Release item, bool reset, CancellationTokenSource cancel, string prefix = "", bool downloadOnly = false)
    {
        sourceStart = peers?.FromServer ?? 0;
        peerStart = peers?.FromPeers ?? 0;
        SpeedLine.Text = Sources.Text = "";
        Phase.Text = prefix + item.Label;
        if (peers != null) peers.Message = "";
        Progress.IsIndeterminate = false;
        Progress.Value = 0;
        var interval = Stopwatch.StartNew();
        if (downloadOnly) queueEstimate.BeginFile();
        bool reported = false;
        long startedAt = 0;
        long? start = null;
        var progress = new Progress<(Transfer Value, long At)>(sample =>
        {
            if (active != item || cancel.IsCancellationRequested) return;
            var (value, at) = sample;
            Phase.Text = prefix + item.Game.Title + "   ·   " + value.Stage;
            SpeedLine.Text = "";
            Progress.IsIndeterminate = value.Total == 0;
            if (downloadOnly)
            {
                if (value.Stage == "Lädt")
                {
                    activeBytes = Math.Clamp(value.Done, 0, item.Bytes);
                    queueEstimate.Report(activeBytes, at, activeBytes == item.Bytes);
                }
                else if (value.Stage == "Prüft Download") activeBytes = item.Bytes;
                ShowDownloadTotal();
            }
            if (value.Total == 0) return;
            Progress.Value = value.Done * 100d / value.Total;
            Phase.Text += $"   ·   {Size(value.Done)} / {Size(value.Total)}";
            if (value.Stage == "Lädt")
            {
                if (start == null) { start = value.Done; startedAt = at; }
                long speed = (long)((value.Done - start.Value) / Math.Max(.1, (at - startedAt) / 1000d));
                if (speed > 0)
                {
                    var left = TimeSpan.FromSeconds((value.Total - value.Done) / (double)speed);
                    SpeedLine.Text = $"{Size(speed)}/s   ·   noch {left:hh\\:mm\\:ss}";
                }
            }
        });
        Render();
        await Task.Run(() => library.Install(item, online ? prefs.Server : null, reset, value =>
        {
            if (reported && interval.ElapsedMilliseconds < 120 && value.Done > 0 && value.Done != value.Total) return;
            reported = true;
            interval.Restart();
            ((IProgress<(Transfer, long)>)progress).Report((value, Environment.TickCount64));
        }, cancel.Token, online ? peers : null, prepare: downloadOnly));
    }

    void Cancel(object sender, RoutedEventArgs e) { pauseCurrent = false; job?.Cancel(); }
    void ShowError(Exception ex) => MessageBox.Show(this, ex.GetBaseException().Message,
        "LANlib", MessageBoxButton.OK, MessageBoxImage.Warning);
}
