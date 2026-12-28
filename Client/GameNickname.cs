using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace LANlib;

public partial class MainWindow
{
    void ConfigurePlayer(bool sync = true)
    {
        library.Player = PlayerName ?? Environment.UserName;
        var previous = library.GameNickname;
        library.GameNickname = prefs.ResolveGameNickname(profile?.Nickname);
        NameLink.ToolTip = library.GameNickname is { } nick ? "Im Spiel · " + nick : "Namen für Spiele festlegen";
        if (sync && prefs.GameNickname == null && library.GameNickname is { } current && current != previous)
            _ = SyncProfileName();
    }

    Task nameSync = Task.CompletedTask;
    bool applyingName => !nameSync.IsCompleted;

    async Task SyncProfileName()
    {
        try { await ApplyToInstalled(); }
        catch (Exception ex)
        {
            // A busy or unavailable library must not invalidate a successful sign-in.
            System.Diagnostics.Debug.WriteLine(ex);
            NameLink.ToolTip = "Spielprofile konnten nicht aktualisiert werden. LANlib versucht es beim Spielstart erneut.";
        }
    }

    Task<NameResult[]> ApplyToInstalled()
    {
        var target = library;
        var snapshot = cache;
        var name = target.GameNickname;
        var previous = nameSync;
        async Task<NameResult[]> Apply()
        {
            try { await previous; }
            catch (Exception) { /* The preceding request reports its own failure. */ }
            if (target != library || name == null || name != target.GameNickname) return [];
            return await Task.Run(() => ClientCatalog.InstalledGames(target, snapshot).Values
                .Where(a => ClientCatalog.IsGame(a.Release.Game.Id) && target.NameSupportFor(a).Mode == NameMode.File)
                .TakeWhile(_ => target.GameNickname == name)
                .Select(target.ApplyNickname).ToArray());
        }
        var task = Apply();
        nameSync = task;
        return task;
    }

    async void OpenGameName(object sender, RoutedEventArgs e)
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

        OverlayHeader.Children.Add(Label("LANlib verwendet deinen LANdash-Nickname für unterstützte Spiele und lokale Spielprofile. Ein eigener Spielername gilt nur auf diesem PC.", muted, 15));
        var input = new TextBox { Text = library.GameNickname ?? PlayerName ?? "", MinWidth = 160,
            Margin = new Thickness(0, 0, 10, 12), VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(input, "Name im Spiel");
        var status = Label("", mint);
        var follow = new Button { Content = "LANdash verwenden", Padding = new Thickness(12, 6, 12, 6),
            Margin = new Thickness(10, 0, 0, 0), ToolTip = "Eigenen Spielernamen entfernen und dem LANdash-Profil folgen" };
        var actions = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        var apply = new Button { Content = "Übernehmen", Style = (Style)FindResource("Primary"), Margin = new Thickness(0, 0, 8, 12) };
        var copy = ActionButton("Kopieren", () =>
        {
            try { Clipboard.SetText(input.Text.Trim()); Feedback("Name kopiert. Du kannst ihn im Spiel einfügen."); }
            catch (Exception) { Feedback("Zwischenablage ist belegt.", true); }
        });
        var disable = new Button { Content = "Automatik aus", Margin = new Thickness(0, 0, 0, 12) };
        follow.Click += (_, _) => Save(true, followProfile: true);
        apply.Click += (_, _) => Save(true);
        disable.Click += (_, _) => Save(false);
        foreach (var b in new[] { disable, copy, apply })
        {
            DockPanel.SetDock(b, Dock.Right);
            actions.Children.Add(b);
        }
        actions.Children.Add(input);
        OverlayHeader.Children.Add(actions);
        var source = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(follow, Dock.Right);
        source.Children.Add(follow);
        source.Children.Add(status);
        OverlayHeader.Children.Add(source);

        void Feedback(string text, bool warn = false)
        {
            status.Text = text;
            status.Foreground = warn ? amber : mint;
        }

        void Validate(bool showHint = true)
        {
            var name = input.Text.Trim();
            apply.IsEnabled = !applyingName && GameNames.Valid(name);
            disable.IsEnabled = !applyingName && !prefs.GameNicknameDisabled;
            follow.Visibility = prefs.GameNicknameDisabled || prefs.GameNickname != null ? Visibility.Visible : Visibility.Collapsed;
            follow.IsEnabled = !applyingName;
            copy.IsEnabled = name.Length != 0;
            if (!showHint) return;
            if (applyingName) Feedback("Spielprofile werden aktualisiert …");
            else if (prefs.GameNicknameDisabled && name == (PlayerName ?? "")) Feedback("Automatik aus");
            else if (prefs.GameNickname == null && profile == null && name.Length == 0) Feedback("Melde dich bei LANdash an oder gib einen eigenen Spielernamen ein.");
            else if (!apply.IsEnabled) Feedback((name == profile?.Nickname ? "Bitte wähle für Spiele einen anderen Namen. " : "") + GameNames.Rules, name.Length != 0);
            else if (library.GameNickname == name) Feedback((prefs.GameNickname == null ? "Von LANdash · " : "Eigener Spielername · ") + name);
            else Feedback("Mit „Übernehmen“ wird der Name gespeichert und vor jedem Spielstart geprüft.");
        }

        void Rows()
        {
            ContentList.Children.Clear();
            var items = ClientCatalog.PlayerGames(installed.Values.Select(a => a.Release), catalog, archived)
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

        async void Save(bool enable, bool followProfile = false)
        {
            if (applyingName || (enable && !followProfile && !apply.IsEnabled)) return;
            var manual = enable && !followProfile && input.Text.Trim() != profile?.Nickname ? input.Text.Trim() : null;
            try
            {
                var settings = prefs with { GameNickname = manual, GameNicknameDisabled = !enable };
                Package.Write(SettingsPath, settings);
                prefs = settings;
                ConfigurePlayer(sync: false);
                input.Text = library.GameNickname ?? PlayerName ?? "";
                if (library.GameNickname is not { } newName)
                {
                    Validate();
                    Rows();
                    if (!enable) Feedback("Automatik aus. Bereits gespeicherte Spielnamen bleiben erhalten.");
                    return;
                }
                input.IsEnabled = false;
                var update = ApplyToInstalled();
                Validate();
                var results = await update;
                if (page != overlayId) return;
                Rows();
                var pending = results.Count(r => !r.Success);
                var summary = results.Length == 0 ? "Bereit für künftige Installationen" :
                    $"Lokale Profile aktualisiert · {results.Length - pending} von {results.Length}";
                Feedback($"{(manual == null ? "Von LANdash" : "Eigener Spielername")} · {newName}   ·   {summary}", pending > 0);
            }
            catch (Exception ex) { Feedback("Fehler beim Speichern oder Übernehmen. " + ex.Message, true); }
            finally
            {
                input.IsEnabled = true;
                Validate(false);
            }
        }

        input.TextChanged += (_, _) => Validate();
        input.KeyDown += (_, args) => { if (args.Key == Key.Enter) { args.Handled = true; Save(true); } };
        Validate();
        Rows();
        input.Focus();
        input.SelectAll();
        if (applyingName)
        {
            try { await nameSync; }
            catch (Exception) { /* The sync request reports errors. */ }
            if (page == overlayId) { Validate(); Rows(); }
        }
    }
}
