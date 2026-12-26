using System.Windows;

namespace LANlib;

public partial class App : Application
{
    Mutex? instance;
    protected override void OnStartup(StartupEventArgs e)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        if (StartupUpdate.IsHelper(e.Args, Updates.Client)) { Shutdown(); return; }
        instance = new Mutex(true, @"Local\LANlib.Desktop", out bool first);
        if (!first)
        {
            MessageBox.Show("LANlib ist bereits geöffnet.", "LANlib");
            Shutdown();
            return;
        }
        Connection? server = null;
        var path = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LANlib", "Client", "settings.json");
        try { if (System.IO.File.Exists(path)) server = Package.Read<Preferences>(path).Server; }
        catch (Exception) { } // MainWindow reports damaged settings.
        if (!StartupUpdate.Allow(Updates.Client, e.Args, server)) { Shutdown(); return; }
        base.OnStartup(e);
        MainWindow = new MainWindow();
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        MainWindow.Show();
    }
}
