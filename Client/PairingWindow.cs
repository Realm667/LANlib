using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace LANlib;

public partial class MainWindow
{
    void RequestPairCode(object sender, RoutedEventArgs e)
    {
        var dialog = new PairingWindow(data) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        PairCode.Password = dialog.Code;
        Feedback.Text = "LANdash-Code übernommen. Innerhalb von fünf Minuten auf „Verbinden“ klicken.";
        PairCode.Focus();
    }
}

// Use the dashboard's signed-in browser action. Only the single-use LANlib code leaves this session.
sealed class PairingWindow : Window
{
    const string Login = "https://landash.dg-media.com/?login";
    const string Request = """
        (async()=>{
          if(location.origin!=='https://landash.dg-media.com')return;
          let result='error';
          try {
            const signal=AbortSignal.timeout(12000);
            const state=await (await fetch('/?api',{signal,cache:'no-store',redirect:'error'})).json();
            if(!state.me && !state.waiting) result='login';
            else {
              const reply=await fetch('/?api&lc=1',{signal,method:'POST',redirect:'error',
                headers:{'X-CSRF':state.csrf,'Content-Type':'application/json'},
                body:JSON.stringify({action:'lcCode',client:'lanlib'})});
              if(reply.ok) {
                const {code}=await reply.json();
                if(typeof code==='string' && /^[0-9]{6}$/.test(code))result=code;
              }
            }
          }catch{}
          window.chrome.webview.postMessage(result);
        })()
        """;

    readonly WebView2 browser = new();
    readonly Button getCode = new() { Content = "Code übernehmen", IsEnabled = false };
    readonly TextBlock hint = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0,0,12,0), Text = "LANdash wird geöffnet …" };
    public string Code { get; private set; } = "";
    bool pending;

    public PairingWindow(string data)
    {
        Title = "LANlib · LANdash-Code abrufen";
        Width = 860; Height = 680; MinWidth = 580; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)FindResource("Panel");
        Foreground = Brushes.White;
        FontSize = 15;
        var panel = new DockPanel();
        var actions = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(actions, Dock.Bottom);
        DockPanel.SetDock(getCode, Dock.Right);
        getCode.Style = (Style)FindResource("Primary");
        actions.Children.Add(getCode);
        actions.Children.Add(hint);
        panel.Children.Add(actions);
        panel.Children.Add(browser);
        Content = panel;
        Loaded += async (_, _) => await LoadDashboard(data);
        Closed += (_, _) => browser.Dispose();
        getCode.Click += async (_, _) => await Fetch();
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
                getCode.IsEnabled = pending = false;
            };
            web.NavigationCompleted += (_, e) =>
            {
                getCode.IsEnabled = e.IsSuccess && Dashboard(web.Source);
                hint.Text = getCode.IsEnabled
                    ? "Bei LANdash anmelden und „Code übernehmen“ wählen. Der Code gilt fünf Minuten."
                    : "LANdash nicht erreichbar. Du kannst einen Code aus deinem Profil manuell eingeben.";
            };
            web.WebMessageReceived += (_, e) =>
            {
                if (!pending || !Dashboard(e.Source) || !Dashboard(web.Source)) return;
                string result;
                try { result = e.TryGetWebMessageAsString(); }
                catch (ArgumentException) { return; }
                catch (InvalidOperationException) { return; }
                if (result.Length == 6 && result.All(char.IsAsciiDigit))
                {
                    pending = false;
                    Code = result;
                    DialogResult = true;
                }
                else Retry(result == "login" ? "Bitte zuerst bei LANdash anmelden." : "Code nicht verfügbar. Bitte erneut versuchen.");
            };
            web.Navigate(Login);
        }
        catch (Exception)
        {
            hint.Text = "LANdash konnte nicht geöffnet werden. Im Browser unter Profil → LANlib verbinden einen Code erzeugen.";
        }
    }

    async Task Fetch()
    {
        if (pending || !Dashboard(browser.CoreWebView2.Source)) return;
        pending = true;
        getCode.IsEnabled = false;
        hint.Text = "Einmaligen LANlib-Code abrufen …";
        try
        {
            await browser.CoreWebView2.ExecuteScriptAsync(Request);
        }
        catch (Exception)
        {
            if (pending && IsVisible) Retry("Keine Antwort von LANdash. Bitte erneut versuchen.");
        }
    }

    void Retry(string reason)
    {
        pending = false;
        getCode.IsEnabled = true;
        hint.Text = reason;
    }
}
