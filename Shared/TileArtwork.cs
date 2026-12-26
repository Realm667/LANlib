using System.Windows;
using System.Windows.Media;

namespace LANlib;

// Both the editor preview and the library use the same crop and logo placement.
internal static class TileArtwork
{
    public static ImageSource Compose(ImageSource? background, ImageSource? logo)
    {
        if (background != null && logo == null) return background;
        var tile = new DrawingGroup();
        using (var context = tile.Open())
        {
            var frame = new Rect(0, 0, 210, 115);
            var backdrop = background == null ? (Brush)new SolidColorBrush(Color.FromRgb(22, 22, 47)) :
                new ImageBrush(background) { Stretch = Stretch.UniformToFill };
            context.DrawRectangle(backdrop, null, frame);
            if (logo != null)
            {
                context.DrawRectangle(new LinearGradientBrush(Color.FromArgb(12, 9, 9, 26),
                    Color.FromArgb(124, 9, 9, 26), 90), null, frame);
                // Keep the top strip clear for the status badge.
                context.DrawRectangle(new ImageBrush(logo) { Stretch = Stretch.Uniform }, null, new Rect(17, 31, 176, 70));
            }
        }
        var image = new DrawingImage(tile);
        image.Freeze();
        return image;
    }

}
