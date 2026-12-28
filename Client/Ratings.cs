using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace LANlib;

public partial class MainWindow
{
    bool savingRating;
    static readonly Geometry StarShape = Geometry.Parse("M10,1 L12.8,6.7 19,7.6 14.5,12 15.6,18.3 10,15.3 4.4,18.3 5.5,12 1,7.6 7.2,6.7 Z");
    static readonly CultureInfo RatingCulture = CultureInfo.GetCultureInfo("de-DE");

    PlayerRating[] Ratings(Release game) => cache?.Ratings.GetValueOrDefault(game.Game.Id) ?? [];
    static double AverageStars(PlayerRating[] votes) => votes.Length == 0 ? 0 :
        Math.Round(votes.Average(v => v.Stars), 1, MidpointRounding.AwayFromZero);
    static string Score(PlayerRating[] votes) => AverageStars(votes).ToString("F1", RatingCulture);
    static string RatingLabel(PlayerRating[] votes) => votes.Length == 0 ? "Noch keine Bewertung" :
        $"{Score(votes)} von 5 · {votes.Length} " + (votes.Length == 1 ? "Stimme" : "Stimmen");

    DrawingImage Stars(double value, bool preview = false)
    {
        var group = new DrawingGroup();
        using (var draw = group.Open())
        {
            var empty = new SolidColorBrush(Color.FromRgb(79, 78, 111));
            var filled = (Brush)FindResource(preview ? "Mint" : "Gold");
            for (int i = 0; i < 5; i++)
            {
                draw.PushTransform(new TranslateTransform(i * 22, 0));
                draw.DrawGeometry(empty, null, StarShape);
                double portion = Math.Clamp(value - i, 0, 1);
                if (portion > 0)
                {
                    if (portion < 1) draw.PushClip(new RectangleGeometry(new Rect(1, 0, 18 * portion, 20)));
                    draw.DrawGeometry(filled, null, StarShape);
                    if (portion < 1) draw.Pop();
                }
                draw.Pop();
            }
        }
        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }

