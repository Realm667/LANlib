using System.IO;
using System.Windows;

namespace LANlib;

public partial class MainWindow
{
    bool showingRound, checkingReadiness;
    long nextReadiness;
    string lastRound = "";

    async void UpdateRound()
    {
        if (groupSize != peers?.GroupSize)
        {
            groupSize = peers?.GroupSize;
            if (filter.Group) Render();
            else GroupButton.Content = "Für unsere Runde" + (groupSize.HasValue ? " · " + groupSize : "");
        }
        var p = peers?.Round;
        RoundLink.Visibility = p == null ? Visibility.Collapsed : Visibility.Visible;
        RoundLink.Content = p?.Started == true ? "▶  Einladung" : p?.Winner != null ? "Runde vorbereiten" : "Abstimmen";
        string current = p == null ? "" : $"{p.Id}/{p.Winner}/{p.Started}/{string.Join(',', p.Votes)}/{peers?.Vote?.Hash}";
        if (lastRound != current)
        {
            lastRound = current;
            if (showingRound && p == null) CloseOverlay(this, new());
            if (showingRound || (p?.Started == true && job == null && !Overlay.IsVisible && !Config.IsVisible))
                OpenRound(this, new());
        }
        if (peers is not { } node || checkingReadiness || Environment.TickCount64 < nextReadiness) return;
        checkingReadiness = true;
        try
        {
            var apps = installed.Values.ToArray();
            var folder = library;
            var busy = active?.Game.Id;
            node.InstalledHashes = apps.Select(a => a.Release.Hash).ToArray();
            node.ReadyHashes = await Task.Run(() =>
            {
                var missing = SystemChecks.Inspect(apps.SelectMany(a => a.Release.Game.Requires ?? []))
                    .Where(c => c.Present != true).Select(c => c.Id).ToHashSet();
                return apps.Where(a => a.Release.Game.Id != busy &&
                    a.Release.Game.Executables.All(exe => File.Exists(Path.Combine(folder.Folder(a), exe))) &&
                    !(a.Release.Game.Requires ?? []).Any(missing.Contains))
                    .Select(a => a.Release.Hash).ToArray();
            });
            nextReadiness = Environment.TickCount64 + 5000;
        }
        catch (Exception) { node.ReadyHashes = []; }
        finally { checkingReadiness = false; }
    }

    void OpenRound(object sender, RoutedEventArgs e)
    {
        if (peers is not { Round: { } p } node) return;
        OpenOverlay(p.Winner == null ? "Wofür stimmst du?" : p.Started ? "Einladung zur LAN-Runde" : "Runde vorbereiten", false);
        showingRound = true;
        if (p.Winner == null)
        {
            AddParagraph("Eine Stimme pro verbundenem Client. Bis zur Auswertung kannst du deine Wahl ändern.");
            for (int i = 0; i < p.Hashes.Length; i++)
            {
                var hash = p.Hashes[i];
                var item = catalog.FirstOrDefault(g => g.Hash == hash);
                if (item == null) { AddParagraph("Titel fehlt. Bitte Katalog aktualisieren."); continue; }
                bool chosen = node.Vote == new Ballot(p.Id, hash);
                ContentList.Children.Add(ActionButton($"{(chosen ? "✓  " : "")}{item.Label}   ·   {p.Votes[i]}", () =>
                {
                    node.Vote = new(p.Id, hash);
                    OpenRound(sender, e);
                }, chosen));
            }
            return;
        }
        var game = catalog.FirstOrDefault(g => g.Hash == p.Winner);
        if (game == null) { AddParagraph("Spielversion fehlt. Bitte Katalog aktualisieren."); return; }
        AddParagraph(game.Label);
        AddParagraph(game.Game.Notes);
        var app = installed.GetValueOrDefault(game.Game.Id);
        if (job != null) { AddParagraph("Bitte den laufenden Vorgang abwarten."); return; }
        if (app?.Release.Hash != p.Winner)
            ContentList.Children.Add(ActionButton(app == null ? "Jetzt installieren" : "Aktualisieren", () =>
            {
                CloseOverlay(sender, e);
                StartJob(game, false);
            }, true));
        else if (!p.Started) AddParagraph("Version installiert. Die Spielleitung gibt den Start frei.");
        else ContentList.Children.Add(ActionButton("Spiel starten", () =>
        {
            if (node.Round is not { Started: true } now || now.Id != p.Id || job != null) return;
            CloseOverlay(sender, e);
            try { CheckedPlay(app); } catch (Exception ex) { ShowError(ex); }
        }, true));
        ContentList.Children.Add(ActionButton("Systemcheck", () => ShowChecks(game)));
    }
}
