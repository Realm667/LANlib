using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace LANlib;

internal static class WindowPlacement
{
    // Keep the normal rectangle in the workspace coordinates used by Windows,
    // even while the window is maximized or minimized.
    [StructLayout(LayoutKind.Sequential)]
    struct Placement
    {
        public int Length, Flags, Show, MinX, MinY, MaxX, MaxY;
        public int Left, Top, Right, Bottom;
    }

    internal record Bounds(int Left, int Top, int Right, int Bottom, bool Maximized)
    {
        public bool Valid => (long)Right - Left is >= 200 and <= 65536 &&
            (long)Bottom - Top is >= 150 and <= 65536;
    }

    [DllImport("user32.dll")]
    static extern bool GetWindowPlacement(IntPtr window, ref Placement placement);

    [DllImport("user32.dll")]
    static extern bool SetWindowPlacement(IntPtr window, ref Placement placement);

    internal static void Attach(Window window, string directory, string? name = null, string? legacyDirectory = null)
    {
        var path = System.IO.Path.Combine(directory, name == null ? "window.json" : name + ".window.json");
        var interop = new WindowInteropHelper(window);
        bool maximized = false;
        window.StateChanged += (_, _) =>
        {
            if (window.WindowState != WindowState.Minimized)
                maximized = window.WindowState == WindowState.Maximized;
        };
        window.Loaded += Restore;
        void Restore(object sender, RoutedEventArgs args)
        {
            window.Loaded -= Restore;
            try
            {
                var source = !System.IO.File.Exists(path) && legacyDirectory != null
                    ? System.IO.Path.Combine(legacyDirectory, "window.json") : path;
                if (!System.IO.File.Exists(source)) return;
                var saved = Package.Read<Bounds>(source);
                if (!saved.Valid) return;
                var placement = new Placement
                {
                    Length = Marshal.SizeOf<Placement>(), Show = saved.Maximized ? 3 : 1,
                    MinX = -1, MinY = -1, MaxX = -1, MaxY = -1,
                    Left = saved.Left, Top = saved.Top, Right = saved.Right, Bottom = saved.Bottom
                };
                // SetWindowPlacement also relocates a window from a disconnected monitor.
                SetWindowPlacement(interop.Handle, ref placement);
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException
                or System.Text.Json.JsonException or System.IO.InvalidDataException) { }
        }
        window.Closing += (_, _) =>
        {
            var placement = new Placement { Length = Marshal.SizeOf<Placement>() };
            if (!GetWindowPlacement(interop.Handle, ref placement)) return;
            var bounds = new Bounds(placement.Left, placement.Top, placement.Right, placement.Bottom, maximized);
            if (!bounds.Valid) return;
            try
            {
                System.IO.Directory.CreateDirectory(directory);
                Package.Write(path, bounds);
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { }
        };
    }
}
