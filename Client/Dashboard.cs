using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LANlib;

public partial class MainWindow
{
    PlayerProfile? profile;
    Brush? playerBrush;
    PlayerAvatar? playerAvatar;
    void SetPlayer(PeerSession session) => session.SetPlayer(PlayerName, profile?.RealName, profile?.Color, playerAvatar, profile != null);
    bool legacyProfile;
    string? guest;
    string? PlayerName => profile?.Nickname ?? guest;
    CancellationTokenSource? loginCancel;
    static string ProfilePath => Path.Combine(ClientProfile.Sessions, "landash.bin");
    static Account? ReadProfile() => SessionStore.Read<Account>(ProfilePath);

    void LoadProfile()
    {
        Account? account;
        try { account = ReadProfile(); }
        catch (Exception) { account = null; }
        profile = account?.Profile;
        legacyProfile = account is { Independent: false };
        if (profile != null) guest = null;
        var signedIn = profile != null && !legacyProfile;
        AccountState.Text = signedIn ? "LANdash · " + profile!.Nickname : "Für den Internetzugriff anmelden";
        AccountLogin.Content = signedIn ? "Konto wechseln" : "Mit LANdash anmelden";
        // Connect configures the selected library after validating the server and storage location.
        ConfigurePlayer(sync: Config.IsEnabled);
        playerBrush = profile?.Color is string color && Regex.IsMatch(color, @"\A#[0-9A-Fa-f]{6}\z")
            ? (Brush?)new BrushConverter().ConvertFromString(color) : null;
        Nick.Text = PlayerName ?? "LANdash verbinden";
        Nick.Foreground = playerBrush ?? ProfileLink.Foreground;
        ProfileFullName.Text = profile?.RealName ?? "";
        ProfileFullName.Visibility = string.IsNullOrWhiteSpace(ProfileFullName.Text) ? Visibility.Collapsed : Visibility.Visible;
        ProfileLink.ToolTip = profile != null ? "LANdash · " + profile.Nickname :
            guest != null ? "Gast · " + guest : "Mit LANdash anmelden · Rechtsklick für Gastname";
        ProfileLink.ContextMenu = null;
        if (profile == null)
        {
            var menu = new ContextMenu();
            var guestName = new MenuItem { Header = guest == null ? "Als Gast spielen" : "Gastname ändern" };
            guestName.Click += (_, _) => OpenGuest();
            menu.Items.Add(guestName);
            ProfileLink.ContextMenu = menu;
        }
        LoadAvatar();
        if (peers != null) SetPlayer(peers);
        if (GameView.Visibility == Visibility.Visible && selected != null) ShowRating(selected);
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
        if (profile == null)
        {
            if (!Config.IsVisible && prefs.Server == null && prefs.Addresses?.Internet != null)
                Configure(sender, args);
            if (Config.IsVisible && (!string.IsNullOrWhiteSpace(Address.Text) || !string.IsNullOrWhiteSpace(ExternalAddress.Text)))
                Connect(AccountLogin, args);
            else ConnectProfile();
            return;
        }
        OpenOverlay("LANdash-Profil");
        var name = new TextBlock { Text = profile.Nickname + (profile.CheckedIn ? "   ·   eingecheckt" : ""),
            FontSize = 20, Margin = new Thickness(0,0,0,18) };
        if (playerBrush != null)
        {
            name.Padding = new Thickness(12, 0, 0, 0);
            ContentList.Children.Add(new Border { BorderBrush = playerBrush,
                BorderThickness = new Thickness(5, 0, 0, 0), Child = name });
        }
        else ContentList.Children.Add(name);
        if (profile.RealName != null) AddParagraph(profile.RealName);
        AddParagraph("Dein Nickname erscheint in der Serverübersicht. Unter „Spielername“ kannst du für Spiele einen anderen Namen festlegen.");
        if (legacyProfile)
        {
            AddParagraph("Dieses Profil nutzt noch die frühere LANcade-Kopplung. Verbinde LANlib einmal separat, bevor du dich neu bei LANcade anmeldest. Deine bisherige Kopplung bleibt erhalten.");
            ContentList.Children.Add(ActionButton("LANlib separat verbinden", () => ConnectProfile(true), true));
        }
        AddParagraph("Dauerhaft verbunden. Mit „Profil aktualisieren“ übernimmst du Änderungen aus LANdash.");
        ContentList.Children.Add(ActionButton("Profil aktualisieren", () => ConnectProfile(), !legacyProfile));
        ContentList.Children.Add(ActionButton("In dieser Installation abmelden", () =>
        {
            try { ForgetProfile(); CloseOverlay(sender, args); }
            catch (Exception ex) { ShowError(ex); }
        }));
    }

