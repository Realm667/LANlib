using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Runtime.CompilerServices;
using System.ComponentModel;
using System.Windows.Threading;
using LANlib;
using Microsoft.Win32;

public partial class ServerWindow : Window
{
    readonly string config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LANlib", "Server", "folder.txt");
    CancellationTokenSource? run;
    Catalog? catalog;
    NetworkHub? hub;
    bool closing;
    string? importError;

    ServiceStatus? service;
    bool checkingService;

    async Task<bool> DetectService()
    {
        if (checkingService || run != null) return true;
        checkingService = true;
        try
        {
            service = await Task.Run(ServiceStatus.Read);
            Standalone.Visibility = service == null ? Visibility.Visible : Visibility.Collapsed;
            ServicePanel.Visibility = service == null ? Visibility.Collapsed : Visibility.Visible;
            State.Text = service?.Label ?? "Gestoppt";
            if (service == null) return false;
            ServiceActions.IsEnabled = false;
            ServiceInfo.Text = service.Label;
            if (service.Running)
            {
                try
                {
                    using var client = new System.Net.Sockets.TcpClient();
                    await client.ConnectAsync("127.0.0.1", 8743).WaitAsync(TimeSpan.FromSeconds(1));
                    ServiceInfo.Text = $"Online   ·   {Environment.MachineName}:8743";
                    ServiceActions.IsEnabled = true;
                }
                catch (Exception ex) when (ex is System.Net.Sockets.SocketException or TimeoutException)
                {
                    ServiceInfo.Text = "Dienst läuft · Warte auf Server oder Pflichtupdate …";
                }
            }
            return true;
        }
        finally { checkingService = false; }
    }

    public ServerWindow(bool resume = false)
    {
        InitializeComponent();
        ServerTaskbar.Attach(this);
        Title = "LANlib Server · " + Updates.Current;
        ClientLink.Visibility = ClientDistribution.Available ? Visibility.Visible : Visibility.Collapsed;
        ClientLink.Content = "Client " + Updates.Current + " · Link kopieren";
        if (File.Exists(config)) Folder.Text = File.ReadAllText(config);
        var local = Path.Combine(AppContext.BaseDirectory, "games");
        if (!Directory.Exists(Folder.Text) && Directory.Exists(local)) Folder.Text = local;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        var imports = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        imports.Tick += (_, _) => RenderImports(catalog?.Imports() ?? []);
        imports.Start();
        ServiceLink.Visibility = ClientLink.Visibility;
        Standalone.Visibility = Visibility.Collapsed;
        State.Text = "Dienst wird geprüft …";
        Power.IsEnabled = false;
        Loaded += async (_, _) =>
        {
            var managed = await DetectService();
            Power.IsEnabled = true;
            if (IsVisible && resume && !managed && Directory.Exists(Folder.Text)) Toggle(this, new());
        };
        timer.Tick += async (_, _) =>
        {
            if (run == null) await DetectService();
            else Render();
        };
        StartupUpdate.Monitor(this, UpdateNotice, () => new Updates(Updates.Server),
            () => !Packages.IsEnabled || checkingService || run != null && (hub == null || hub.Busy),
            () => run != null && !run.IsCancellationRequested ? ["--resume"] : []);
        timer.Start();
        Closing += (_, e) =>
        {
            if (run == null) return;
            e.Cancel = closing = true;
            run.Cancel();
        };
        Closed += (_, _) => { timer.Stop(); imports.Stop(); };
    }

