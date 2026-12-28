using System.Windows;
using System.IO.Pipes;

namespace LANlib;

public partial class App : Application
{
    Mutex? instance;
    static readonly string ProfileSuffix = TestProfileSuffix();
    internal static readonly string ClientData = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LANlib", "Client" + ProfileSuffix);
    static readonly string PipeName = "LANlib.Play." + System.Diagnostics.Process.GetCurrentProcess().SessionId + ProfileSuffix;

    static string TestProfileSuffix()
    {
        var folder = AppContext.BaseDirectory;
        if (!System.IO.File.Exists(System.IO.Path.Combine(folder, "LANlib.test"))) return "";
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(folder.ToUpperInvariant()));
        return "-Test-" + Convert.ToHexString(hash.AsSpan(0, 8));
    }

    internal static bool IsTest => ProfileSuffix.Length != 0;
    static bool ValidId(string id) => System.Text.RegularExpressions.Regex.IsMatch(id, @"\A[a-z0-9][a-z0-9_-]{0,59}\z");

    static async Task Listen(MainWindow window, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(stop);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(3000);
                var bytes = new byte[61];
                int n = await pipe.ReadAtLeastAsync(bytes, bytes.Length, false, timeout.Token);
                string id = System.Text.Encoding.ASCII.GetString(bytes, 0, n);
                if (ValidId(id)) await window.Shortcut(id);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); await Task.Delay(1000); }
        }
    }
    protected override void OnStartup(StartupEventArgs e)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        if (StartupUpdate.IsHelper(e.Args, Updates.Client)) { Shutdown(); return; }
        instance = new Mutex(true, @"Local\LANlib.Desktop" + ProfileSuffix, out bool first);
        string? game = e.Args is ["--play", var id] && ValidId(id) ? id : null;
        if (!first)
        {
            if (game == null) MessageBox.Show("LANlib ist bereits geöffnet.", "LANlib");
            else try
            {
                using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
                pipe.Connect(3000);
                pipe.Write(System.Text.Encoding.ASCII.GetBytes(game));
            }
            catch (Exception) { MessageBox.Show("Der laufende Client ist beschäftigt.", "LANlib"); }
            Shutdown();
            return;
        }
        Connection? server = null;
        var path = System.IO.Path.Combine(ClientData, "settings.json");
        try { if (System.IO.File.Exists(path)) server = LANlib.MainWindow.LoadSettings(path).Server; }
        catch (Exception) { } // MainWindow reports damaged settings.
        if (!StartupUpdate.Allow(Updates.Client, e.Args, server)) { Shutdown(); return; }
        base.OnStartup(e);
        var window = new MainWindow();
        MainWindow = window;
        var stop = new CancellationTokenSource();
        window.Closed += (_, _) => stop.Cancel();
        window.Loaded += async (_, _) =>
        {
            _ = Listen(window, stop.Token);
            if (game != null) await window.Shortcut(game);
        };
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        MainWindow.Show();
    }
}
