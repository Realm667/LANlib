using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace LANlib;

public partial class MainWindow
{
    readonly Dictionary<string, ImageSource> images = [];
    readonly SemaphoreSlim syncing = new(1, 1);
    readonly SemaphoreSlim artworkSync = new(1, 1);
    PeerSession? peers;
    long sourceStart, peerStart;
    bool processing;

    async Task SyncPeers(bool restart = false)
    {
        await syncing.WaitAsync();
        try
        {
            if (prefs.Server == null) return;
            if (restart && peers != null)
            {
                var old = peers;
                peers = null;
                await old.DisposeAsync();
                images.Clear();
            }
            if (peers == null)
            {
                var node = new PeerSession(prefs.Server, library, prefs.Network ?? new());
                SetPlayer(node);
                var games = catalog;
                await Task.Run(() => node.Start(games));
                SetPlayer(node);
                peers = node;
            }
            peers.Catalog(catalog);
            _ = LoadArtwork(catalog);
        }
        finally { syncing.Release(); }
    }

    void StartNetworkTimer()
    {
        var tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        long retryAfter = 0;
        tick.Tick += async (_, _) =>
        {
            if (peers?.CatalogRevision is { } revision && revision != catalogRevision &&
                !refreshing && Config.IsEnabled && Environment.TickCount64 >= retryAfter)
            {
                retryAfter = Environment.TickCount64 + 3000;
                _ = Refresh();
            }
            UpdateReadiness();
            if (peers == null || processing) return;
            var options = prefs.Network ?? new();
            peers.Playing = installed.Values.Any(library.Running);
            peers.BackgroundAllowed = options.Background || WindowState != WindowState.Minimized;
            PeerStats.Text = peers.UploadError != "" ? peers.UploadError :
                (peers.Enabled ? $"P2P · {peers.PeerCount} Quellen" : "Serverbetrieb") +
                $"\n↑ {Size(peers.UploadRate)}/s\n{peers.Message}";
            if (job != null)
                Sources.Text = $"Server {Size(peers.FromServer - sourceStart)}   ·   P2P {Size(peers.FromPeers - peerStart)}   ·   ↑ {Size(peers.UploadRate)}/s";
            if (updateRequired || !online || job != null || Config.IsVisible || Overlay.IsVisible || !options.AcceptPreparation ||
                peers.Pending is not { } pending) return;
            var targets = catalog.Where(r => pending.Hashes.Contains(r.Hash)).ToArray();
            if (targets.Length != pending.Hashes.Length) return;
            processing = true;
            peers.Accept(pending);
            try { await RunQueue(targets, false, true); }
            finally { processing = false; }
        };
        tick.Start();
        _ = LoadArtwork(catalog);
        Closed += async (_, _) =>
        {
            tick.Stop();
            if (peers != null) await peers.DisposeAsync();
        };
    }

    void Plan(object sender, RoutedEventArgs e)
    {
        if (!Config.IsEnabled) return;
        OpenOverlay("LAN vorbereiten", true);
        AddParagraph("Die ausgewählten Archive werden auf diesem PC gespeichert und können anschließend im LAN verteilt werden.");
        foreach (var item in catalog.OrderBy(r => r.Game.Title))
            ContentList.Children.Add(new CheckBox
            {
                Content = $"{item.Label}   ·   {Size(item.Bytes)}" + (File.Exists(library.Archive(item)) ? "   ·   lokal" : ""),
                Tag = item, Foreground = Brushes.White, Margin = new Thickness(0, 9, 0, 9),
                IsChecked = item.Game.Id == selected?.Game.Id
            });
    }

    async void PreloadClick(object sender, RoutedEventArgs e)
    {
        var targets = ContentList.Children.OfType<CheckBox>().Where(c => c.IsChecked == true)
            .Select(c => (Release)c.Tag).ToArray();
        if (targets.Length == 0) { DialogTitle.Text = "Mindestens ein Spiel auswählen"; return; }
        CloseOverlay(sender, e);
        await RunQueue(targets, false, true);
    }

    void OpenOverlay(string title, bool prepare, double maxHeight = 590)
    {
        Config.Visibility = Visibility.Collapsed;
        loginCancel?.Cancel();
        overlayId++;

        OverlayHeader.Children.Clear();
        OverlayFooter.Children.Clear();
        OverlayScroll.ScrollToTop();
        ContentList.Children.Clear();
        DialogTitle.Text = title;
        OverlayCard.MaxHeight = maxHeight;
        Preload.Visibility = prepare ? Visibility.Visible : Visibility.Collapsed;
        Overlay.Visibility = Visibility.Visible;
    }