    void CopyClient(object sender, RoutedEventArgs args)
    {
        try { Clipboard.SetText($"https://{Environment.MachineName}:8743/updates/LANlib.exe"); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Zwischenablage"); }
    }

    void Choose(object sender, RoutedEventArgs args)
    {
        var dialog = new OpenFolderDialog { Title = "Paketordner auswählen" };
        if (dialog.ShowDialog(this) == true) Folder.Text = dialog.FolderName;
    }

    async void Toggle(object sender, RoutedEventArgs args)
    {
        if (run != null) { run.Cancel(); return; }
        if (await DetectService() || !IsVisible) return;
        string path = Folder.Text.Trim(' ', '"');
        if (!Directory.Exists(path)) { Choose(sender, args); path = Folder.Text; }
        if (!Directory.Exists(path)) return;
        using var cancel = new CancellationTokenSource();
        run = cancel;
        Browse.IsEnabled = Folder.IsEnabled = false;
        Power.Content = "Server stoppen";
        State.Text = "Startet …";
        try
        {
            await Task.Run(() => Hosting.Run([path], (files, network, pin) => Dispatcher.Invoke(() =>
            {
                (catalog, hub) = (files, network);
                Controls.IsEnabled = LancadeBox.IsEnabled = Queue.IsEnabled = true;
                State.Text = $"Online   ·   {Environment.MachineName}:8743";
                Fingerprint.Text = "SHA-256   " + pin;
                EnabledBox.IsChecked = network.Status().Policy.Enabled;
                Limit.Text = network.Rate.Limit.ToString();
                File.WriteAllText(config, path);
                Render();
            }), cancel.Token));
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception ex) { MessageBox.Show(this, ex.GetBaseException().Message, "Serverstart"); }
        finally
        {
            run = null;
            catalog = null;
            RenderImports([]);
            hub = null;
            Browse.IsEnabled = Folder.IsEnabled = true;
            Controls.IsEnabled = LancadeBox.IsEnabled = Queue.IsEnabled = false;
            Power.Content = "Server starten";
            State.Text = "Gestoppt";
            LancadeBox.IsChecked = false;
            LancadeInfo.Text = Summary.Text = Fingerprint.Text = "";
            Computers.Items.Clear();
            ClientTitle.Text = "Verbundene PCs";
            Packages.Items.Clear();
            PackageTitle.Text = "Spielepakete";
            if (closing) Close();
        }
    }

    record RowInfo(string Id, string Title, string Subtitle, string Status, string Hint, bool Available = true);
    record PackageInfo(string Hash, string Name, string Version, string State, string Details,
        string Size, string Genre, string Color, string Ready) : RowInfo(Hash, Name, Version, State, Details);
    record ComputerInfo(string Key, string Name, string Address, string Activity, string Details,
        bool CanPrepare, string Rates, string? RealName, string PlayerColor, BitmapSource? Avatar)
        : RowInfo(Key, Name, Address, Activity, Details, CanPrepare);

    readonly ConditionalWeakTable<PlayerAvatar, BitmapSource> avatarImages = new();
    BitmapSource? AvatarImage(PlayerAvatar? avatar)
    {
        if (avatar?.Pixels?.Length != PlayerAvatar.ByteCount) return null;
        return avatarImages.GetValue(avatar, static picture =>
        {
            var image = BitmapSource.Create(PlayerAvatar.Side, PlayerAvatar.Side, 96, 96,
                PixelFormats.Bgra32, null, picture.Pixels!, PlayerAvatar.Stride);
            image.Freeze();
            return image;
        });
    }

    sealed class Choice(RowInfo info, bool selected) : INotifyPropertyChanged
    {
        public RowInfo Info => info;
        public bool Checked
        {
            get;
            set
            {
                field = value;
                PropertyChanged?.Invoke(this, new(nameof(Checked)));
            }
        } = selected;
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    static IEnumerable<string> Selected(DataGrid grid) => grid.Items.Cast<Choice>()
        .Where(c => c.Checked && c.Info.Available).Select(c => c.Info.Id);

    void ToggleRow(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DataGridRow { Item: Choice choice } || !choice.Info.Available) return;
        choice.Checked = !choice.Checked;
        e.Handled = true;
    }

    static void Rows(DataGrid grid, IEnumerable<RowInfo> rows)
    {
        var selected = Selected(grid).ToHashSet();
        int i = 0;
        foreach (var info in rows)
        {
            if (i == grid.Items.Count) grid.Items.Add(new Choice(info, info.Available && selected.Contains(info.Id)));
            else if (((Choice)grid.Items[i]).Info != info)
                grid.Items[i] = new Choice(info, info.Available && selected.Contains(info.Id));
            i++;
        }
        while (grid.Items.Count > i) grid.Items.RemoveAt(grid.Items.Count - 1);
    }

    void RenderTables(Release[] files, Snapshot state)
    {
        PackageTitle.Text = $"Spielepakete   ·   {files.Length}";
        ClientTitle.Text = $"Verbundene PCs   ·   {state.Clients.Length}";
        Rows(Packages, files.Select(r =>
        {
            string genre = string.IsNullOrWhiteSpace(r.Details?.Genre) ? "–" : r.Details.Genre;
            string size = r.Bytes >= 1073741824 ? $"{r.Bytes / 1073741824d:N2} GB" :
                r.Bytes >= 1048576 ? $"{r.Bytes / 1048576d:N2} MB" : $"{r.Bytes / 1024d:N1} KB";
            int ready = state.Clients.Count(c => c.Ready?.Contains(r.Hash) == true);
            return new PackageInfo(r.Hash, r.Game.Title, r.Game.Version, r.Status.ToString(),
                $"{r.Label}   ·   {size}\n{genre}\n{state.Summary(r.Hash)}",
                size, genre, r.Status.ColorHex(), $"{ready}/{state.Clients.Length}");
        }));
        Rows(Computers, state.Clients.Select(c =>
        {
            string rates = $"↓ {c.Down / 1048576d:N1}  ↑ {c.Up / 1048576d:N1} MB/s";
            string activity = c.Activity ?? (string.IsNullOrWhiteSpace(c.Status) ? "Verbunden" : c.Status);
            string address = c.Computer == null ? c.Address : $"{c.Computer} · {c.Address}";
            return new ComputerInfo(c.Id.ToString(), c.Name, address, activity,
                $"{c.Name}   ·   {address}\n{activity}   ·   {rates}\n{string.Join(", ", c.Games)}".TrimEnd(),
                c.CanPrepare, rates, c.RealName, c.PlayerColor ?? "#F5F4FF", AvatarImage(c.Avatar));
        }));
    }

    void RenderImports(PackageProgress[] snapshot)
    {
        var rows = ImportRows.Items;
        if (snapshot.Length == 0 && rows.Count == 0) return;
        ImportPanel.Visibility = snapshot.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        ImportTitle.Text = $"Import · {snapshot.Length}";
        ImportScroll.MaxHeight = ActualHeight < 740 ? 30 : 90;
        for (int i = 0; i < snapshot.Length; i++)
        {
            if (i == rows.Count) rows.Add(snapshot[i]);
            else if ((PackageProgress)rows[i] != snapshot[i]) rows[i] = snapshot[i];
        }
        while (rows.Count > snapshot.Length) rows.RemoveAt(rows.Count - 1);
    }

    void Render()
    {
        if (catalog == null || hub == null) return;
        var state = hub.Status();
        var files = catalog.Current().OrderBy(r => r.Game.Title).ToArray();
        RenderTables(files, state);
        LancadeBox.IsChecked = catalog.LancadeEnabled;
        LancadeInfo.ToolTip = LancadeInfo.Text = catalog.LancadeEnabled ? catalog.LancadeMessage : "";
        Summary.Text = $"{catalog.Message}   ·   {state.Saved / 1048576d:N2} MB über P2P";
        var error = catalog.Errors.FirstOrDefault();
        if (error != null) Hint.Text = error;
        else if (Hint.Text == importError) Hint.Text = "Spiele und Ziel-PCs auswählen, um Archive vorzuladen.";
        importError = error;
    }

    void ToggleLancade(object sender, RoutedEventArgs args)
    {
        try { catalog?.EnableLancade(LancadeBox.IsChecked == true); }
        catch (Exception ex) { Hint.Text = ex.Message; }
        Render();
    }

    void Apply(object sender, RoutedEventArgs args)
    {
        try
        {
            Hint.Text = int.TryParse(Limit.Text, out int limit) && hub!.Change(new Policy(EnabledBox.IsChecked == true, limit))
                ? "Netzwerkeinstellungen gespeichert." : "Limit zwischen 0 und 10000 MB/s eingeben.";
        }
        catch (IOException e) { Hint.Text = e.Message; }
    }

    void Prepare(object sender, RoutedEventArgs args)
    {
        var clients = Selected(Computers).Select(Guid.Parse).ToArray();
        Hint.Text = hub!.Prepare(new(clients, Selected(Packages).ToArray()))
            ? "Vorbereitung angefordert." : "Spiele und verfügbare Ziel-PCs auswählen.";
        Render();
    }

    void Web(object sender, RoutedEventArgs args) =>
        Process.Start(new ProcessStartInfo("https://localhost:8743/") { UseShellExecute = true });

    void Metadata(object sender, RoutedEventArgs args)
    {
        var selected = Selected(Packages).ToArray();
        if (selected.Length != 1 || catalog == null || !catalog.Files.TryGetValue(selected[0], out var entry))
        {
            Hint.Text = "Genau ein Spiel für die Metadaten auswählen.";
            return;
        }
        Edit(entry);
    }

    void Edit(Entry entry)
    {
        try
        {
            var editor = new MetadataEditor(this, entry);
            if (editor.ShowDialog() == true)
            {
                catalog?.RefreshMetadata();
                Hint.Text = "Metadaten gespeichert. Der Katalog wird aktualisiert.";
            }
        }
        catch (Exception ex) { Hint.Text = ex.Message; }
    }

}
