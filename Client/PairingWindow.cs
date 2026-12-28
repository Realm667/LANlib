using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace LANlib;

// Credentials stay in the private LANdash browser. Only the profile grant is returned to the client.
sealed class PairingWindow : Window
{
    const string Login = "https://landash.dg-media.com/?login";
    const string Request = """
        (async shareName=>{
          if(location.origin!=='https://landash.dg-media.com')return;
          let result='error';
          try {
            const signal=AbortSignal.timeout(12000);
            const state=await (await fetch('/?api',{signal,cache:'no-store',redirect:'error'})).json();
            if(!state.me && !state.waiting) result='login';
            else {
              const reply=await fetch('/?api&lc=1',{signal,method:'POST',redirect:'error',
                headers:{'X-CSRF':state.csrf,'Content-Type':'application/json'},
                body:JSON.stringify({action:'lcLanlibSignIn',client:'lanlib',shareName})});
              if(reply.ok) {
                const {profileToken}=await reply.json();
                if(typeof profileToken==='string' && /^[a-f0-9]{64}$/.test(profileToken))result=profileToken;
              }
            }
          }catch{}
          window.chrome.webview.postMessage(result);
        })
        """;

    readonly CheckBox share = new() { Content = "Vollständigen Namen auch am LANlib-Server anzeigen",
        Foreground = Brushes.White, Margin = new Thickness(0,8,0,0) };
    readonly WebView2 browser = new();
    readonly Button authorize = new() { Content = "LANlib verbinden", IsEnabled = false };
    readonly TextBlock hint = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0,0,12,0), Text = "LANdash wird geöffnet …" };
    public string ProfileToken { get; private set; } = "";
    bool pending;

    public PairingWindow(string data)
    {
        Title = "LANlib · Mit LANdash anmelden";
        Width = 860; Height = 680; MinWidth = 580; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)FindResource("Panel");
        Foreground = Brushes.White;
        FontSize = 15;
        var panel = new DockPanel();
        var actions = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(actions, Dock.Bottom);
        DockPanel.SetDock(authorize, Dock.Right);
        authorize.Style = (Style)FindResource("Primary");
        actions.Children.Add(authorize);
        var text = new StackPanel();
        text.Children.Add(hint);
        text.Children.Add(share);
        actions.Children.Add(text);
        panel.Children.Add(actions);
        panel.Children.Add(browser);
        Content = panel;
        Loaded += async (_, _) => await LoadDashboard(data);
        Closed += (_, _) => browser.Dispose();
        authorize.Click += async (_, _) => await Fetch();
    }

    static bool Dashboard(string address) => Uri.TryCreate(address, UriKind.Absolute, out var url) &&
        url.Scheme == "https" && url.Host == "landash.dg-media.com" && url.IsDefaultPort && url.UserInfo == "";

    async Task LoadDashboard(string data)
    {
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(userDataFolder: Path.Combine(data,"PairingView"));
            if (!IsVisible) return;
            var options = env.CreateCoreWebView2ControllerOptions();
            options.IsInPrivateModeEnabled = true;
            await browser.EnsureCoreWebView2Async(env,options);
            if (!IsVisible) return;
            var web = browser.CoreWebView2;
            web.Settings.AreHostObjectsAllowed = false;
            web.Settings.IsPasswordAutosaveEnabled = false;
            web.Settings.IsGeneralAutofillEnabled = false;
            web.NewWindowRequested += (_, e) => e.Handled = true;
            web.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            web.DownloadStarting += (_, e) => e.Cancel = true;
            web.NavigationStarting += (_, e) =>
            {
                if (!Dashboard(e.Uri)) { e.Cancel = true; return; }
                authorize.IsEnabled = pending = false;
            };
            web.NavigationCompleted += (_, e) =>
            {
                authorize.IsEnabled = e.IsSuccess && Dashboard(web.Source);
                hint.Text = authorize.IsEnabled
                    ? "Mit Nickname oder E-Mail und Passwort anmelden. „LANlib verbinden“ ersetzt die vorherige LANlib-Anmeldung."
                    : "LANdash ist nicht erreichbar. Bitte Verbindung prüfen.";
            };
            web.WebMessageReceived += (_, e) =>
            {
                if (!pending || !Dashboard(e.Source) || !Dashboard(web.Source)) return;
                string result;
                try { result = e.TryGetWebMessageAsString(); }
                catch (ArgumentException) { return; }
                catch (InvalidOperationException) { return; }
                if (result.Length == 64 && result.All(char.IsAsciiHexDigitLower))
                {
                    pending = false;
                    ProfileToken = result;
                    DialogResult = true;
                }
                else Retry(result == "login" ? "Bitte zuerst bei LANdash anmelden." : "Anmeldung fehlgeschlagen. Bitte erneut versuchen.");
            };
            web.Navigate(Login);
        }
        catch (Exception)
        {
            hint.Text = "LANdash konnte nicht geöffnet werden. Bitte WebView2 und Internetverbindung prüfen.";
        }
    }

    async Task Fetch()
    {
        if (pending || !Dashboard(browser.CoreWebView2.Source)) return;
        pending = true;
        authorize.IsEnabled = false;
        hint.Text = "LANdash-Anmeldung wird bestätigt …";
        try
        {
            await browser.CoreWebView2.ExecuteScriptAsync(Request + (share.IsChecked == true ? "(true)" : "(false)"));
        }
        catch (Exception)
        {
            if (pending && IsVisible) Retry("Keine Antwort von LANdash. Bitte erneut versuchen.");
        }
    }

    void Retry(string reason)
    {
        pending = false;
        authorize.IsEnabled = true;
        hint.Text = reason;
    }
}
