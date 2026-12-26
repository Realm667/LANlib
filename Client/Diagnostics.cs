using System.Diagnostics;
using System.IO;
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
        OpenOverlay("Spiel auswählen");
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

    async void ShowChecks(Release? item, string? summary = null)
    {
        OpenOverlay("Systemcheck", maxHeight: 660);
        int session = overlayId;
        var folder = library;
        var local = item == null ? null : installed.GetValueOrDefault(item.Game.Id);
        var app = local?.Release.Hash == item?.Hash ? local : null;
        var exe = app == null ? null : Path.Combine(folder.Folder(app), app.Release.Game.Exe);
        var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
        var retry = ActionButton("Erneut prüfen", () => ShowChecks(item));
        retry.Margin = new Thickness(0);
        retry.IsEnabled = false;
        actions.Children.Add(retry);
        OverlayFooter.Children.Add(actions);
        AddParagraph("Prüfe Serverkatalog, Netzwerk, Speicher und Windows-Komponenten …");
        try
        {
            var refresh = Refresh();
            var results = await Task.Run(() =>
            {
                var ip = SystemChecks.Addresses();
                var firewall = SystemChecks.Firewall(Environment.ProcessPath!);
                var gameRule = app != null && item?.Game.Inbound == true ? GameFirewall(folder.Folder(app), item.Game) : null;
                return (ip, firewall, gameRule, components: SystemChecks.Inspect());
            });
            await refresh;
            if (session != overlayId) return;
            var server = prefs.Server;
            ContentList.Children.Clear();
            if (summary != null)
            {
                var missing = results.components.Count(c => c.Present == false);
                var unknown = results.components.Count(c => c.Present == null);
                AddParagraph($"{summary}\nErneut geprüft · {missing} fehlen · {unknown} ungeklärt");
            }
            var steps = SystemChecks.MissingSetups(results.components, Environment.OSVersion.Version.Build, FindRuntime);
            int setups = catalog.Count(r => r.Game.Id.StartsWith("runtime-", StringComparison.Ordinal));
            if (server != null && online && setups == 0)
                AddParagraph("Keine Windows-Setups im Serverkatalog. Prüfe am Server den Unterordner components im Paketordner und die laufende Dienstversion (ab 0.4.10). Danach „Erneut prüfen“ wählen.");
            var all = ActionButton("Alle fehlenden Komponenten installieren", () => StartSetups(steps, item), true);
            all.Margin = new Thickness(0, 0, 10, 0);
            all.IsEnabled = steps.Length > 0 && job == null && !updateRequired;
            all.ToolTip = steps.Length == 0 ? "Keine fehlenden Komponenten mit verfügbarem Setup." :
                string.Join("\n", steps.Select(step => step.Package.Label));
            ToolTipService.SetShowOnDisabled(all, true);
            actions.Children.Insert(0, all);
            var required = item?.Game.Requires ?? [];
            var offered = new HashSet<string>();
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
                foreach (var component in neededComponents) CheckComponent(gameSection, component, item, true, offered);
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
            CheckRow(networkSection, "Paketserver", server == null ? "Nicht verbunden" :
                online ? "Erreichbar" : catalogError ?? "Offline", server != null && online, server?.Address);
            CheckRow(networkSection, "Windows-Setups", $"{setups} " +
                (server != null && online ? "im Serverkatalog" : "im gespeicherten Katalog"));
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
                foreach (var component in other) CheckComponent(components, component, item, false, offered);
                ContentList.Children.Add(new Expander
                {
                    Header = $"{(item == null ? "Windows-Komponenten" : "Weitere Windows-Komponenten")}   ·   {other.Count(c => c.Present == true)} von {other.Length} erkannt",
                    Content = components, Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 4),
                    Foreground = Foreground, Background = new SolidColorBrush(Color.FromRgb(32, 32, 57))
                });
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

    Release? FindRuntime(string id) => catalog.FirstOrDefault(r => r.Game.Id == id) ?? installed.GetValueOrDefault(id)?.Release;

    void CheckComponent(Panel section, Component component, Release? game, bool required, HashSet<string> offered)
    {
        string state = component.Present switch { true => "Erkannt", false => "Nicht erkannt", null => "Prüfung nicht möglich" };
        if (component.Present == true)
        {
            CheckRow(section, component.Name, state, required ? true : null);
            return;
        }
        var id = SystemChecks.SetupId(component.Id, Environment.OSVersion.Version.Build);
        var package = SystemChecks.FindSetup(component.Id, Environment.OSVersion.Version.Build, FindRuntime);
        if (id == null && package == null)
        {
            CheckRow(section, component.Name, state, required ? component.Present : null,
                component.Id == "directplay" ? "Legacykomponenten → DirectPlay aktivieren." :
                ".NET Framework 3.5 aktivieren. Windows benötigt ggf. Windows Update oder ein passendes Installationsmedium.");
            var features = ActionButton("Windows-Features öffnen", () =>
            {
                try
                {
                    using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,
                        "OptionalFeatures.exe")) { UseShellExecute = true });
                }
                catch (Exception ex) { ShowError(ex); }
            });
            features.HorizontalAlignment = HorizontalAlignment.Right;
            section.Children.Add(features);
            return;
        }
        var detail = component.Id == "net48" && package == null ? "In Windows 11 enthalten. Bitte Windows Update prüfen." :
            package == null ? $"Kein Setup im Katalog ({id})." : null;
        CheckRow(section, component.Name, state, required ? component.Present : null, detail);
        if (package != null && offered.Add(package.Game.Id))
        {
            var action = ActionButton($"{package.Game.Title} · {Size(package.Bytes)} · Setup öffnen",
                () => StartSetups([new(package, [component.Id])], game, single: true));
            action.HorizontalAlignment = HorizontalAlignment.Right;
            action.ToolTip = package.Label + "\n" + package.Game.Notes;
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

    async void StartSetups(SystemChecks.SetupStep[] steps, Release? game, bool single = false)
    {
        if (job != null || updateRequired || steps.Length == 0) return;
        var names = string.Join("\n", steps.Select(s => $"• {s.Package.Label}  ({Size(s.Package.Bytes)})"));
        var prompt = single ? "Dieses Setup bereitstellen und öffnen?" :
            "Alle verfügbaren Setups für fehlende Komponenten nacheinander starten?\n" +
            "Auch Komponenten für andere Spiele sind enthalten. Windows-Features ohne Setup bleiben manuell.";
        if (MessageBox.Show(this, $"{prompt}\n\n{names}\n\nPrüfe den Herausgeber und bestätige die einzelnen Installationsdialoge. " +
            "Abbrechen stoppt die Reihe nach dem laufenden Setup.", "Windows-Komponenten",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes ||
            job != null || updateRequired) return;
        CloseOverlay(this, new());
        using var cancel = new CancellationTokenSource();
        job = cancel;
        Activity.Visibility = Visibility.Visible;
        Phase.Text = "Prüfe benötigte Komponenten …";
        Progress.IsIndeterminate = true;
        Sources.Text = "";
        Render();
        var notes = new List<string>();
        bool restart = false;
        using var registration = cancel.Token.Register(() => Phase.Text = "Abgebrochen · Ein laufendes Setup bitte im Installationsfenster beenden.");
        try
        {
            for (int i = 0; i < steps.Length && !cancel.IsCancellationRequested; i++)
            {
                var (package, ids) = steps[i];
                var prefix = $"{i + 1} von {steps.Length}   ·   ";
                try
                {
                    var current = await Task.Run(() => SystemChecks.Inspect(ids));
                    if (current.All(c => c.Present == true) || !single && !current.Any(c => c.Present == false))
                        continue;
                    cancel.Token.ThrowIfCancellationRequested();
                    if (updateRequired) { notes.Add("Bitte zuerst LANlib aktualisieren."); break; }
                    var code = await RunSetup(package, prefix, cancel);
                    if (SystemChecks.VersionAlreadyInstalled(code))
                    {
                        var verified = await Task.Run(() => SystemChecks.Inspect(ids));
                        notes.Add(package.Game.Title + (verified.All(c => c.Present == true)
                            ? " ist bereits installiert."
                            : " meldet eine vorhandene Version. Bitte die noch fehlenden Komponenten prüfen."));
                        continue;
                    }
                    if (code is 1602 or 1223 or unchecked((int)0x80070642) or unchecked((int)0x800704C7))
                    {
                        notes.Add(package.Game.Title + " wurde abgebrochen. Weitere Setups wurden gestoppt.");
                        break;
                    }
                    if (code is 3010 or 1641)
                    {
                        restart = true;
                        if (code == 1641) break;
                    }
                    else if (code != 0) notes.Add($"{package.Game.Title} meldete Fehlercode {code}.");
                }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested) { break; }
                catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
                {
                    notes.Add("Windows-Freigabe abgebrochen. Weitere Setups wurden gestoppt.");
                    break;
                }
                catch (Exception ex) { notes.Add(package.Game.Title + " · " + ex.GetBaseException().Message); }
            }
        }
        finally
        {
            active = null;
            job = null;
            Activity.Visibility = Visibility.Collapsed;
            Render();
        }
        if (cancel.IsCancellationRequested) notes.Add("Installation abgebrochen.");
        if (restart) notes.Add("Bitte Windows neu starten und erneut prüfen.");
        var summary = notes.Count == 0 ? "Installation beendet." : string.Join("\n", notes);
        if (IsVisible && !Overlay.IsVisible) ShowChecks(game, summary);
        else if (IsVisible && notes.Count > 0) MessageBox.Show(this, summary, "Windows-Komponenten");
    }

    async Task<int> RunSetup(Release package, string prefix, CancellationTokenSource cancel)
    {
        var id = package.Game.Id;
        if (FindRuntime(id)?.Hash != package.Hash)
            throw new InvalidOperationException("Der Katalog hat sich geändert. Bitte erneut prüfen.");
        active = package;
        var app = installed.GetValueOrDefault(id);
        if (app?.Release.Hash != package.Hash || !File.Exists(Path.Combine(library.Folder(app), package.Game.Exe)))
        {
            await RunItem(package, false, false, cancel, prefix);
            Render();
            app = installed.GetValueOrDefault(id);
        }
        cancel.Token.ThrowIfCancellationRequested();
        if (app?.Release.Hash != package.Hash || FindRuntime(id)?.Hash != package.Hash)
            throw new InvalidOperationException("Setup nicht mehr aktuell. Bitte erneut prüfen.");
        if (library.Running(app)) throw new InvalidOperationException("Setup läuft bereits.");
        GuardLaunch(app);
        Phase.Text = prefix + package.Game.Title + "   ·   Warte auf Installationsfenster";
        Progress.IsIndeterminate = true;
        var path = Path.Combine(library.Folder(app), package.Game.Exe);
        using var setup = Game.IsBatchFile(path) ? library.Play(app) : Process.Start(new ProcessStartInfo(path)
            { WorkingDirectory = Path.GetDirectoryName(path)!, UseShellExecute = true });
        if (setup == null) throw new IOException("Setup konnte nicht gestartet werden.");
        // Never interrupt a running installer. Cancellation prevents the next launch.
        await setup.WaitForExitAsync();
        return setup.ExitCode;
    }
}
