using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

sealed class ServerView : WebView2
{
    internal event Action<string>? Failed;
    internal event Action<string, string>? FileAction;
    internal event Action? RepairLancade;
    internal event Action? ConfigureFirewall;
    internal bool Editing { get; private set; }

    // The service can update while this window still displays a pre-0.4.23 document.
    bool pageChecked;
    internal async Task CheckLegacyPage(Uri origin, Version? runtime)
    {
        if (pageChecked || runtime == null || runtime < new Version(0,4,23) || Editing) return;
        var web = CoreWebView2;
        if (web == null || web.Source != origin.AbsoluteUri) return;
        try
        {
            var result = await web.ExecuteScriptAsync("""
                (()=>{
                    if(document.documentElement.dataset.version)return true;
                    if(document.readyState!=='complete'||!document.getElementById('games')||
                       document.querySelector('dialog[open]')||window.lanlibReloading||
                       (typeof dirty!=='undefined'&&dirty)||(typeof lancadeDirty!=='undefined'&&lancadeDirty)||
                       (typeof changingInternet!=='undefined'&&changingInternet))return false;
                    window.lanlibReloading=true;
                    location.reload();
                    return false
                })()
                """);
            pageChecked = result == "true";
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException)
        { System.Diagnostics.Debug.WriteLine(e.Message); }
    }

    // Older services report their version only in the authenticated dashboard.
    internal async Task<Version?> DashboardVersion(Uri origin)
    {
        var web = CoreWebView2;
        if (web == null || web.Source != origin.AbsoluteUri) return null;
        try
        {
            var value = await web.ExecuteScriptAsync("typeof data === 'object' ? data?.version : null");
            return Version.TryParse(System.Text.Json.JsonSerializer.Deserialize<string>(value), out var version)
                && version.Build >= 0 && version.Revision < 0 ? version : null;
        }
        catch (Exception e) when (e is InvalidOperationException or System.Text.Json.JsonException
            or System.Runtime.InteropServices.COMException) { return null; }
    }

    internal async Task Connect(Uri origin, string pin, string? windowKey, string profile)
    {
        if (origin.Scheme != "https" || origin.Host != "127.0.0.1") throw new ArgumentException(nameof(origin));
        DefaultBackgroundColor = System.Drawing.Color.FromArgb(9, 9, 26);
        var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: profile);
        var options = environment.CreateCoreWebView2ControllerOptions();
        // The service window keeps its persistent cookie in this Windows user's
        // WebView profile. Standalone access still uses only the window key.
        options.IsInPrivateModeEnabled = windowKey != null;
        if (windowKey == null) options.ProfileName = pin;
        await EnsureCoreWebView2Async(environment, options);
        var web = CoreWebView2;
        web.Settings.AreHostObjectsAllowed = false;
        web.Settings.AreDevToolsEnabled = false;
        web.Settings.AreDefaultContextMenusEnabled = false;
        web.Settings.IsPasswordAutosaveEnabled = false;
        web.Settings.IsGeneralAutofillEnabled = false;
        web.Settings.AreBrowserAcceleratorKeysEnabled = false;
        web.Settings.IsBuiltInErrorPageEnabled = false;
        web.NewWindowRequested += (_, e) => e.Handled = true;
        bool Backup(string url) => Local(url) && System.Text.RegularExpressions.Regex.IsMatch(
            new Uri(url).AbsolutePath, @"^/backups/LANlib-\d{4}-\d{2}-\d{2}\.zip$");
        web.DownloadStarting += (_, e) => e.Cancel = !Backup(e.DownloadOperation.Uri);

        bool Local(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) &&
            u.Scheme == origin.Scheme && u.Host == origin.Host && u.Port == origin.Port && u.UserInfo.Length == 0;
        web.NavigationStarting += (_, e) =>
        {
            e.Cancel = !Local(e.Uri) || new Uri(e.Uri).AbsolutePath is not ("/" or "/login") && !Backup(e.Uri);
            if (!e.Cancel) Editing = pageChecked = false;
        };
        web.ServerCertificateErrorDetected += (_, e) =>
        {
            e.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
            if (!Local(e.RequestUri)) return;
            using var cert = X509Certificate2.CreateFromPem(e.ServerCertificate.ToPemEncoding());
            if (cert.GetCertHashString(HashAlgorithmName.SHA256) == pin &&
                cert.NotBefore <= DateTime.Now && cert.NotAfter >= DateTime.Now)
                e.Action = CoreWebView2ServerCertificateErrorAction.AlwaysAllow;
        };
        if (windowKey != null)
        {
            web.AddWebResourceRequestedFilter(origin.AbsoluteUri + "*", CoreWebView2WebResourceContext.All);
            web.WebResourceRequested += (_, e) =>
            {
                if (Local(e.Request.Uri)) e.Request.Headers.SetHeader(WebAdmin.WindowHeader, windowKey);
            };
        }
        web.WebMessageReceived += (_, e) =>
        {
            if (e.Source != origin.AbsoluteUri) return;
            var text = e.TryGetWebMessageAsString();
            if (text is "editing" or "idle") Editing = text == "editing";
            else if (windowKey == null && text == "internet-firewall") ConfigureFirewall?.Invoke();
            else if (windowKey == null && text == "repair-lancade") RepairLancade?.Invoke();
            else if (windowKey != null && text.Split(':') is [var action, var hash]) FileAction?.Invoke(action, hash);
        };
        web.NavigationCompleted += (_, e) =>
        {
            if (!e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                Failed?.Invoke("Die lokale Verbindung konnte nicht bestätigt werden. Prüfe Server und Zertifikat und lade die Ansicht neu.");
        };
        web.ProcessFailed += (_, _) => Failed?.Invoke("Die Webansicht wurde beendet. Bitte neu laden.");
        await web.ClearServerCertificateErrorActionsAsync();
        web.Navigate(origin.AbsoluteUri);
    }
}
