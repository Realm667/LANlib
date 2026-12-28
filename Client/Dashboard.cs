using System.IO;
using System.Net;
using System.Net.Http;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QRCoder;

namespace LANlib;

public partial class MainWindow
{
    PlayerProfile? profile;
    Brush? playerBrush;
    PlayerAvatar? playerAvatar;
    void SetPlayer(PeerSession session) => session.SetPlayer(PlayerName, profile?.RealName, profile?.Color, playerAvatar);
    bool legacyProfile;
    string? guest;
    string? PlayerName => profile?.Nickname ?? guest;
    CancellationTokenSource? loginCancel;
    string ProfilePath => Path.Combine(data, "landash.bin");

    Account? ReadProfile()
    {
        if (!File.Exists(ProfilePath)) return null;
        var bytes = ProtectedData.Unprotect(File.ReadAllBytes(ProfilePath), null, DataProtectionScope.CurrentUser);
        return JsonSerializer.Deserialize<Account>(bytes, Package.Json);
    }

    void LoadProfile()
    {
        Account? account;
        try { account = ReadProfile(); }
        catch (Exception) { account = null; }
        profile = account?.Profile;
        legacyProfile = account is { Independent: false };
        if (profile != null) guest = null;
        ConfigurePlayer();
        playerBrush = profile?.Color is string color && Regex.IsMatch(color, @"\A#[0-9A-Fa-f]{6}\z")
            ? (Brush?)new BrushConverter().ConvertFromString(color) : null;
        Nick.Text = PlayerName ?? "LANdash verbinden";
        Nick.Foreground = playerBrush ?? ProfileLink.Foreground;
        ProfileFullName.Text = profile?.RealName ?? "";
        ProfileFullName.Visibility = string.IsNullOrWhiteSpace(ProfileFullName.Text) ? Visibility.Collapsed : Visibility.Visible;
        ProfileLink.ToolTip = profile != null ? "LANdash · " + profile.Nickname :
            guest != null ? "Gast · " + guest : "Spielerprofil koppeln";
        LoadAvatar();
        if (peers != null) SetPlayer(peers);
    }

