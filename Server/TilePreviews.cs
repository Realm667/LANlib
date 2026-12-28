using Microsoft.Extensions.Caching.Memory;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LANlib;

internal sealed class TilePreviews : IDisposable
{
    readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 32 * 1024 * 1024 });
    readonly SemaphoreSlim render = new(1, 1);

    public async Task<byte[]?> Get(string path, string hash, GameDetails details, CancellationToken cancel)
    {
        var key = (hash, details.Revision);
        if (cache.TryGetValue(key, out byte[]? jpeg)) return jpeg;
        // Bound decoding work and share the result when several PCs connect at once.
        await render.WaitAsync(cancel);
        try
        {
            if (cache.TryGetValue(key, out jpeg)) return jpeg;
            jpeg = await Task.Run(() => Create(path, details), cancel);
            if (jpeg != null) cache.Set(key, jpeg, new MemoryCacheEntryOptions().SetSize(jpeg.Length));
            return jpeg;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
            or NotSupportedException or FormatException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
        finally { render.Release(); }
    }

    static byte[]? Create(string path, GameDetails details)
    {
        const int width = 630, height = 345;
        BitmapImage Load(string name)
        {
            using var stream = File.OpenRead(Sidecar.Asset(path, name));
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = width;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            return bitmap;
        }

        var background = Sidecar.IsTitleArt(details.TitleArt) ? Load(details.TitleArt) : null;
        var logo = Sidecar.IsLogo(details.Logo) ? Load(details.Logo!) : null;
        if (background == null && logo == null) return null;
        var visual = new DrawingVisual();
        using (var draw = visual.RenderOpen())
        {
            var frame = new Rect(0, 0, width, height);
            draw.DrawRectangle(new SolidColorBrush(Color.FromRgb(22, 22, 47)), null, frame);
            var brush = new ImageBrush(TileArtwork.Compose(background, logo)) { Stretch = Stretch.UniformToFill };
            draw.DrawRectangle(brush, null, frame);
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new JpegBitmapEncoder { QualityLevel = 88 };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }

    public void Dispose()
    {
        cache.Dispose();
        render.Dispose();
    }
}
