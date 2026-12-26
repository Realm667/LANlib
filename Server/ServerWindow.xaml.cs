using System.Diagnostics;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Threading;
using LANlib;
using Microsoft.Win32;

public partial class ServerWindow : Window
{
    static readonly Uri Origin = new("https://127.0.0.1:8743/");
    static readonly string Url = $"https://{Environment.MachineName}:8743/";
    readonly string config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LANlib", "Server", "folder.txt");
    CancellationTokenSource? run;
    Catalog? catalog;
    NetworkHub? hub;
    bool checking, closing, managed, online;
    int attempts;
    string? manualPin;
    string? pin, key;
    ServerView? view;
    readonly UpdateCheck updates = new();

    public ServerWindow(bool resume = false)
    {
        InitializeComponent();
        ServerTaskbar.Attach(this);
        Title = "LANlib Server · " + Updates.Current;
        UiVersion.Text = Updates.Current.ToString();
        if (File.Exists(config)) Folder.Text = File.ReadAllText(config);
        var local = Path.Combine(AppContext.BaseDirectory, "games");
        if (!Directory.Exists(Folder.Text) && Directory.Exists(local)) Folder.Text = local;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        Loaded += async (_, _) =>
        {
            await DetectService();
            if (IsVisible && resume && !managed && Directory.Exists(Folder.Text)) Toggle(this, new());
        };
        timer.Tick += async (_, _) => await DetectService();
        timer.Start();
        StartupUpdate.Monitor(this, UpdateNotice, updates, CheckUpdates, UpdateFeedback, () => new Updates(Updates.Server),
            () => checking || view?.Editing == true || run != null && (hub == null || hub.Busy),
            () => run != null && !run.IsCancellationRequested ? ["--resume"] : []);
        Closing += (_, e) =>
        {
            if (run == null) return;
            e.Cancel = closing = true;
            run.Cancel();
        };
        Closed += (_, _) => { timer.Stop(); CloseView(); };
    }

    async void RetryService(object sender, RoutedEventArgs args)
    {
        if (checking) return;
        if (ManualPin.IsVisible) manualPin = ManualPin.Text.Trim();
        await DetectService();
    }

    void ShowVersions(Version? runtime, string unavailable)
    {
        VersionBar.Visibility = managed ? Visibility.Visible : Visibility.Collapsed;
        ServiceVersion.Text = runtime?.ToString() ?? "–";
        VersionStatus.Text = runtime == null ? unavailable : ServiceStatus.CompareVersion(runtime);
        VersionStatus.SetResourceReference(ForegroundProperty, runtime == null ? "VersionUnknown"
            : runtime == Updates.Current ? "VersionMatch" : "VersionMismatch");
    }

    async Task DetectService()
    {
        if (checking || run != null) return;
        checking = true;
        try
        {
            var service = await Task.Run(ServiceStatus.Read);
            if (!IsVisible || run != null) return;
            managed = service != null;
            if (service?.Running == true)
            {
                if (!online)
                {
                    ReconnectService.IsEnabled = false;
                    ServiceProgress.Text = "Verbindung wird geprüft …";
                }
                var result = await ServiceStatus.CheckAsync(Origin, ServiceStatus.Data, manualPin, ServiceFingerprint.Local);
                if (!IsVisible || run != null) return;
                var runtime = result.Runtime;
                if (runtime == null && result.Fingerprint != null && pin == result.Fingerprint && view != null)
                    runtime = await view.DashboardVersion(Origin);
                if (!IsVisible || run != null) return;
                ShowVersions(runtime, result.Fingerprint == null ? "Verbindung wird geprüft" : "Dienstversion noch unbekannt");
                if (result.Fingerprint is string fingerprint)
                {
                    attempts = 0;
                    ServiceActions.Visibility = Visibility.Collapsed;
                    if (!online || pin != fingerprint) Connected(fingerprint);
                    return;
                }
                // A short interruption must not discard an open editor.
                if (++attempts < 3 && online) return;
                ServiceActions.Visibility = Visibility.Visible;
                ManualPin.Visibility = result.AllowManual ? Visibility.Visible : Visibility.Collapsed;
                ReconnectService.Content = result.AllowManual ? "Fingerabdruck prüfen" : "Erneut verbinden";
                ServiceProgress.Text = $"Versuch {attempts} · {DateTime.Now:HH:mm:ss} · Automatische Wiederholung aktiv";
                service = new(result.Message);
            }
            else
            {
                ShowVersions(null, service?.Label ?? "");
                attempts = 0;
                manualPin = null;
                ManualPin.Clear();
                ServiceActions.Visibility = Visibility.Collapsed;
            }
            if (online) Disconnected();
            Controls();
            State.Text = service?.Label ?? "Paketordner auswählen und den Server starten.";
        }
        finally { checking = false; ReconnectService.IsEnabled = true; }
    }

