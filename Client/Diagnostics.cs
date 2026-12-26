using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LANlib;

public partial class MainWindow
{
    void OpenChecks(object sender, RoutedEventArgs e) => ShowChecks(GameView.IsVisible ? selected : null);

    void CheckedPlay(Installed app)
    {
        if (library.Running(app)) { MessageBox.Show(this, "Dieses Spiel läuft bereits."); return; }
        var game = app.Release.Game;
        if (SystemChecks.Inspect(game.Requires ?? []).Any(c => c.Present != true) ||
            !File.Exists(Path.Combine(library.Folder(app), game.Exe)))
        {
            ShowChecks(app.Release);
            return;
        }
        PlayProfile(app);
    }

    void PlayProfile(Installed app)
    {
        GuardLaunch(app);
        if (app.Release.Game.Launchers is not { Count: > 0 } profiles)
        {
            library.Play(app).Dispose();
            return;
        }
        OpenOverlay("Spiel auswählen", false);
        AddParagraph(app.Release.Game.Notes);
        var preferred = profiles.FirstOrDefault(entry => entry.Value == app.Release.Game.Exe).Key;
        foreach (var pair in profiles)
            ContentList.Children.Add(ActionButton(pair.Key, () =>
            {
                if (job != null || library.Running(app)) return;
                try { GuardLaunch(app); library.Play(app, pair.Key).Dispose(); CloseOverlay(this, new()); }
                catch (Exception ex) { ShowError(ex); }
            }, pair.Key == preferred));
    }