    Image CardRating(Release game)
    {
        var votes = Ratings(game);
        var image = new Image { MaxWidth = 90, MaxHeight = 16, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 4, 0), Source = Stars(AverageStars(votes)), ToolTip = RatingLabel(votes) };
        AutomationProperties.SetName(image, RatingLabel(votes));
        return image;
    }

    PlayerRating? MyRating(PlayerRating[] votes) => profile == null || legacyProfile ? null :
        votes.FirstOrDefault(v => string.Equals(v.Nickname, profile.Nickname, StringComparison.OrdinalIgnoreCase));

    StackPanel Voters(PlayerRating[] votes, int limit)
    {
        var list = new StackPanel { Width = 292 };
        list.Children.Add(new TextBlock { Text = RatingLabel(votes), FontSize = 15, FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("Gold"), Margin = new Thickness(0, 0, 0, 5) });
        var mine = MyRating(votes);
        foreach (var vote in votes.Take(limit))
        {
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            var stars = new Image { Width = 82, Height = 15, Source = Stars(vote.Stars) };
            AutomationProperties.SetName(stars, vote.Stars + " von 5");
            DockPanel.SetDock(stars, Dock.Right);
            row.Children.Add(stars);
            row.Children.Add(new TextBlock { Text = vote.Nickname, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = vote == mine ? (Brush)FindResource("Mint") : Brushes.White, Margin = new Thickness(0,0,10,0) });
            list.Children.Add(row);
        }
        if (votes.Length > limit)
            list.Children.Add(new TextBlock { Text = $"+{votes.Length - limit} weitere · Auf den Schnitt klicken", Foreground = Brushes.White });
        return list;
    }

    void ShowRating(Release game)
    {
        var votes = Ratings(game);
        var mine = MyRating(votes);
        var score = AverageStars(votes);
        var label = votes.Length == 0 ? "Jetzt bewerten" : $"Ø {Score(votes)}" +
            (mine != null ? $" · Du {mine.Stars}" : $" · {votes.Length}×");
        bool connected = online && prefs.Server != null && catalog.Any(r => r.Game.Id == game.Game.Id);
        bool signedIn = profile != null && !legacyProfile;
        RatingSummary.Content = savingRating ? "Speichere …" : label;
        RatingStars.Source = Stars(score);
        RatingButtons.Children.Clear();
        for (int i = 1; i <= 5; i++)
        {
            int stars = i;
            var button = new Button { Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                Padding = new Thickness(0), IsEnabled = !savingRating && connected };
            AutomationProperties.SetName(button, $"Mit {stars} " + (stars == 1 ? "Stern" : "Sternen") + " bewerten");
            void Preview(bool active)
            {
                if (!signedIn || savingRating || !connected) return;
                RatingStars.Source = active ? Stars(stars, true) : Stars(score);
                RatingSummary.Content = active ? $"Du · {stars} von 5" : label;
            }
            button.MouseEnter += (_, _) => Preview(true);
            button.MouseLeave += (_, _) => Preview(false);
            button.GotKeyboardFocus += (_, _) => Preview(true);
            button.LostKeyboardFocus += (_, _) => Preview(false);
            button.Click += (_, _) =>
            {
                if (!signedIn) { ConnectProfile(true); return; }
                SaveRating(game, stars);
            };
            RatingButtons.Children.Add(button);
        }
        var tip = Voters(votes, 10);
        tip.Children.Add(new TextBlock { Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap, FontSize = 13,
            Foreground = (Brush)FindResource("Muted"), Text = !connected ? "Bewertungen sind nur online möglich." :
                !signedIn ? "Zum Bewerten mit LANdash anmelden." : "Stern anklicken, um unter deinem Nickname zu bewerten." });
        RatingPanel.ToolTip = new ToolTip { Content = tip, Background = (Brush)FindResource("Panel"),
            BorderBrush = (Brush)FindResource("Line"), Padding = new Thickness(14) };
    }

    void OpenRatings(object sender, RoutedEventArgs args)
    {
        if (selected is not { } game) return;
        var votes = Ratings(game);
        OpenOverlay("Bewertungen", 500, 400);
        ContentList.Children.Add(Voters(votes, votes.Length));
        if (MyRating(votes) != null && online && !savingRating)
            OverlayFooter.Children.Add(ActionButton("Eigene Bewertung entfernen", () =>
            {
                CloseOverlay(this, args);
                SaveRating(game, 0);
            }));
    }

    async void SaveRating(Release game, int stars)
    {
        if (savingRating || prefs.Server is not { } server || !online) return;
        savingRating = true;
        ShowRating(game);
        try
        {
            if (ReadProfile() is not { Independent: true } account) throw new ProfileDisconnectedException();
            using var dashboard = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
                { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 32768 };
            var ticket = await new DashboardApi(dashboard).Ticket(account, server.Fingerprint, default);
            if (prefs.Server != server || profile != account.Profile) return;
            using var http = server.Open();
            using var reply = await http.PostAsJsonAsync("ratings/" + Uri.EscapeDataString(game.Game.Id), new RatingVote(stars, ticket));
            if (!reply.IsSuccessStatusCode) throw new IOException(reply.StatusCode switch
            {
                HttpStatusCode.NotFound => "Spiel nicht verfügbar oder Server noch nicht aktualisiert.",
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "Bitte erneut mit LANdash anmelden.",
                HttpStatusCode.TooManyRequests => "Bitte kurz warten und erneut bewerten.",
                _ => "Bewertung konnte nicht gespeichert werden. Bitte später erneut versuchen."
            });
            var votes = await reply.Content.ReadFromJsonAsync<PlayerRating[]>(Package.Json);
            if (votes == null || votes.Any(PlayerRating.Invalid)) throw new InvalidDataException();
            if (cache == null || prefs.Server != server || !cache.Visible(game.Game.Id)) return;
            cache.Ratings[game.Game.Id] = votes;
            Package.Write(CatalogFile(server), cache);
        }
        catch (ProfileDisconnectedException) { ShowError(new IOException("Bitte erneut mit LANdash anmelden.")); }
        catch (Exception ex) { ShowError(ex is IOException ? ex : new IOException("LANdash oder Server nicht erreichbar. Bitte erneut versuchen.")); }
        finally
        {
            savingRating = false;
            if (GameView.IsVisible && selected != null) ShowRating(selected);
            else if (LibraryView.IsVisible) Render();
        }
    }
}
