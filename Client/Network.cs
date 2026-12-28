using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace LANlib;

public partial class MainWindow
{
    readonly SemaphoreSlim syncing = new(1, 1);
    PeerSession? peers;
    long sourceStart, peerStart;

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
                var options = prefs.Network ?? new();
                var rtc = prefs.Server.InternetToken != null && options.Enabled && !options.ServerOnly
                    ? new InternetPeers((Grid)Content, data) : null;
                var node = new PeerSession(prefs.Server, library, options, clientUpdates, rtc);
                SetPlayer(node);
                var games = catalog;
                await Task.Run(() => node.Start(games));
                SetPlayer(node);
                peers = node;
            }
            peers.Catalog(catalog);
        }
        finally { syncing.Release(); }
    }

    void StartNetworkTimer()
    {
        var tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        long retryAfter = 0;
        tick.Tick += (_, _) =>
        {
            if (peers?.CatalogRevision is { } revision && revision != catalogRevision &&
                refreshTask is not { IsCompleted: false } && Config.IsEnabled && Environment.TickCount64 >= retryAfter)
            {
                retryAfter = Environment.TickCount64 + 3000;
                _ = Refresh();
            }
            UpdatePlaytime();
            UpdateReadiness();
            if (QueueProgress.IsVisible) ShowDownloadTotal();
            if (peers == null) return;
            var options = prefs.Network ?? new();
            peers.Playing = installed.Values.Any(library.Running);
            peers.BackgroundAllowed = options.Background || WindowState != WindowState.Minimized;
            PeerStats.Text = peers.UploadError != "" ? peers.UploadError :
                (peers.Enabled ? $"{(prefs.Server?.InternetToken == null ? "P2P" : "WebRTC")} · {peers.PeerCount} Quellen" : "Serverbetrieb") +
                $"\n↑ {Size(peers.UploadRate)}/s\n{peers.Message}";
            if (job != null)
            {
                long server = Math.Max(0, peers.FromServer - sourceStart), p2p = Math.Max(0, peers.FromPeers - peerStart);
                double total = Math.Max(1, server + p2p);
                Sources.Text = $"Server {Size(server)} ({server / total:P0})   ·   P2P {Size(p2p)} ({p2p / total:P0})   ·   ↑ {Size(peers.UploadRate)}/s";
            }
        };
        tick.Start();
        Closed += async (_, _) =>
        {
            tick.Stop();
            artworkClosed = true;
            artworkHttp?.Dispose();
            if (peers != null) await peers.DisposeAsync();
        };
    }

    void OpenOverlay(string title, double maxHeight = 590, double maxWidth = 730)
    {
        Config.Visibility = Visibility.Collapsed;
        loginCancel?.Cancel();
        overlayId++;

        OverlayHeader.Children.Clear();
        OverlayFooter.Children.Clear();
        OverlayScroll.ScrollToTop();
        ContentList.Children.Clear();
        DialogTitle.Text = title;
        OverlayCard.MaxWidth = maxWidth;
        OverlayCard.MaxHeight = maxHeight;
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
            node.OutdatedHashes = catalog.Where(r => installed.TryGetValue(r.Game.Id, out var app) &&
                CatalogCache.Newer(r, app.Release)).Select(r => r.Hash).ToArray();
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
