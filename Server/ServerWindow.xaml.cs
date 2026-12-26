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

    public ServerWindow()
    {
        InitializeComponent();
        Title = "LANlib Server · " + Updates.Current;
        ClientLink.Visibility = ClientDistribution.Available ? Visibility.Visible : Visibility.Collapsed;
        ClientLink.Content = "Client " + Updates.Current + " · Link kopieren";
        if (File.Exists(config)) Folder.Text = File.ReadAllText(config);
        var local = Path.Combine(AppContext.BaseDirectory, "games");
        if (!Directory.Exists(Folder.Text) && Directory.Exists(local)) Folder.Text = local;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) => Render();
        timer.Start();
        Closing += (_, e) =>
        {
            if (run == null) return;
            e.Cancel = closing = true;
            run.Cancel();
        };
        Closed += (_, _) => timer.Stop();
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
                Controls.IsEnabled = Queue.IsEnabled = true;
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
            hub = null;
            RoundButton.IsEnabled = false;
            EndRound.Visibility = Visibility.Collapsed;
            RoundText.Text = "";
            Browse.IsEnabled = Folder.IsEnabled = true;
            Controls.IsEnabled = Queue.IsEnabled = false;
            Power.Content = "Server starten";
            State.Text = "Gestoppt";
            Summary.Text = Fingerprint.Text = "";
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

    void Render()
    {
        if (catalog == null || hub == null) return;
        var state = hub.Status();
        var files = catalog.Current().OrderBy(r => r.Game.Title).ToArray();
        RenderTables(files, state);
        var poll = state.Poll;
        string Label(string hash) => files.FirstOrDefault(r => r.Hash == hash)?.Game.Title ?? "Paket geändert";
        RoundButton.IsEnabled = poll?.Started != true;
        RoundButton.Content = poll == null ? "Runde anlegen" : poll.Winner == null ? "Auswerten" :
            poll.Started ? "Eingeladen" : "Runde starten";
        EndRound.Visibility = poll == null ? Visibility.Collapsed : Visibility.Visible;
        RoundText.Text = poll == null ? "Ein Spiel direkt wählen oder mehrere zur Abstimmung stellen." :
            poll.Winner is { } winner ? Label(winner) + "  ·  " + state.Summary(winner) :
            string.Join("   ·   ", poll.Hashes.Select((h, i) => $"{Label(h)}  {poll.Votes[i]}"));
        RoundText.ToolTip = RoundText.Text;
        Summary.Text = $"{catalog.Message}   ·   {state.Saved / 1048576d:N2} MB über P2P";
        if (catalog.Errors.Length > 0) Hint.Text = catalog.Errors[0];
    }

    void RoundClick(object sender, RoutedEventArgs args) => ChangeRound(false);
    void EndClick(object sender, RoutedEventArgs args) => ChangeRound(true);
    void ChangeRound(bool end)
    {
        if (hub == null) return;
        var poll = hub.Status().Poll;
        string action = end ? "end" : poll == null ? "open" : poll.Winner == null ? "close" : "start";
        Hint.Text = hub.Round(new(action, Selected(Packages).ToArray(), poll?.Id))
            ? action == "start" ? "Einladung an alle verbundenen PCs gesendet." : "Runde aktualisiert."
            : action == "close" ? "Bei Gleichstand genau einen der führenden Titel markieren."
            : "Bitte 1 bis 32 aktuelle Pakete wählen.";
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