    void Controls()
    {
        Launcher.Visibility = managed ? Visibility.Collapsed : Visibility.Visible;
        Power.Visibility = managed ? Visibility.Collapsed : Visibility.Visible;
        Power.IsEnabled = run == null || online;
        Power.Content = run == null ? "Server starten" : "Server stoppen";
        Browse.Visibility = Folder.Visibility = managed || run != null ? Visibility.Collapsed : Visibility.Visible;
        Reload.Visibility = CopyAddress.Visibility = Address.Visibility = online ? Visibility.Visible : Visibility.Collapsed;
        Address.Text = managed ? "Windows-Dienst   ·   " + Url : Folder.Text;
        Address.ToolTip = $"{Address.Text}\n{Url}\nSHA-256   {pin}";
    }

    void Connected(string fingerprint)
    {
        pin = fingerprint;
        online = true;
        Controls();
        OpenView();
    }

    void Disconnected()
    {
        CloseView();
        online = false;
        pin = key = null;
        Controls();
        Welcome.Visibility = Visibility.Visible;
        State.Text = "Server gestoppt.";
    }

    void CloseView()
    {
        var old = view;
        view = null;
        Viewport.Children.Clear();
        old?.Dispose();
    }

    async void OpenView()
    {
        if (!online || pin == null) return;
        CloseView();
        Welcome.Visibility = Visibility.Visible;
        State.Text = "Verwaltung wird geladen …";
        Launcher.Visibility = Visibility.Collapsed;
        var current = new ServerView();
        view = current;
        void Failed(string message)
        {
            if (view != current) return;
            CloseView();
            Launcher.Visibility = Visibility.Visible;
            Welcome.Visibility = Visibility.Visible;
            State.Text = message;
        }
        current.Failed += message => Dispatcher.InvokeAsync(() => Failed(message));
        current.FileAction += (command, hash) => Dispatcher.InvokeAsync(() => LocalFile(command, hash));
        Viewport.Children.Add(current);
        try
        {
            await current.Connect(Origin, pin, key, Path.Combine(Path.GetDirectoryName(config)!, "WebView2"));
            if (view == current) Welcome.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            Failed("Die Verwaltung konnte nicht geladen werden. Prüfe die Microsoft Edge WebView2 Runtime und klicke auf „Neu laden“. Alternativ im Browser öffnen: " + Url);
        }
    }

    void LocalFile(string command, string hash)
    {
        if (command == "stop" && run != null)
        {
            if (MessageBox.Show(this, "LANlib Server stoppen?", "Server stoppen",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes) run.Cancel();
            return;
        }
        if (catalog == null || !catalog.Files.TryGetValue(hash, out var item)) return;
        try
        {
            switch (command)
            {
                case "path": Clipboard.SetText(item.Path); break;
                case "reveal": Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{item.Path}\"")); break;
                case "side":
                    var folder = Sidecar.Folder(item.Path);
                    if (Directory.Exists(folder)) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\""));
                    break;
            }
        }
        catch (Exception e) { MessageBox.Show(this, e.Message, "Paketordner"); }
    }

    void CopyUrl(object sender, RoutedEventArgs args)
    {
        try { Clipboard.SetText(Url); }
        catch (Exception e) { MessageBox.Show(this, e.Message, "Zwischenablage"); }
    }

    void Retry(object sender, RoutedEventArgs args)
    {
        if (view?.Editing == true && MessageBox.Show(this, "Ungespeicherte Eingaben verwerfen?", "Neu laden",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        OpenView();
    }

    void Choose(object sender, RoutedEventArgs args)
    {
        var dialog = new OpenFolderDialog { Title = "Paketordner auswählen" };
        if (dialog.ShowDialog(this) == true) Folder.Text = dialog.FolderName;
    }

    async void Toggle(object sender, RoutedEventArgs args)
    {
        if (run != null) { run.Cancel(); return; }
        if (checking) return;
        await DetectService();
        if (managed || !IsVisible || run != null) return;
        string path = Folder.Text.Trim(' ', '"');
        if (!Directory.Exists(path)) { Choose(sender, args); path = Folder.Text; }
        if (!Directory.Exists(path)) return;
        using var cancel = new CancellationTokenSource();
        run = cancel;
        key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        Controls();
        State.Text = "Server startet …";
        try
        {
            await Task.Run(() => Hosting.Run([path], (files, network, fingerprint) => Dispatcher.Invoke(() =>
            {
                (catalog, hub) = (files, network);
                File.WriteAllText(config, path);
                Connected(fingerprint);
            }), cancel.Token, windowKey: key, updateCheck: updates));
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception ex) { MessageBox.Show(this, ex.GetBaseException().Message, "Serverstart"); }
        finally
        {
            run = null;
            catalog = null;
            hub = null;
            Disconnected();
            if (closing) Close();
        }
    }
}
