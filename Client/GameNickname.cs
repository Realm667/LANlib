using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace LANlib;

public partial class MainWindow
{
    void ConfigurePlayer()
    {
        library.Player = PlayerName ?? Environment.UserName;
        library.GameNickname = GameNames.Valid(prefs.GameNickname) ? prefs.GameNickname : null;
        NameLink.ToolTip = library.GameNickname is { } nick ? "Im Spiel · " + nick : "Namen für Spiele festlegen";
    }

    bool applyingName;

    void OpenGameName(object sender, RoutedEventArgs e)
    {
        OpenOverlay("Spielername");
        var page = overlayId;
        var mint = (Brush)FindResource("Mint");
        var muted = (Brush)FindResource("Muted");
        var amber = new SolidColorBrush(Color.FromRgb(255, 202, 112));
        TextBlock Label(string text, Brush color, double size = 14) => new()
        {
            Text = text, Foreground = color, TextWrapping = TextWrapping.Wrap, FontSize = size,
            VerticalAlignment = VerticalAlignment.Center
        };

        OverlayHeader.Children.Add(Label("Gilt für installierte und künftige Spiele auf diesem PC. Auch lokale Windows-Spielprofile werden angepasst. Dein LANdash-Profil bleibt unverändert.", muted, 15));
        var input = new TextBox { Text = library.GameNickname ?? PlayerName ?? "", MinWidth = 160,
            Margin = new Thickness(0, 0, 10, 12), VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(input, "Name im Spiel");
        var status = Label("", mint);
        status.Margin = new Thickness(0, 0, 0, 10);
        var actions = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        var apply = new Button { Content = "Übernehmen", Style = (Style)FindResource("Primary"), Margin = new Thickness(0, 0, 8, 12) };
        var copy = ActionButton("Kopieren", () =>
        {
            try { Clipboard.SetText(input.Text.Trim()); Feedback("Name kopiert. Du kannst ihn im Spiel einfügen."); }
            catch (Exception) { Feedback("Zwischenablage ist belegt.", true); }
        });
        var disable = new Button { Content = "Automatik aus", Margin = new Thickness(0, 0, 0, 12) };
        apply.Click += (_, _) => Save(true);
        disable.Click += (_, _) => Save(false);
        foreach (var b in new[] { disable, copy, apply })
        {
            DockPanel.SetDock(b, Dock.Right);
            actions.Children.Add(b);
        }
        actions.Children.Add(input);
        OverlayHeader.Children.Add(actions);
        OverlayHeader.Children.Add(status);

        void Feedback(string text, bool warn = false)
        {
            status.Text = text;
            status.Foreground = warn ? amber : mint;
        }

        void Validate(bool showHint = true)
        {
            var name = input.Text.Trim();
            apply.IsEnabled = !applyingName && GameNames.Valid(name);
            disable.IsEnabled = !applyingName && library.GameNickname != null;
            copy.IsEnabled = name.Length != 0;
            if (!showHint) return;
            if (applyingName) Feedback("Spielprofile werden aktualisiert …");
            else if (!apply.IsEnabled) Feedback(GameNames.Rules, name.Length != 0);
            else if (library.GameNickname == name) Feedback("Automatisch aktiv · " + name);
            else Feedback("Mit „Übernehmen“ wird der Name gespeichert und vor jedem Spielstart geprüft.");
        }

        void Rows()
        {
            ContentList.Children.Clear();
            var items = installed.Values.Select(a => a.Release).Concat(catalog).Concat(archived)
                .DistinctBy(r => r.Game.Id).OrderBy(r => r.Game.Title)
                .Select(r => (Game: r.Game, Info: installed.TryGetValue(r.Game.Id, out var app)
                    ? library.NameSupportFor(app) : GameNames.Describe(r.Game.Id))).ToArray();
            if (items.Length == 0) AddParagraph("Die Spiele erscheinen hier, sobald eine Bibliothek geladen ist.");
            foreach (var mode in new[] { NameMode.File, NameMode.Launch, NameMode.Manual })
            {
                var games = items.Where(g => g.Info.Mode == mode).ToArray();
                if (games.Length == 0) continue;
                var heading = Label((mode switch
                {
                    NameMode.File => "Lokale Profile",
                    NameMode.Launch => "Beim Spielstart",
                    _ => "Im Spiel oder Konto ändern"
                }) + "  ·  " + games.Length, mint, 16);
                heading.FontWeight = FontWeights.Bold;
                heading.Margin = new Thickness(0, 9, 0, 6);
                ContentList.Children.Add(heading);
                foreach (var game in games)
                {
                    var id = game.Game.Id;
                    var info = game.Info;
                    var detail = info.Detail;
                    var brush = muted;
                    if (mode == NameMode.File)
                    {
                        if (!installed.ContainsKey(id)) detail = id is "rvgl" or "supertuxkart" ?
                            "Nach Anlegen eines lokalen Profils" : "Nach Installation";
                        else if (library.NameStatus(id) is { } result)
                        {
                            detail = result.Message;
                            brush = result.Success ? mint : amber;
                        }
                    }
                    var row = new Grid { ToolTip = info.Detail };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.05, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition());
                    var title = Label(game.Game.Title, Brushes.White, 15);
                    title.Margin = new Thickness(0, 0, 10, 0);
                    row.Children.Add(title);
                    var description = Label(detail, brush);
                    Grid.SetColumn(description, 1);
                    row.Children.Add(description);
                    ContentList.Children.Add(new Border { BorderBrush = (Brush)FindResource("Panel"), BorderThickness = new Thickness(0, 0, 0, 1),
                        Padding = new Thickness(0, 7, 6, 7), Child = row });
                }
            }
        }

        async void Save(bool enable)
        {
            if (applyingName || (enable && !apply.IsEnabled)) return;
            var target = library;
            var newName = enable ? input.Text.Trim() : null;
            try
            {
                var settings = prefs with { GameNickname = newName };
                Package.Write(SettingsPath, settings);
                prefs = settings;
                ConfigurePlayer();
                if (!enable)
                {
                    input.Text = PlayerName ?? "";
                    Validate();
                    Rows();
                    Feedback("Automatik aus. Bereits gespeicherte Spielnamen bleiben erhalten.");
                    return;
                }
                applyingName = true;
                input.IsEnabled = false;
                Validate();
                var results = await Task.Run(() => ClientCatalog.InstalledGames(target, cache).Values
                    .Where(a => target.NameSupportFor(a).Mode == NameMode.File)
                    .Select(target.ApplyNickname).ToArray());
                if (page != overlayId) return;
                Rows();
                var pending = results.Count(r => !r.Success);
                var summary = results.Length == 0 ? "Bereit für künftige Installationen" :
                    $"Lokale Profile aktualisiert · {results.Length - pending} von {results.Length}";
                Feedback($"Aktiv · {newName}    ·    {summary}", pending > 0);
            }
            catch (Exception ex) { Feedback("Fehler beim Speichern oder Übernehmen. " + ex.Message, true); }
            finally
            {
                applyingName = false;
                input.IsEnabled = true;
                if (page != overlayId && Overlay.IsVisible && DialogTitle.Text == "Spielername") OpenGameName(this, new());
                else Validate(false);
            }
        }

        input.TextChanged += (_, _) => Validate();
        input.KeyDown += (_, args) => { if (args.Key == Key.Enter) { args.Handled = true; Save(true); } };
        Validate();
        Rows();
        input.Focus();
        input.SelectAll();
    }
}