    async void ShowChecks(Release? item)
    {
        OpenOverlay("Systemcheck", false, maxHeight: 660);
        int session = overlayId;
        var folder = library;
        var server = prefs.Server;
        var local = item == null ? null : installed.GetValueOrDefault(item.Game.Id);
        var app = local?.Release.Hash == item?.Hash ? local : null;
        var exe = app == null ? null : Path.Combine(folder.Folder(app), app.Release.Game.Exe);
        var retry = ActionButton("Erneut prüfen", () => ShowChecks(item), true);
        retry.HorizontalAlignment = HorizontalAlignment.Right;
        retry.Margin = new Thickness(0, 12, 0, 0);
        retry.IsEnabled = false;
        OverlayFooter.Children.Add(retry);
        AddParagraph("Prüfe Netzwerk, Speicher und Windows-Komponenten …");
        try
        {
            var results = await Task.Run(() =>
            {
                var ip = SystemChecks.Addresses();
                var firewall = SystemChecks.Firewall(Environment.ProcessPath!);
                var gameRule = app != null && item?.Game.Inbound == true ? GameFirewall(folder.Folder(app), item.Game) : null;
                return (ip, firewall, gameRule, components: SystemChecks.Inspect());
            });
            if (session != overlayId) return;
            ContentList.Children.Clear();
            var required = item?.Game.Requires ?? [];
            var neededComponents = results.components.Where(c => required.Contains(c.Id)).ToArray();
            if (item != null)
            {
                var gameSection = CheckSection(item.Label);
                bool runnable = File.Exists(exe);
                CheckRow(gameSection, "Installation", app == null ? "Version nicht installiert" :
                    runnable ? "Startdatei vorhanden" : "Startdatei fehlt", app != null ? runnable : null,
                    local != null && app == null ? $"Lokal installiert ist Version {local.Release.Game.Version}." :
                    app != null && !runnable ? "Repariere das Paket in der Spielansicht." : null);
                if (neededComponents.Length == 0)
                    CheckRow(gameSection, "Laufzeitkomponenten", "Keine im Paket angegeben");
                foreach (var component in neededComponents) CheckComponent(gameSection, component, item, true);
                if (app != null && runnable && neededComponents.Any(c => c.Present != true))
                    gameSection.Children.Add(ActionButton("Trotzdem spielen", () =>
                    {
                        if (job != null) return;
                        try
                        {
                            CloseOverlay(this, new());
                            if (!folder.Running(app)) PlayProfile(app);
                        }
                        catch (Exception ex) { ShowError(ex); }
                    }));
            }
            var networkSection = CheckSection("Netzwerk");
            var status = CheckRow(networkSection, "Paketserver", server == null ? "Nicht verbunden" : "Wird geprüft …",
                detail: server?.Address);
            CheckRow(networkSection, "IPv4-Adressen", results.ip == "" ? "Keine aktive IPv4-Adresse" : results.ip);
            CheckRow(networkSection, "LANlib-Firewall", results.firewall, detail: "Eingehende Programmregeln im aktiven Windows-Profil.");
            if (results.gameRule != null) CheckRow(networkSection, "Firewall des Spiels", results.gameRule.Trim());

            var storageSection = CheckSection("Speicherplatz");
            long needed = item == null || app != null ? 0 : checked(item.Expanded + (File.Exists(folder.Archive(item)) ? 0 : item.Bytes));
            long free = folder.FreeSpace;
            CheckRow(storageSection, "Freier Speicher", Size(free), detail: folder.Location);
            if (needed > 0) CheckRow(storageSection, "Für die Installation benötigt", Size(needed), free >= needed,
                free < needed ? "Zu wenig freier Speicher." : null);

            var other = results.components.Where(c => !required.Contains(c.Id)).ToArray();
            if (other.Length > 0)
            {
                var components = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
                foreach (var component in other) CheckComponent(components, component, item, false);
                ContentList.Children.Add(new Expander
                {
                    Header = $"{(item == null ? "Windows-Komponenten" : "Weitere Windows-Komponenten")}   ·   {other.Count(c => c.Present == true)} von {other.Length} erkannt",
                    Content = components, Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 4),
                    Foreground = Foreground, Background = new SolidColorBrush(Color.FromRgb(32, 32, 57))
                });
            }

            if (server != null)
            {
                try
                {
                    using var http = server.Open();
                    using var response = await http.GetAsync("games", HttpCompletionOption.ResponseHeadersRead);
                    if (session != overlayId) return;
                    status.Text = response.IsSuccessStatusCode ? "Erreichbar" :
                        (int)response.StatusCode == 503 ? "Katalog wird geladen" : $"Antwort mit HTTP {(int)response.StatusCode}";
                    status.Foreground = CheckColor(response.IsSuccessStatusCode);
                }
                catch (HttpRequestException)
                {
                    status.Text = "Verbindung fehlgeschlagen";
                    status.Foreground = CheckColor(false);
                }
                catch (OperationCanceledException)
                {
                    status.Text = "Keine Antwort erhalten";
                    status.Foreground = CheckColor(false);
                }
            }
        }
        catch (Exception ex) { if (session == overlayId) AddParagraph("Prüfung unvollständig. " + ex.GetBaseException().Message); }
        finally { retry.IsEnabled = true; }
    }

    Brush CheckColor(bool? success) => success switch
    {
        true => (Brush)FindResource("Mint"),
        false => Brushes.Khaki,
        _ => Foreground
    };

    StackPanel CheckSection(string title)
    {
        var rows = new StackPanel();
        rows.Children.Add(new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeights.Bold,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 5) });
        ContentList.Children.Add(new Border
        {
            Child = rows, CornerRadius = new CornerRadius(10), Padding = new Thickness(15, 11, 15, 11),
            Margin = new Thickness(0, 0, 0, 10), Background = new SolidColorBrush(Color.FromRgb(32, 32, 57))
        });
        return rows;
    }

    TextBlock CheckRow(Panel section, string label, string value, bool? success = null, string? detail = null)
    {
        var row = new Grid { Margin = new Thickness(0, 3, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        row.Children.Add(new TextBlock { Text = label, FontSize = 14, Foreground = (Brush)FindResource("Muted"),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 9, 0) });
        var state = new TextBlock { Text = value, FontSize = 14, Foreground = CheckColor(success),
            TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Right };
        Grid.SetColumn(state, 1);
        row.Children.Add(state);
        section.Children.Add(row);
        if (detail != null)
            section.Children.Add(new TextBlock { Text = detail, FontSize = 12, Foreground = (Brush)FindResource("Muted"),
                TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Right, Margin = new Thickness(0, 0, 0, 5) });
        return state;
    }

    void CheckComponent(Panel section, Component component, Release? game, bool required)
    {
        string id = "runtime-" + component.Id;
        var package = component.Present == true ? null :
            catalog.FirstOrDefault(r => r.Game.Id == id) ?? installed.GetValueOrDefault(id)?.Release;
        string state = component.Present switch { true => "Erkannt", false => "Nicht erkannt", null => "Prüfung nicht möglich" };
        CheckRow(section, component.Name, state, required ? component.Present : null,
            required && component.Present != true && package == null ? $"Kein Setup im Katalog ({id})." : null);
        if (package != null)
        {
            var action = ActionButton("Setup öffnen", () => OpenSetup(package, game));
            action.HorizontalAlignment = HorizontalAlignment.Right;
            action.ToolTip = package.Label;
            section.Children.Add(action);
        }
    }

    static string GameFirewall(string folder, Game game)
    {
        if (!Game.IsBatchFile(game.Exe)) return SystemChecks.Firewall(Path.Combine(folder, game.Exe));
        var rules = game.Executables.Where(file => !Game.IsBatchFile(file)).Select(file =>
            $"{file} · {SystemChecks.Firewall(Path.Combine(folder, file))}").ToArray();
        return rules.Length == 0 ? "Kein Spielprogramm für die Prüfung angegeben" : "\n" + string.Join("\n", rules);
    }

    async void OpenSetup(Release package, Release? game)
    {
        if (job != null) return;
        if (MessageBox.Show(this, $"Das Setup {package.Label} aus der LAN-Bibliothek bereitstellen und öffnen? " +
            "Starte nur Pakete aus vertrauenswürdiger Quelle. Prüfe den Herausgeber im Windows-Dialog.",
            "Laufzeit einrichten", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        CloseOverlay(this, new());
        try
        {
            if (installed.GetValueOrDefault(package.Game.Id)?.Release.Hash != package.Hash)
                await RunQueue([package], false, false);
            var app = installed.GetValueOrDefault(package.Game.Id);
            if (app?.Release.Hash != package.Hash || library.Running(app)) return;
            GuardLaunch(app);
            var path = Path.Combine(library.Folder(app), package.Game.Exe);
            using var setup = Game.IsBatchFile(path) ? library.Play(app) : Process.Start(new ProcessStartInfo(path)
                { WorkingDirectory = Path.GetDirectoryName(path)!, UseShellExecute = true });
            if (setup != null) await setup.WaitForExitAsync();
            if (IsVisible && !Overlay.IsVisible && job == null) ShowChecks(game);
        }
        catch (Exception ex) { ShowError(ex); }
    }
}