    void CloseOverlay(object sender, RoutedEventArgs e)
    {
        loginCancel?.Cancel();
        overlayId++;

        Overlay.Visibility = Visibility.Collapsed;
    }

    void AddParagraph(string text) => ContentList.Children.Add(new TextBlock
    {
        Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14)
    });

    static string ArtKey(Release item, string asset) => $"{item.Hash}-{item.Details?.Revision}-{asset}";

    async Task LoadArtwork(Release[] games)
    {
        await artworkSync.WaitAsync();
        try
        {
            if (games != catalog) return;
            bool changed = false;
            foreach (var game in games)
            {
                if (game.Details == null) continue;
                async Task<bool> Load(string asset)
                {
                    var key = ArtKey(game, asset);
                    if (images.ContainsKey(key) || await LoadImage(game, asset) is not { } image) return false;
                    images[key] = image;
                    return true;
                }
                if (Sidecar.IsTitleArt(game.Details.TitleArt)) changed |= await Load("0");
                if (Sidecar.IsLogo(game.Details.Logo)) changed |= await Load("logo");
            }
            if (changed && games == catalog) Render();

            foreach (var game in games)
            {
                for (int i = 1; i <= (game.Details?.Screenshots.Length ?? 0); i++)
                {
                    if (!online || games != catalog) return;
                    try { await ArtworkFile(game, i.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
                    catch (Exception ex) { Debug.WriteLine(ex.Message); }
                }
            }
            if (games == catalog && galleryIncomplete && GameView.IsVisible)
            {
                galleryKey = null;
                Details();
            }
        }
        finally { artworkSync.Release(); }
    }

    async Task<string?> ArtworkFile(Release game, string asset)
    {
        if (game.Details == null || !long.TryParse(game.Details.Revision, out _)) return null;
        Connection.Validate(game);
        var path = Path.Combine(data, ArtKey(game, asset) + ".img");
        if (File.Exists(path)) return path;
        if (prefs.Server == null || !online) return null;
        using var client = prefs.Server.Open();
        client.MaxResponseContentBufferSize = 16 * 1024 * 1024;
        var bytes = await client.GetByteArrayAsync($"art/{game.Hash}/{asset}");
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temporary, bytes);
            try { File.Move(temporary, path); }
            catch (IOException) when (File.Exists(path)) { }
        }
        finally { File.Delete(temporary); }
        return path;
    }

    async Task<ImageSource?> LoadImage(Release game, string asset)
    {
        try
        {
            if (await ArtworkFile(game, asset) is not { } path) return null;
            return await Task.Run(() =>
            {
                using var input = File.OpenRead(path);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = 1000;
                bitmap.StreamSource = input;
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            });
        }
        catch (Exception ex) { Debug.WriteLine(ex.Message); return null; }
    }

    bool checkingReadiness;
    long nextReadiness;

    async void UpdateReadiness()
    {
        if (peers is not { } node || checkingReadiness || Environment.TickCount64 < nextReadiness) return;
        checkingReadiness = true;
        try
        {
            var apps = installed.Values.Where(app => !catalog.Any(r => CatalogCache.Newer(r, app.Release))).ToArray();
            var folder = library;
            var busy = active?.Game.Id;
            node.InstalledHashes = apps.Select(a => a.Release.Hash).ToArray();
            node.ReadyHashes = await Task.Run(() =>
            {
                var missing = SystemChecks.Inspect(apps.SelectMany(a => a.Release.Game.Requires ?? []))
                    .Where(c => c.Present != true).Select(c => c.Id).ToHashSet();
                return apps.Where(a => a.Release.Game.Id != busy &&
                    a.Release.Game.Executables.All(exe => File.Exists(Path.Combine(folder.Folder(a), exe))) &&
                    !(a.Release.Game.Requires ?? []).Any(missing.Contains))
                    .Select(a => a.Release.Hash).ToArray();
            });
            nextReadiness = Environment.TickCount64 + 5000;
        }
        catch (Exception) { node.ReadyHashes = []; }
        finally { checkingReadiness = false; }
    }
}
