using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LANlib;

public partial class MainWindow
{
    GameFilter filter = new();
    int? groupSize;
    int overlayId;
    bool IsPreloaded(Release r) => installed.GetValueOrDefault(r.Game.Id)?.Release.Hash != r.Hash &&
        File.Exists(library.Archive(r));

    Button ActionButton(string title, Action run, bool primary = false)
    {
        var b = new Button { Content = title, Margin = new Thickness(0, 0, 8, 12) };
        if (primary) b.Style = (Style)FindResource("Primary");
        b.Click += (_, _) => run();
        return b;
    }

    void ToggleGroup(object sender, RoutedEventArgs e)
    {
        if (!filter.Group && groupSize == null) { OpenFilter(sender, e); return; }
        filter = filter with { Group = !filter.Group, Players = null };
        if (tab == 3) tab = 0;
        Render();
    }

    void OpenFilter(object sender, RoutedEventArgs e)
    {
        OpenOverlay("Bibliothek filtern", false);
        var form = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        ContentList.Children.Add(form);
        void Field(string name, FrameworkElement control)
        {
            var box = new StackPanel { Margin = new Thickness(0, 0, 16, 11) };
            box.Children.Add(new TextBlock { Text = name, Foreground = (Brush)FindResource("Muted"), FontSize = 14, Margin = new Thickness(0, 0, 0, 4) });
            System.Windows.Automation.AutomationProperties.SetName(control, name);
            box.Children.Add(control);
            form.Children.Add(box);
        }
        ComboBox Pick(string name, int index, params string[] labels)
        {
            var combo = new ComboBox { ItemsSource = labels, SelectedIndex = index, Height = 34,
                FontSize = 15, Padding = new Thickness(8, 4, 8, 4), Foreground = Brushes.Black };
            Field(name, combo);
            return combo;
        }
        ComboBox YesNo(string name, bool? value) => Pick(name, value == null ? 0 : value.Value ? 1 : 2, "Egal", "Ja", "Nein");
        bool? Value(ComboBox c) => c.SelectedIndex == 0 ? null : c.SelectedIndex == 1;
        TextBox Number(object? value, string label)
        {
            var input = new TextBox { Text = value?.ToString() ?? "", Height = 34, VerticalContentAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(input, label);
            return input;
        }
        (TextBox, TextBox) Range(string label, object? from, object? to)
        {
            var panel = new DockPanel();
            var left = Number(from, label + " von");
            var right = Number(to, label + " bis");
            left.Width = 140;
            panel.Children.Add(left);
            panel.Children.Add(new TextBlock { Text = "bis", Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            panel.Children.Add(right);
            Field(label, panel);
            return (left, right);
        }

        var players = Number(filter.Players, "Spielerzahl");
        var live = new CheckBox { Content = "Für unsere Runde" + (groupSize == null ? " · offline" : $" · {groupSize} PCs"),
            Foreground = Brushes.White, IsChecked = filter.Group, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        players.Width = 78;
        players.IsEnabled = !filter.Group;
        live.Checked += (_, _) => players.IsEnabled = false;
        live.Unchecked += (_, _) => players.IsEnabled = true;
        Field("Spielerzahl", new StackPanel { Orientation = Orientation.Horizontal, Children = { players, live } });
        var genres = catalog.Concat(installed.Values.Select(i => i.Release)).Concat(archived).SelectMany(GameFilter.Genres)
            .Append(filter.Genre ?? "").Where(s => s != "").Distinct(StringComparer.CurrentCultureIgnoreCase).Order().ToArray();
        var genre = Pick("Genre", Array.IndexOf(genres, filter.Genre) + 1, ["Alle Genres", .. genres]);
        var mode = Pick("Spielmodus", filter.Mode, "Alle Modi", "Koop", "PvP");
        var teams = Pick("Teams", filter.Teams, "Alle Varianten", "Teamspiel", "Jeder gegen jeden");
        var (year1, year2) = Range("Erscheinungsjahr", filter.FirstYear, filter.LastYear);
        var (min, max) = Range("Installationsgröße in GB", filter.MinGB, filter.MaxGB);
        var local = Pick("Lokaler Bestand", filter.Storage, "Alle", "Installiert", "Vorgeladen", "Noch nicht geladen");
        var server = YesNo("Gameserver verfügbar laut Katalog", filter.Server);
        var controller = YesNo("Controller-Unterstützung", filter.Controller);
        var internet = YesNo("Internet erforderlich", filter.Internet);
        var hint = new TextBlock { Text = "Leere Felder lassen die Auswahl offen. Bei aktiven Filtern zählen nur bekannte Angaben.",
            TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("Muted"), FontSize = 14, Margin = new Thickness(0, 3, 0, 15) };
        ContentList.Children.Add(hint);
        int? Positive(TextBox input) => string.IsNullOrWhiteSpace(input.Text) ? null :
            int.TryParse(input.Text, out int n) && n > 0 ? n : throw new FormatException("Spielerzahl und Jahre als positive ganze Zahlen eingeben.");
        decimal? GB(TextBox input) => string.IsNullOrWhiteSpace(input.Text) ? null :
            decimal.TryParse(input.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n)
                ? n : throw new FormatException("Größe in GB eingeben, etwa 2,5.");
        void Apply(GameFilter value)
        {
            filter = value;
            if (tab == 3) tab = 0;
            CloseOverlay(sender, e);
            Render();
        }
        void Confirm()
        {
            try
            {
                bool auto = live.IsChecked == true;
                var next = new GameFilter(auto ? null : Positive(players), auto, genre.SelectedIndex > 0 ? (string)genre.SelectedItem : null,
                    Positive(year1), Positive(year2), GB(min), GB(max), mode.SelectedIndex, teams.SelectedIndex,
                    local.SelectedIndex, Value(server), Value(controller), Value(internet));
                if (next.FirstYear > next.LastYear || next.MinGB > next.MaxGB)
                    throw new FormatException("Die Untergrenze darf die Obergrenze nicht überschreiten.");
                Apply(next);
            }
            catch (FormatException ex) { hint.Text = ex.Message; hint.Foreground = Brushes.Wheat; }
        }
        ContentList.Children.Add(new WrapPanel { Children = { ActionButton("Anwenden", Confirm, true),
            ActionButton("Alle Filter löschen", () => Apply(new())) } });
    }
}
