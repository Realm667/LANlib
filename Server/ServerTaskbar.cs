using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

internal static class ServerTaskbar
{
    // Establish a stable Explorer identity before WPF creates the first HWND.
    internal static void Initialize()
    {
        SetCurrentProcessExplicitAppUserModelID("Realm667.LANlib.Server");
        // Updates replace the EXE in place. Invalidate only its shell item.
        if (Environment.ProcessPath is { } path)
            SHChangeNotify(0x00002000 /* SHCNE_UPDATEITEM */, 0x0005 /* SHCNF_PATHW */, path, 0);
    }

    internal static void Attach(Window window)
    {
        // Keep WPF's XAML icon as fallback. Supply the shell with native icons
        // at the actual system sizes, including fractional display scales.
        nint small = 0, large = 0;
        void Apply()
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == 0 || Environment.ProcessPath is not { } path) return;
            uint dpi = GetDpiForWindow(handle);
            SetIcon(handle, path, dpi, 0, 49 /* SM_CXSMICON */, ref small);
            SetIcon(handle, path, dpi, 1, 11 /* SM_CXICON */, ref large);
        }

        window.SourceInitialized += (_, _) => Apply();
        window.DpiChanged += (_, _) => window.Dispatcher.InvokeAsync(Apply);
        window.Closed += (_, _) =>
        {
            if (small != 0) DestroyIcon(small);
            if (large != 0) DestroyIcon(large);
        };
    }

    static void SetIcon(nint window, string path, uint dpi, int kind, int metric, ref nint owned)
    {
        int size = GetSystemMetricsForDpi(metric, dpi);
        if (size <= 0 || PrivateExtractIcons(path, 0, size, size, out var icon, out _, 1, 0) != 1 || icon == 0)
            return;
        SendMessage(window, 0x0080 /* WM_SETICON */, kind, icon);
        // The original handles belong to WPF. Release only our own replacements.
        if (owned != 0) DestroyIcon(owned);
        owned = icon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern void SHChangeNotify(int change, uint flags, string path, nint unused);

    [DllImport("user32.dll")]
    static extern uint GetDpiForWindow(nint window);

    [DllImport("user32.dll")]
    static extern int GetSystemMetricsForDpi(int metric, uint dpi);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern uint PrivateExtractIcons(string file, int index, int width, int height,
        out nint icon, out uint id, uint count, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    internal static extern bool DestroyIcon(nint icon);
}
