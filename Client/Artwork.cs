using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LANlib;

public partial class MainWindow
{
    readonly Dictionary<string, ImageSource> images = [];
    readonly Dictionary<string, Action<ImageSource>> tileTargets = [];
    readonly HashSet<string> loadingTiles = [];
    readonly HashSet<string> failedTiles = [];
    readonly Queue<Release> tileQueue = [];
    Connection? artworkServer;
    HttpClient? artworkHttp;
    bool artworkClosed;

    static string ArtKey(Release item, string asset) => $"{item.Hash}-{item.Details?.Revision}-{asset}";

    void ScheduleTiles()
    {
        tileQueue.Clear();
        if (artworkClosed || tileTargets.Count == 0) return;
        int columns = Math.Max(1, Cards.Columns);
        int rows = (visibleGames.Count + columns - 1) / columns;
        int first = Cards.ActualHeight > 0
            ? Math.Clamp((int)(LibraryScroll.VerticalOffset * rows / Cards.ActualHeight) * columns, 0, visibleGames.Count)
            : 0;
        foreach (var game in visibleGames.Skip(first).Concat(visibleGames.Take(first)))
        {
            var key = ArtKey(game, "tile");
            if (game.Details is { } meta && (Sidecar.IsTitleArt(meta.TitleArt) || Sidecar.IsLogo(meta.Logo)) &&
                !images.ContainsKey(key) && !loadingTiles.Contains(key) && !failedTiles.Contains(key))
                tileQueue.Enqueue(game);
        }
        PumpTiles();
    }

    void PumpTiles()
    {
        while (!artworkClosed && loadingTiles.Count < 4 && tileQueue.TryDequeue(out var game))
        {
            var key = ArtKey(game, "tile");
            if (loadingTiles.Add(key)) _ = LoadTile(game, key);
        }
    }

    async Task LoadTile(Release game, string key)
    {
        var server = prefs.Server;
        bool connected = online;
        await Task.Yield();
        try
        {
            if (artworkClosed || server != prefs.Server) return;
            var image = await LoadImage(game, "tile");
            if (image == null && !online) image = await OriginalArtwork(game);
            if (artworkClosed || server != prefs.Server) return;
            if (image == null)
            {
                if (connected == online) failedTiles.Add(key);
                return;
            }
            images[key] = image;
            if (tileTargets.TryGetValue(key, out var setImage)) setImage(image);
            if (!images.ContainsKey(ArtKey(game, "full"))) UpdateCover(game, image);
        }
        finally
        {
            loadingTiles.Remove(key);
            if (server != prefs.Server || (!connected && online && !images.ContainsKey(key))) ScheduleTiles();
            else PumpTiles();
        }
    }

    async Task<ImageSource?> OriginalArtwork(Release game)
    {
        if (game.Details is not { } meta) return null;
        var background = Sidecar.IsTitleArt(meta.TitleArt) ? LoadImage(game, "0") : null;
        var logo = Sidecar.IsLogo(meta.Logo) ? LoadImage(game, "logo") : null;
        var title = background == null ? null : await background;
        var mark = logo == null ? null : await logo;
        return title == null && mark == null ? null : TileArtwork.Compose(title, mark);
    }

    async Task LoadCover(Release game, int generation)
    {
        var key = ArtKey(game, "full");
        if (images.ContainsKey(key) || await OriginalArtwork(game) is not { } cover ||
            generation != galleryGeneration || artworkClosed) return;
        images[key] = cover;
        UpdateCover(game, cover);
    }

    void UpdateCover(Release game, ImageSource cover)
    {
        if (galleryKey != ArtKey(game, "0") || gallery.Count == 0) return;
        Cover.Background = new ImageBrush(cover) { Stretch = Stretch.Uniform };
        gallery[0] = (cover, "Titelgrafik");
        if (imageIndex == 0) GameArt.Source = cover;
    }

    async Task<string?> ArtworkFile(Release game, string asset)
    {
        if (game.Details == null || !long.TryParse(game.Details.Revision, out _)) return null;
        Connection.Validate(game);
        var path = Path.Combine(data, ArtKey(game, asset) + ".img");
        if (File.Exists(path)) return path;
        if (prefs.Server is not { } server || !online || artworkClosed) return null;
        if (artworkHttp == null || artworkServer != server)
        {
            artworkHttp?.Dispose();
            artworkHttp = server.Open();
            artworkHttp.MaxResponseContentBufferSize = 16 * 1024 * 1024;
            artworkServer = server;
        }
        var bytes = await artworkHttp.GetByteArrayAsync($"art/{game.Hash}/{asset}");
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
                bitmap.DecodePixelWidth = asset == "tile" ? 630 : 1000;
                bitmap.StreamSource = input;
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            });
        }
        catch (HttpRequestException ex) when (asset == "tile" && ex.StatusCode == HttpStatusCode.NotFound)
        {
            // Older servers only provide the two original files.
            return await OriginalArtwork(game);
        }
        catch (Exception ex) { Debug.WriteLine(ex.Message); return null; }
    }
}