    void LoadAvatar()
    {
        playerAvatar = null;
        Avatar.Visibility = Visibility.Collapsed;
        Avatar.Source = null;
        if (profile?.AvatarUrl == null) return;
        try
        {
            var path = Path.Combine(data, "avatar-" + profile.ProfileId + ".img");
            if (!File.Exists(path)) return;
            using var stream = File.OpenRead(path);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.DecodePixelWidth = PlayerAvatar.Side;
            bmp.DecodePixelHeight = PlayerAvatar.Side;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = stream;
            bmp.EndInit();
            bmp.Freeze();
            var pixels = new byte[PlayerAvatar.ByteCount];
            new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0)
                .CopyPixels(pixels, PlayerAvatar.Stride, 0);
            playerAvatar = new PlayerAvatar(Guid.NewGuid(), pixels);
            Avatar.Source = bmp;
            Avatar.Visibility = Visibility.Visible;
        }
        catch (Exception) { Avatar.Source = null; }
    }

    void OpenProfile(object sender, RoutedEventArgs args)
    {
        OpenOverlay("LANdash-Profil");
        if (profile != null)
        {
            var name = new TextBlock { Text = profile.Nickname + (profile.CheckedIn ? "   ·   eingecheckt" : ""),
                FontSize = 20, Margin = new Thickness(0,0,0,18) };
            if (playerBrush != null)
            {
                name.Padding = new Thickness(12, 0, 0, 0);
                ContentList.Children.Add(new Border { BorderBrush = playerBrush,
                    BorderThickness = new Thickness(5, 0, 0, 0), Child = name });
            }
            else ContentList.Children.Add(name);
            if (profile.RealName != null) AddParagraph("Für die Serveransicht freigegeben · " + profile.RealName);
            AddParagraph("Dein Nickname erscheint in der Serverübersicht und in neu eingerichteten Spielvorlagen.");
            if (legacyProfile)
            {
                AddParagraph("Dieses Profil nutzt noch die frühere LANcade-Kopplung. Verbinde LANlib einmal separat, bevor du dich neu bei LANcade anmeldest. Deine bisherige Kopplung bleibt erhalten.");
                ContentList.Children.Add(ActionButton("LANlib separat verbinden", () => ConnectProfile(null, true), true));
            }
            AddParagraph("Dauerhaft verbunden. Mit „Profil aktualisieren“ übernimmst du Änderungen aus LANdash.");
            ContentList.Children.Add(ActionButton("Profil aktualisieren", () => ConnectProfile(null), !legacyProfile));
            ContentList.Children.Add(ActionButton("Auf diesem PC abmelden", () =>
            {
                try { ForgetProfile(); OpenProfile(sender, args); }
                catch (Exception ex) { ShowError(ex); }
            }));
            return;
        }
        DialogTitle.Text = "Anmelden";
        AddParagraph("Dein Nickname ist im LAN sichtbar. Wenn du deinen vollen Namen in LANdash freigibst, erscheint er zusätzlich am Server-PC.");
        ContentList.Children.Add(ActionButton("Mit LANdash anmelden", () => ConnectProfile(null), true));
        AddParagraph("Im Browser bestätigen oder den QR-Code mit dem Smartphone scannen.");
        AddParagraph("Deine LANcade-Anmeldung bleibt erhalten. Nur eine frühere LANlib-Kopplung wird ersetzt.");
        var input = new PasswordBox { MaxLength = 6, FontSize = 18, Padding = new Thickness(12, 6, 12, 6),
            Width = 145, Background = (Brush)FindResource("Panel"), Foreground = Brushes.White,
            CaretBrush = Brushes.White, BorderBrush = (Brush)FindResource("Muted") };
        void Pair() => ConnectProfile(input.Password);
        input.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; Pair(); } };
        AddParagraph("Kopplungscode aus LANdash → Profil → LANlib verbinden (6 Ziffern)");
        AddLoginRow(input, ActionButton("Mit Code koppeln", Pair));
        ContentList.Children.Add(new Border { Background = (Brush)FindResource("Panel"), Height = 1, Margin = new Thickness(0, 10, 0, 16) });
        AddParagraph("Ohne Konto spielen · Gastname für diese Sitzung");
        var nickname = new TextBox { MaxLength = 14, Text = guest ?? "", Width = 210 };
        void Guest()
        {
            string value = nickname.Text.Trim();
            if (value.Length == 0 || value.Any(char.IsControl))
            {
                nickname.Focus();
                return;
            }
            guest = value;
            LoadProfile();
            CloseOverlay(this, new());
        }
        nickname.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; Guest(); } };
        AddLoginRow(nickname, ActionButton(guest == null ? "Als Gast spielen" : "Gastname ändern", Guest));
        if (guest != null) ContentList.Children.Add(ActionButton("Gast abmelden", () =>
        {
            guest = null;
            LoadProfile();
            CloseOverlay(this, new());
        }));
    }

    void AddLoginRow(Control field, Button submit)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        field.Margin = new Thickness(0, 0, 12, 12);
        field.VerticalContentAlignment = VerticalAlignment.Center;
        System.Windows.Automation.AutomationProperties.SetName(field, submit.Content.ToString());
        row.Children.Add(field);
        row.Children.Add(submit);
        ContentList.Children.Add(row);
    }

    void ForgetProfile()
    {
        if (prefs.Server is { InternetToken: not null } previous) DisconnectExternal(previous);
        File.Delete(Path.Combine(data, "internet.bin"));
        File.Delete(ProfilePath);
        if (profile != null) File.Delete(Path.Combine(data, "avatar-" + profile.ProfileId + ".img"));
        LoadProfile();
    }

    void ShowChallenge(string url, string code)
    {
        ContentList.Children.Clear();
        AddParagraph("Bestätige die Anmeldung im Browser oder scanne den QR-Code mit dem Smartphone. Gib den Zugriff nur frei, wenn beide Vergleichscodes übereinstimmen.");
        var bytes = PngByteQRCodeHelper.GetQRCode(url, QRCodeGenerator.ECCLevel.M, 6);
        using var stream = new MemoryStream(bytes);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 5, 0, 20) };
        var qr = new Image { Source = image, Width = 210, Height = 210 };
        RenderOptions.SetBitmapScalingMode(qr, BitmapScalingMode.NearestNeighbor);
        panel.Children.Add(qr);
        var details = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(28, 0, 0, 0) };
        details.Children.Add(new TextBlock { Text = "Vergleichscode", Foreground = (Brush)FindResource("Muted") });
        details.Children.Add(new TextBlock { Text = code, FontFamily = new FontFamily("Consolas"),
            FontWeight = FontWeights.Bold, FontSize = 36, Margin = new Thickness(0, 3, 0, 10) });
        var hint = new TextBlock { Text = "Warte auf Freigabe · 5 Minuten gültig", TextWrapping = TextWrapping.Wrap, MaxWidth = 350 };
        void LaunchBrowser()
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception) { hint.Text = "Browser nicht verfügbar. Bitte den QR-Code scannen."; }
        }
        details.Children.Add(ActionButton("LANdash öffnen", LaunchBrowser, true));
        details.Children.Add(hint);
        panel.Children.Add(details);
        ContentList.Children.Add(panel);
        AddParagraph("Bestätige die Freigabe für LANlib. Dein Profil wird für dieses Windows-Konto gespeichert.");
        ContentList.Children.Add(ActionButton("Abbrechen", () => OpenProfile(this, new())));
        LaunchBrowser();
    }

    async void ConnectProfile(string? code, bool separate = false)
    {
        bool refresh = profile != null && !separate;
        if (code != null && !Regex.IsMatch(code, @"\A[0-9]{6}\z"))
        {
            MessageBox.Show(this, "Bitte den sechsstelligen Einmalcode eingeben.");
            return;
        }
        OpenOverlay(refresh ? "Profil aktualisieren" : "Mit LANdash anmelden");
        AddParagraph("Verbindung zu LANdash wird hergestellt …");
        using var request = new CancellationTokenSource();
        loginCancel = request;
        var cancel = request.Token;
        string? error = null;
        try
        {
            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
                { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 2 * 1024 * 1024 };
            var api = new DashboardApi(http);
            var account = refresh ? await api.Refresh(ReadProfile() ?? throw new IOException("Profil fehlt."), cancel)
                : code != null ? await api.Pair(code, cancel) : await api.Login(ShowChallenge, cancel);
            cancel.ThrowIfCancellationRequested();
            if (account.Profile.ProfileId != profile?.ProfileId && prefs.Server is { InternetToken: not null } previous)
                DisconnectExternal(previous);
            var encrypted = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(account, Package.Json),
                null, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(ProfilePath + ".tmp", encrypted);
            File.Move(ProfilePath + ".tmp", ProfilePath, true);
            LoadProfile();
            ContentList.Children.Clear();
            AddParagraph("Profil gespeichert. Avatar wird geladen …");
            await UpdateAvatar(http, account.Profile, cancel);
            if (!cancel.IsCancellationRequested) LoadProfile();
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return; }
        catch (ProfileDisconnectedException) when (refresh)
        {
            if (cancel.IsCancellationRequested) return;
            error = "Die Kopplung wurde in LANdash aufgehoben oder ersetzt. Bitte erneut anmelden.";
            try { ForgetProfile(); }
            catch (Exception) { error = "Die lokale Kopplung konnte nicht entfernt werden."; }
        }
        catch (HttpRequestException ex) when (!refresh && ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.Gone)
        {
            error = code != null ? "Kopplungscode ungültig oder abgelaufen." :
                ex.StatusCode == HttpStatusCode.Forbidden ? "Anmeldung abgelehnt." : "Anmeldung abgelaufen. Bitte erneut starten.";
        }
        catch (Exception ex)
        {
            error = refresh ? "Profil konnte nicht aktualisiert werden. Die Kopplung bleibt gespeichert. Bitte später erneut versuchen." :
                ex is IOException ? ex.Message : "Anmeldung fehlgeschlagen. Prüfe die Internetverbindung oder spiele als Gast.";
        }
        finally
        {
            if (loginCancel == request) loginCancel = null;
        }
        if (cancel.IsCancellationRequested) return;
        if (refresh && error == null)
        {
            CloseOverlay(this, new());
            return;
        }
        OpenProfile(this, new());
        if (error != null) ContentList.Children.Insert(0, new TextBlock { Text = error, TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.Wheat, Margin = new Thickness(0, 0, 0, 10) });
    }

    async Task UpdateAvatar(HttpClient http, PlayerProfile player, CancellationToken cancel)
    {
        string picture = Path.Combine(data, "avatar-" + player.ProfileId + ".img");
        if (player.AvatarUrl == null) File.Delete(picture);
        else if (Uri.TryCreate(player.AvatarUrl, UriKind.Absolute, out var avatar) && avatar.Scheme == "https"
            && avatar.Host == "landash.dg-media.com" && avatar.IsDefaultPort && avatar.UserInfo == "" &&
            avatar.AbsolutePath.StartsWith("/avatars/", StringComparison.Ordinal))
        {
            try
            {
                var image = await http.GetByteArrayAsync(avatar, cancel);
                cancel.ThrowIfCancellationRequested();
                File.WriteAllBytes(picture, image);
            }
            catch (Exception) { /* Profil bleibt auch ohne Bild nutzbar. */ }
        }
    }
}
