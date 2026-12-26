using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace LANlib;

public partial class MainWindow
{
    const string GameplayOrigin = "https://lanlib.client";
    const string GameplayPage = GameplayOrigin + "/player";
    Uri? gameplaySource;
    WebView2CompositionControl? gameplayView;

    internal static Uri? YouTubeEmbed(string? link)
    {
        if (link == null || !Sidecar.IsVideo(link) || !Uri.TryCreate(link, UriKind.Absolute, out var url) ||
            !url.IsDefaultPort || url.UserInfo.Length != 0) return null;

        var path = url.AbsolutePath.Trim('/').Split('/');
        string? id = url.Host == "youtu.be" && path.Length == 1 ? path[0] :
            path is ["shorts" or "live" or "embed", var videoId] ? videoId :
            path is ["watch"] ? url.Query.TrimStart('?').Split('&')
                .FirstOrDefault(part => part.StartsWith("v=", StringComparison.Ordinal))?[2..] : null;

        return id is { Length: 11 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ?
            new Uri($"https://www.youtube.com/embed/{id}?autoplay=0&playsinline=1&enablejsapi=1&origin={Uri.EscapeDataString(GameplayOrigin)}") : null;
    }

    void ShowGameplay(Release game)
    {
        var source = YouTubeEmbed(game.Details?.Video);
        if (gameplaySource != source) ResetGameplay();
        gameplaySource = source;

        Gameplay.Visibility = source != null ? Visibility.Visible : Visibility.Collapsed;
        Gameplay.ToolTip = string.IsNullOrWhiteSpace(game.Details?.VideoTitle) ? "YouTube-Gameplay" : game.Details.VideoTitle;
        GameplayUnavailable.Visibility = source == null ? Visibility.Visible : Visibility.Collapsed;
        GameplayUnavailable.Text = string.IsNullOrWhiteSpace(game.Details?.Video) ? "Kein Gameplay-Video hinterlegt." :
            "Der YouTube-Link führt zu keinem einzelnen Video.";
    }

    void SetGameplayStatus(string message)
    {
        GameplayStatus.Text = message;
        GameplayStatus.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    async void OpenVideo(object sender, RoutedEventArgs e)
    {
        if (gameplaySource is not { } source || gameplayView != null) return;
        var player = new WebView2CompositionControl
        {
            DefaultBackgroundColor = System.Drawing.Color.FromArgb(11, 11, 28)
        };
        gameplayView = player;
        GalleryImageStage.Visibility = Visibility.Collapsed;
        if (currentThumb != null) currentThumb.BorderBrush = null;
        GameplaySelection.BorderBrush = (Brush)FindResource("Mint");
        GameplayPlayer.Visibility = Visibility.Visible;
        GameplayViewport.Children.Add(player);
        SetGameplayStatus("YouTube-Player wird geladen …");
        GalleryFrame.BringIntoView();

        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: Path.Combine(data, "WebView2"));
            if (gameplayView != player) return;
            await player.EnsureCoreWebView2Async(environment);
            if (gameplayView != player) return;

            var web = player.CoreWebView2;
            web.Settings.AreHostObjectsAllowed = false;
            web.Settings.AreDevToolsEnabled = false;
            web.Settings.AreDefaultContextMenusEnabled = false;
            web.NewWindowRequested += (_, args) => args.Handled = true;
            web.NavigationStarting += (_, args) => args.Cancel = args.Uri != GameplayPage;
            web.AddWebResourceRequestedFilter(GameplayPage, CoreWebView2WebResourceContext.Document);
            web.WebResourceRequested += (_, args) =>
            {
                var html = PlayerDocument(source);
                args.Response = environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(html)),
                    200, "OK", "Content-Type: text/html; charset=utf-8\r\nReferrer-Policy: strict-origin-when-cross-origin");
            };
            web.NavigationCompleted += (_, args) =>
            {
                if (!args.IsSuccess && args.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                    Dispatcher.InvokeAsync(() => VideoFailed(player, "YouTube konnte nicht geladen werden. Prüfe die Internetverbindung."));
            };
            web.WebMessageReceived += (_, args) =>
            {
                if (gameplayView != player || args.Source != GameplayPage) return;
                switch (args.TryGetWebMessageAsString())
                {
                    case "ready":
                        SetGameplayStatus("");
                        break;
                    case "error":
                        SetGameplayStatus("YouTube stellt dieses Video im eingebetteten Player derzeit nicht bereit.");
                        break;
                    case "connection":
                        SetGameplayStatus("YouTube konnte nicht geladen werden. Prüfe die Internetverbindung.");
                        break;
                }
            };
            web.ProcessFailed += (_, _) =>
                Dispatcher.InvokeAsync(() => VideoFailed(player, "Der YouTube-Player wurde beendet. Öffne das Video erneut."));

            web.Navigate(GameplayPage);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            VideoFailed(player, "Für die Wiedergabe in LANlib wird die Microsoft Edge WebView2 Runtime benötigt.");
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            VideoFailed(player, "Der YouTube-Player konnte nicht geöffnet werden.");
        }
    }

    static string PlayerDocument(Uri source) => $$"""
        <!doctype html>
        <html lang="de">
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <meta http-equiv="Content-Security-Policy"
              content="default-src 'none'; script-src 'unsafe-inline' https://www.youtube.com https://s.ytimg.com; style-src 'unsafe-inline'; frame-src https://www.youtube.com">
        <title>Gameplay in LANlib</title>
        <style>
            html, body, iframe { width: 100%; height: 100%; margin: 0; border: 0; background: #0b0b1c; }
            iframe { display: block; }
        </style>
        <iframe id="gameplay" src="{{System.Net.WebUtility.HtmlEncode(source.AbsoluteUri)}}" title="YouTube-Gameplay"
                referrerpolicy="strict-origin-when-cross-origin" allow="encrypted-media; picture-in-picture" allowfullscreen></iframe>
        <script>
            function report(state) {
                document.documentElement.dataset.playerState = state;
                window.chrome.webview.postMessage(state);
            }
            const timeout = setTimeout(() => report('connection'), 15000);
            function onYouTubeIframeAPIReady() {
                new YT.Player('gameplay', {
                    events: {
                        onReady: () => { clearTimeout(timeout); report('ready'); },
                        onError: () => { clearTimeout(timeout); report('error'); }
                    }
                });
            }
        </script>
        <script src="https://www.youtube.com/iframe_api" onerror="clearTimeout(timeout); report('connection')"></script>
        </html>
        """;

    void VideoFailed(WebView2CompositionControl player, string message)
    {
        if (gameplayView != player) return;
        DisposeGameplayView();
        SetGameplayStatus(message);
    }

    void EndGameplay()
    {
        if (GameplayPlayer.Visibility == Visibility.Collapsed) return;
        ResetGameplay();
        if (selected is { } game) ShowGameplay(game);
    }

    void ResetGameplay()
    {
        DisposeGameplayView();
        gameplaySource = null;
        GameplayPlayer.Visibility = Visibility.Collapsed;
        GalleryImageStage.Visibility = Visibility.Visible;
        GameplaySelection.BorderBrush = null;
        SetGameplayStatus("");
    }

    void DisposeGameplayView()
    {
        if (gameplayView is not { } player) return;
        gameplayView = null;
        GameplayViewport.Children.Remove(player);
        player.Dispose();
    }
}