    void OpenGuest()
    {
        OpenOverlay("Gastname");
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
        File.Delete(InternetPath);
        File.Delete(ProfilePath);
        if (profile != null) File.Delete(Path.Combine(data, "avatar-" + profile.ProfileId + ".img"));
        LoadProfile();
    }

    Account? SignIn(CancellationToken cancel, Connection? server = null, bool firstConnection = false)
    {
        var dialog = new PairingWindow(server ?? prefs.Server, firstConnection) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Account is not { } account) return null;
        cancel.ThrowIfCancellationRequested();
        if (account.Profile.ProfileId != profile?.ProfileId)
        {
            if (prefs.Server is { InternetToken: not null } previous) DisconnectExternal(previous);
            if (File.Exists(InternetPath)) File.Delete(InternetPath);
        }
        SessionStore.Write(ProfilePath, account);
        LoadProfile();
        _ = LoadSignedInAvatar(account.Profile);
        return account;
    }

    async Task LoadSignedInAvatar(PlayerProfile player)
    {
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 2 * 1024 * 1024 };
        try
        {
            await UpdateAvatar(http, player, default);
            if (IsLoaded && profile == player)
            {
                LoadAvatar();
                if (peers != null) SetPlayer(peers);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException or OperationCanceledException) { }
    }

    async Task CompleteProfileName()
    {
        if (profile == null || legacyProfile || profile.RealName != null) return;
        try
        {
            var current = ReadProfile();
            if (current is not { Independent: true }) return;
            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
                { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 32768 };
            var refreshed = await new DashboardApi(http).Refresh(current, default);
            if (!IsLoaded || refreshed.Profile.RealName == null || ReadProfile() != current) return;
            SessionStore.Write(ProfilePath, refreshed);
            LoadProfile();
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or
            UnauthorizedAccessException or JsonException or CryptographicException or ProfileDisconnectedException)
        {
            // Offline startup keeps the saved login. Retry at the next start or manual refresh.
        }
    }

    async void ConnectProfile(bool separate = false)
    {
        bool refresh = profile != null && !separate;
        OpenOverlay(refresh ? "Profil aktualisieren" : "Mit LANdash anmelden");
        AddParagraph("Verbindung zu LANdash wird hergestellt …");
        using var request = new CancellationTokenSource();
        loginCancel = request;
        var cancel = request.Token;
        string? error = null;
        try
        {
            if (!refresh) SignIn(cancel);
            else
            {
                using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
                    { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 2 * 1024 * 1024 };
                var account = await new DashboardApi(http).Refresh(ReadProfile() ?? throw new IOException("Profil fehlt."), cancel);
                cancel.ThrowIfCancellationRequested();
                SessionStore.Write(ProfilePath, account);
                LoadProfile();
                await UpdateAvatar(http, account.Profile, cancel);
                if (!cancel.IsCancellationRequested) LoadProfile();
            }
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
            error = ex.StatusCode == HttpStatusCode.Forbidden ? "Anmeldung abgelehnt." : "Anmeldung abgelaufen. Bitte erneut starten.";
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
        if (error == null)
        {
            CloseOverlay(this, new());
            return;
        }
        if (profile == null) OpenOverlay("LANdash-Anmeldung");
        else OpenProfile(this, new());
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
