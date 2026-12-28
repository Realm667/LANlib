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
    readonly string data = PortableData.Server;
    CancellationTokenSource? run;
    Catalog? catalog;
    NetworkHub? hub;
    bool checking, closing, managed, online, maintaining;
    int attempts;
    string? manualPin;
    string? pin, key;
    ServerView? view;
    readonly UpdateCheck updates = new();

    public ServerWindow(bool resume = false)
    {
        InitializeComponent();
        WindowPlacement.Attach(this, AppContext.BaseDirectory, "LANlib.Server", data);
        ServerTaskbar.Attach(this);
        Title = "LANlib Server · " + Updates.Current;
        UiVersion.Text = Updates.Current.ToString();
        Folder.Text = Path.Combine(AppContext.BaseDirectory, "games");
        try
        {
            if (ServiceStatus.Read() == null) Folder.Text = ServerSettings.Open(AppContext.BaseDirectory, Identity.InitializeDesktop()).Folder;
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "LANlib Server"); }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        Loaded += async (_, _) =>
        {
            await DetectService();
            if (IsVisible && resume && !managed && Directory.Exists(Folder.Text)) Toggle(this, new());
        };
        timer.Tick += async (_, _) => await DetectService();
        timer.Start();
        StartupUpdate.Monitor(this, UpdateNotice, updates, CheckUpdates, UpdateFeedback, () => new Updates(Updates.Server),
            () => checking || maintaining || view?.Editing == true || run != null && (hub == null || hub.Busy),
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

    async void UpdateInstalledService(object sender, RoutedEventArgs args)
    {
        if (maintaining || !managed || run != null) return;
        if (view?.Editing == true || updates.Status.Busy)
        {
            MessageBox.Show(this, "Bitte zuerst die Bearbeitung oder Updateprüfung abschließen.", "LANlib");
            return;
        }
        maintaining = true;
        try
        {
            if (MessageBox.Show(this, $"Windows-Dienst auf LANlib {Updates.Current} aktualisieren?\n\n" +
                "LANlib prüft die signierte Version, stoppt den Dienst kurz und startet ihn wieder. " +
                "Ältere Installationen erhalten einen separaten Dienststarter unter ProgramData. Paketordner und Dienstkonto bleiben erhalten.\n\n" +
                "Laufende Übertragungen werden unterbrochen. Die Anmeldung kann erneut erforderlich sein.",
                "LANlib · Dienst aktualisieren", MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes) return;
            VersionStatus.Text = "Dienstupdate läuft …";
            UpdateServiceButton.IsEnabled = CheckUpdates.IsEnabled = Viewport.IsEnabled = false;
            using var helper = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = true, Verb = "runas", Arguments = ServiceMaintenance.Command,
                WorkingDirectory = Environment.SystemDirectory
            }) ?? throw new IOException("Windows konnte das Dienstupdate nicht starten.");
            await helper.WaitForExitAsync();
            if (helper.ExitCode == 0 && IsVisible)
            {
                Disconnected();
                manualPin = null;
                ManualPin.Clear();
            }
        }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223) { }
        catch (Exception e) { MessageBox.Show(this, e.Message, "Dienstupdate fehlgeschlagen"); }
        finally
        {
            maintaining = false;
            UpdateServiceButton.IsEnabled = CheckUpdates.IsEnabled = Viewport.IsEnabled = true;
            if (IsVisible) await DetectService();
        }
    }

    void ShowVersions(Version? runtime, string unavailable, bool running = false)
    {
        VersionBar.Visibility = managed ? Visibility.Visible : Visibility.Collapsed;
        UpdateServiceButton.Visibility = running && (runtime == null || runtime < Updates.Current)
            ? Visibility.Visible : Visibility.Collapsed;
        if (!updates.Status.Busy) CheckUpdates.Content = managed ? "Oberfläche auf Updates prüfen" : "Nach Updates suchen";
        ServiceVersion.Text = runtime?.ToString() ?? "–";
        VersionStatus.Text = runtime == null ? unavailable : ServiceStatus.CompareVersion(runtime);
        VersionStatus.SetResourceReference(ForegroundProperty, runtime == null ? "VersionUnknown"
            : runtime == Updates.Current ? "VersionMatch" : "VersionMismatch");
    }

    async Task DetectService()
    {
        if (checking || maintaining || run != null) return;
        checking = true;
        try
        {
            var service = await Task.Run(ServiceStatus.Read);
            if (!IsVisible || maintaining || run != null) return;
            managed = service != null;
            if (service?.Running == true)
            {
                if (!online)
                {
                    ReconnectService.IsEnabled = false;
                    ServiceProgress.Text = "Verbindung wird geprüft …";
                }
                var result = await ServiceStatus.CheckAsync(Origin, ServiceStatus.Data, manualPin, ServiceFingerprint.Local);
                if (!IsVisible || maintaining || run != null) return;
                var runtime = result.Runtime;
                if (runtime == null && result.Fingerprint != null && pin == result.Fingerprint && view != null)
                    runtime = await view.DashboardVersion(Origin);
                if (!IsVisible || maintaining || run != null) return;
                ShowVersions(runtime, result.Fingerprint == null ? "Verbindung wird geprüft" : "Dienstversion noch unbekannt", true);
                if (result.Fingerprint is string fingerprint)
                {
                    attempts = 0;
                    ServiceActions.Visibility = Visibility.Collapsed;
                    if (!online || pin != fingerprint) Connected(fingerprint);
                    else if (view != null) await view.CheckLegacyPage(Origin, runtime);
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
        IdentityActions.Visibility = !managed && run == null ? Visibility.Visible : Visibility.Collapsed;
        ExportKey.IsEnabled = File.Exists(Identity.FileName(data));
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
        current.ConfigureFirewall += () => Dispatcher.InvokeAsync(() => ConfigureFirewall(current));
        current.RepairLancade += () => Dispatcher.InvokeAsync(() => RepairLancade(current));
        Viewport.Children.Add(current);
        try
        {
            await current.Connect(Origin, pin, key, SessionFolder.For(AppContext.BaseDirectory));
            if (view == current) Welcome.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            Failed("Die Verwaltung konnte nicht geladen werden. Prüfe die Microsoft Edge WebView2 Runtime und klicke auf „Neu laden“. Alternativ im Browser öffnen: " + Url);
        }
    }

    async void ConfigureFirewall(ServerView sender)
    {
        if (sender != view || !managed || run != null || maintaining || !online || updates.Status.Busy ||
            sender.CoreWebView2.Source != Origin.AbsoluteUri) return;
        maintaining = true;
        try
        {
            if (MessageBox.Show(this, "Windows-Firewall für den LANlib-Dienst einrichten?\n\n" +
                "Die integrierte Dienst.ps1 prüft die Regel und erlaubt bei Bedarf eingehend TCP 8745 für die Server-EXE im privaten Netzwerkprofil. " +
                "Windows fragt nach Administratorrechten. Die Regel bleibt auch nach dem Ausschalten bestehen.",
                "LANlib · Internetzugriff", MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes) return;
            Viewport.IsEnabled = false;
            using var helper = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = true, Verb = "runas", Arguments = InternetFirewall.Command,
                WorkingDirectory = Environment.SystemDirectory
            }) ?? throw new IOException("Windows konnte die Einrichtung nicht starten.");
            await helper.WaitForExitAsync();
            if (helper.ExitCode == 0)
                MessageBox.Show(this, "Die Windows-Firewallregel für TCP 8745 ist eingerichtet. Sie gilt im privaten Netzwerkprofil.",
                    "LANlib · Internetzugriff");
        }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223) { }
        catch (Exception e) { MessageBox.Show(this, e.Message, "LANlib · Firewall"); }
        finally
        {
            maintaining = false;
            Viewport.IsEnabled = true;
        }
    }

    async void RepairLancade(ServerView sender)
    {
        if (sender != view || !managed || run != null || maintaining || !online || updates.Status.Busy) return;
        maintaining = true;
        try
        {
            if (MessageBox.Show(this, "Dem Windows-Dienst LANlib Änderungsrechte im Unterordner „lancade-github“ " +
                "des registrierten Paketordners geben?\n\nWindows fragt nach Administratorrechten. " +
                "Anschließend prüft der Dienst den LANcade-Import erneut.",
                "LANcade · Ordnerzugriff reparieren", MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes) return;
            Viewport.IsEnabled = false;
            using var helper = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = true, Verb = "runas", Arguments = LancadeAccess.Command,
                WorkingDirectory = Environment.SystemDirectory
            }) ?? throw new IOException("Windows konnte die Reparatur nicht starten.");
            await helper.WaitForExitAsync();
            if (helper.ExitCode == 0 && sender == view && sender.CoreWebView2.Source == Origin.AbsoluteUri)
                sender.CoreWebView2.PostWebMessageAsString("lancade-access-repaired");
        }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223) { }
        catch (Exception e) { MessageBox.Show(this, e.Message, "LANcade · Ordnerzugriff"); }
        finally
        {
            maintaining = false;
            Viewport.IsEnabled = true;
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
        if (!string.IsNullOrWhiteSpace(path))
            try { path = Path.GetFullPath(path, AppContext.BaseDirectory); }
            catch (ArgumentException) { path = ""; }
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
                files.Settings.Change(options => options with { PackageRoot = PortableSettings.Relative(path, AppContext.BaseDirectory) });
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
