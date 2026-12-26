using LANlib;
using Microsoft.Win32;
using System.Globalization;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;

enum ArtworkRole { TitleArt, Logo, Screenshot }

public partial class MetadataEditor : Window
{
    readonly Entry entry;
    readonly XElement original;
    readonly List<Artwork> shots = [];
    readonly Dictionary<string, bool?> flags = [];
    Artwork? cover, logo;
    bool busy;

    internal MetadataEditor(Window owner, Entry item)
    {
        Owner = owner;
        InitializeComponent();
        Resources.MergedDictionaries.Add(owner.Resources);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 12);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width - 12);
        entry = item;
        original = Sidecar.Load(entry.Path);
        string Field(string key) => (string?)original.Element(key) ?? "";
        var game = entry.Info.Game;
        static string Size(long bytes) => bytes < 1048576 ? $"{bytes / 1024d:N1} KiB" : $"{bytes / 1048576d:N1} MiB";
        PackageInfo.Text = $"{game.Id}   ·   v{game.Version}   ·   Archiv {Size(entry.Info.Bytes)}   ·   Entpackt {Size(entry.Info.Expanded)}";
        GameTitle.Text = original.Element("Title")?.Value ?? game.Title;
        Description.Text = Field("Description");
        PlayersMin.Text = Field("PlayersMin");
        PlayersMax.Text = Field("PlayersMax");
        PackageDate.Text = Field("PackageDate");
        Year.Text = Field("Year");
        Genre.Text = Field("Genre");
        Video.Text = Field("YouTube");
        Favorite.IsChecked = bool.TryParse(Field("Favorite"), out var favorite) && favorite;
        var current = Sidecar.ReadStatus(original);
        foreach (var status in Enum.GetValues<GameStatus>())
            StatusOptions.Children.Add(new RadioButton
            {
                Content = status.ToString(), Tag = status, IsChecked = current == status,
                Foreground = (Brush)new BrushConverter().ConvertFromString(status.ColorHex())!,
                FontWeight = FontWeights.SemiBold, VerticalContentAlignment = VerticalAlignment.Center,
                Margin = new Thickness(14, 0, 0, 0)
            });
        foreach (var (key, label) in new[] {
            ("Coop", "Koop"), ("Pvp", "PvP"), ("Team", "Teamspiel"), ("FreeForAll", "Jeder gegen jeden"),
            ("GameServer", "Spielserver"), ("Controller", "Controller"), ("Internet", "Internet") })
        {
            flags[key] = bool.TryParse(Field(key), out var value) ? value : null;
            var button = new Button { Padding = new Thickness(7, 5, 7, 5), FontSize = 13, MinWidth = 65 };
            void Refresh()
            {
                button.Content = flags[key] switch { true => "Ja", false => "Nein", null => "Offen" };
                button.Foreground = flags[key] switch { true => Brushes.Aquamarine, false => Brushes.LightPink, null => Brushes.Lavender };
            }
            button.Click += (_, _) =>
            {
                flags[key] = flags[key] switch { null => true, true => false, false => null };
                Refresh();
            };
            Refresh();
            var row = new DockPanel { Margin = new Thickness(0, 4, 12, 4) };
            DockPanel.SetDock(button, Dock.Right);
            row.Children.Add(button);
            row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap, FontSize = 14 });
            Modes.Children.Add(row);
        }
        Closing += (_, args) => args.Cancel = busy;
        Loaded += async (_, _) => await LoadExisting();
    }

    async Task LoadExisting()
    {
        SetBusy(true);
        try
        {
            var title = Sidecar.TitleArtName(entry.Path, original);
            if (title.Length > 0) cover = await Task.Run(() => Artwork.Existing(entry.Path, title));
            if (Sidecar.LogoName(entry.Path, original) is { Length: > 0 } logoName)
                logo = await Task.Run(() => Artwork.Existing(entry.Path, logoName));
            foreach (var element in original.Element("Screenshots")?.Elements("Image") ?? [])
                shots.Add(await Task.Run(() => Artwork.Existing(entry.Path, element.Value)));
            RenderImages();
            if (cover is { Preview: null } || logo is { Preview: null } || shots.Any(shot => shot.Preview == null))
                Feedback.Text = "Fehlende oder ungültige Bilder bitte ersetzen oder entfernen.";
        }
        finally { SetBusy(false); }
    }

    void SetBusy(bool value)
    {
        busy = value;
        Fields.IsEnabled = SaveButton.IsEnabled = CancelButton.IsEnabled = !value;
    }

    void RenderImages()
    {
        Cover.Source = cover?.Preview;
        Cover.ToolTip = cover?.Name;
        CoverHint.Text = cover?.Preview == null ? "Bild hier ablegen" : "Bild ersetzen";
        LogoArt.Source = logo?.Preview;
        LogoArt.ToolTip = logo?.Name;
        LogoHint.Visibility = logo?.Preview == null ? Visibility.Visible : Visibility.Collapsed;
        LogoDropHint.Text = logo == null ? "Logo hier ablegen" : "Logo ersetzen";
        ClearLogo.Visibility = logo == null ? Visibility.Collapsed : Visibility.Visible;
        TilePreview.Background = new ImageBrush(TileArtwork.Compose(cover?.Preview, logo?.Preview))
            { Stretch = Stretch.UniformToFill };
        Gallery.Children.Clear();
        ShotTitle.Text = $"Screenshots   {shots.Count}/24";
        foreach (var shot in shots)
        {
            var tile = new StackPanel { Margin = new Thickness(5), ToolTip = shot.Name };
            if (shot.Preview != null)
                tile.Children.Add(new Image { Source = shot.Preview, Height = 88, Stretch = Stretch.UniformToFill });
            else
                tile.Children.Add(new TextBlock { Text = "Bild fehlt", Height = 88, Foreground = Brushes.LightPink });
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            void Action(string caption, string hint, int offset)
            {
                var button = new Button
                {
                    Content = caption, ToolTip = hint, Margin = new Thickness(2, 5, 2, 0), Padding = new Thickness(9, 3, 9, 3),
                    IsEnabled = offset == 0 || shots.IndexOf(shot) + offset >= 0 && shots.IndexOf(shot) + offset < shots.Count
                };
                System.Windows.Automation.AutomationProperties.SetName(button, hint);
                button.Click += (_, _) =>
                {
                    int from = shots.IndexOf(shot);
                    shots.RemoveAt(from);
                    if (offset != 0) shots.Insert(from + offset, shot);
                    RenderImages();
                };
                actions.Children.Add(button);
            }
            Action("←", "Nach vorne", -1);
            Action("→", "Nach hinten", 1);
            Action("×", "Aus Galerie entfernen", 0);
            tile.Children.Add(actions);
            Gallery.Children.Add(tile);
        }
    }

    void PreviewFiles(object sender, DragEventArgs e)
    {
        var zone = (Border)sender;
        bool valid = !busy && e.Data.GetData(DataFormats.FileDrop) is string[] files &&
            files.Length > 0 && (zone == ShotsZone || files.Length == 1) &&
            files.All(file => Sidecar.ImageName(Path.GetFileName(file)));
        e.Effects = valid ? DragDropEffects.Copy : DragDropEffects.None;
        zone.BorderBrush = valid ? Brushes.Turquoise : Brushes.LightPink;
        e.Handled = true;
    }

    void LeaveZone(object sender, DragEventArgs e) => ((Border)sender).ClearValue(Border.BorderBrushProperty);

    async void DropFiles(object sender, DragEventArgs e)
    {
        LeaveZone(sender, e);
        e.Handled = true;
        e.Effects = DragDropEffects.Copy;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
            await Import(files, sender == CoverZone ? ArtworkRole.TitleArt :
                sender == LogoZone ? ArtworkRole.Logo : ArtworkRole.Screenshot);
    }

    void PickCover(object sender, RoutedEventArgs args) => ChooseFiles(ArtworkRole.TitleArt);
    void PickLogo(object sender, RoutedEventArgs args) => ChooseFiles(ArtworkRole.Logo);
    void PickShots(object sender, RoutedEventArgs args) => ChooseFiles(ArtworkRole.Screenshot);
    void RemoveLogo(object sender, RoutedEventArgs args)
    {
        logo = null;
        Feedback.Text = "";
        RenderImages();
    }

    async void ChooseFiles(ArtworkRole role)
    {
        var dialog = new OpenFileDialog { Filter = "Bilder|*.jpg;*.jpeg;*.png", Multiselect = role == ArtworkRole.Screenshot };
        if (dialog.ShowDialog(this) == true) await Import(dialog.FileNames, role);
    }

    internal async Task Import(string[] files, ArtworkRole role)
    {
        if (busy) return;
        SetBusy(true);
        try
        {
            if (role != ArtworkRole.Screenshot && files.Length != 1) throw new InvalidDataException("Ein einzelnes Bild auswählen.");
            if (role == ArtworkRole.Screenshot && shots.Count + files.Length > 24) throw new InvalidDataException("Maximal 24 Screenshots pro Spiel.");
            var images = await Task.Run(() => files.Select(file => Artwork.Import(file, role)).ToArray());
            if (role == ArtworkRole.TitleArt) cover = images[0];
            else if (role == ArtworkRole.Logo) logo = images[0];
            else shots.AddRange(images);
            Feedback.Text = "";
            RenderImages();
        }
        catch (Exception ex) { Feedback.Text = ex.Message; }
        finally { SetBusy(false); }
    }

    XElement EditedXml()
    {
        if (string.IsNullOrWhiteSpace(GameTitle.Text)) throw new InvalidDataException("Bitte einen Spieltitel eingeben.");
        if (cover is { Preview: null } || logo is { Preview: null } || shots.Any(s => s.Preview == null))
            throw new InvalidDataException("Bitte fehlende Bilder ersetzen oder entfernen.");
        if (shots.Count > 24) throw new InvalidDataException("Maximal 24 Screenshots pro Spiel.");
        var xml = new XElement(original);
        void Number(string name, TextBox input, string label)
        {
            var text = input.Text.Trim();
            if (text.Length != 0 && (!int.TryParse(text, out int n) || n < 1 || name == "Year" && n is < 1000 or > 9999))
                throw new InvalidDataException(label + " prüfen.");
            xml.SetElementValue(name, text);
        }
        Number("PlayersMin", PlayersMin, "Minimale Spielerzahl");
        Number("PlayersMax", PlayersMax, "Maximale Spielerzahl");
        Number("Year", Year, "Erscheinungsjahr");
        if (int.TryParse(PlayersMin.Text, out int min) && int.TryParse(PlayersMax.Text, out int max) && min > max)
            throw new InvalidDataException("Die minimale Spielerzahl übersteigt die maximale.");
        if (!DateOnly.TryParseExact(PackageDate.Text.Trim(), ["yyyy-MM-dd", "dd.MM.yyyy"],
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            throw new InvalidDataException("Paketdatum als TT.MM.JJJJ oder JJJJ-MM-TT eingeben.");
        if (Video.Text.Trim().Length != 0 && !Sidecar.IsVideo(Video.Text.Trim()))
            throw new InvalidDataException("Bitte einen YouTube-Link mit https:// eingeben.");
        xml.SetElementValue("Title", GameTitle.Text.Trim());
        xml.SetElementValue("Description", Description.Text.Trim());
        xml.SetElementValue("PackageDate", date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        xml.SetElementValue("Genre", Genre.Text.Trim());
        xml.SetElementValue("Favorite", Favorite.IsChecked == true);
        xml.SetElementValue("Status", StatusOptions.Children.OfType<RadioButton>().Single(b => b.IsChecked == true).Tag);
        xml.SetElementValue("YouTube", Video.Text.Trim());
        foreach (var (name, state) in flags) xml.SetElementValue(name, state?.ToString().ToLowerInvariant() ?? "");
        xml.SetElementValue("TitleArt", cover?.Name ?? "");
        xml.SetElementValue("Logo", logo?.Name ?? "");
        var gallery = xml.Element("Screenshots");
        if (gallery == null) xml.Add(gallery = new XElement("Screenshots"));
        gallery.Elements("Image").Remove();
        gallery.Add(shots.Select(s => new XElement("Image", s.Name)));
        return xml;
    }

    async void Save(object sender, RoutedEventArgs args)
    {
        if (busy) return;
        SetBusy(true);
        try
        {
            var xml = EditedXml();
            IEnumerable<Artwork> assets = shots;
            if (cover != null) assets = assets.Prepend(cover);
            if (logo != null) assets = assets.Prepend(logo);
            await Task.Run(() => Commit(xml, assets.ToArray()));
        }
        catch (Exception ex)
        {
            Feedback.Text = ex.Message;
            return;
        }
        finally { SetBusy(false); }
        DialogResult = true;
    }

    void Commit(XElement xml, Artwork[] assets)
    {
        using var archive = File.OpenRead(entry.Path);
        if (archive.Length != entry.Info.Bytes || File.GetLastWriteTimeUtc(entry.Path) != entry.Modified)
            throw new IOException("Das Paket wurde aktualisiert. Bitte den Editor erneut öffnen.");
        var created = new List<string>();
        try
        {
            foreach (var asset in assets) asset.CopyTo(entry.Path, created);
            Sidecar.Parse(entry.Path, xml);
            if (!XNode.DeepEquals(original, Sidecar.Load(entry.Path)))
                throw new IOException("Metadaten wurden zwischenzeitlich geändert. Bitte den Editor erneut öffnen.");
            Sidecar.Save(entry.Path, xml);
        }
        catch
        {
            foreach (var path in created) File.Delete(path);
            throw;
        }
    }
}

sealed class Artwork(string name, BitmapSource? preview, string? source)
{
    public string Name { get; } = name;
    public BitmapSource? Preview { get; } = preview;

    public static Artwork Existing(string file, string name)
    {
        try { return new(name, Decode(File.ReadAllBytes(Sidecar.Asset(file, name))), null); }
        catch (Exception) { return new(name, null, null); }
    }

    public static Artwork Import(string path, ArtworkRole role)
    {
        var bytes = Read(path);
        string prefix = role switch { ArtworkRole.TitleArt => "titleart", ArtworkRole.Logo => "logo", _ => "bild" };
        string name = prefix + "." + Convert.ToHexString(SHA256.HashData(bytes)) + Path.GetExtension(path).ToLowerInvariant();
        return new(name, Decode(bytes), path);
    }

    static byte[] Read(string path)
    {
        using var stream = File.OpenRead(path);
        if (!Sidecar.ImageName(Path.GetFileName(path)) || stream.Length is 0 or > 16 * 1024 * 1024)
            throw new InvalidDataException("Bitte PNG oder JPEG mit maximal 16 MiB auswählen.");
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    static BitmapSource Decode(byte[] bytes)
    {
        using var input = new MemoryStream(bytes);
        var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None);
        if (decoder is not (PngBitmapDecoder or JpegBitmapDecoder)) throw new InvalidDataException("Nur PNG und JPEG sind möglich.");
        var frame = decoder.Frames[0];
        input.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        if (frame.PixelWidth >= frame.PixelHeight) image.DecodePixelWidth = Math.Min(850, frame.PixelWidth);
        else image.DecodePixelHeight = Math.Min(850, frame.PixelHeight);
        image.StreamSource = input;
        image.EndInit();
        image.Freeze();
        return image;
    }

    public void CopyTo(string file, List<string> created)
    {
        if (source == null) return;
        string folder = Sidecar.Folder(file);
        if (File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Metadatenordner prüfen.");
        string target = Path.Combine(folder, Name);
        byte[] bytes = Read(source);
        if (!Name.Contains(Convert.ToHexString(SHA256.HashData(bytes))))
            throw new IOException("Ein ausgewähltes Bild wurde verändert. Bitte erneut hinzufügen.");
        if (File.Exists(target))
        {
            if (!Read(Sidecar.Asset(file, Name)).AsSpan().SequenceEqual(bytes)) throw new IOException("Bilddatei bereits belegt.");
            return;
        }
        using var stream = new FileStream(target, FileMode.CreateNew);
        created.Add(target);
        stream.Write(bytes);
    }
}
