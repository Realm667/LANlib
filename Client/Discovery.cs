using System.Windows;
using System.Windows.Controls;

namespace LANlib;

public partial class MainWindow
{
    Task<FoundServer[]>? search;

    async Task<FoundServer[]> FindServers()
    {
        if (search != null) return await search;
        try { return await (search = Task.Run(LanDiscovery.Find)); }
        finally { search = null; }
    }

    async void SearchLan(object sender, RoutedEventArgs e)
    {
        if (!SearchButton.IsEnabled) return;
        SearchButton.IsEnabled = false;
        Results.Children.Clear();
        DiscoveryStatus.Text = "Suche nach LANlib-Servern …";
        try
        {
            var found = await FindServers();
            if (!Config.IsVisible || !Config.IsEnabled) return;
            DiscoveryStatus.Text = found.Length switch
            {
                0 => "Kein Server gefunden. Adresse eingeben oder erneut suchen.",
                1 => "Ein Server gefunden",
                _ => $"{found.Length} Server gefunden · Bitte auswählen"
            };
            foreach (var item in found)
            {
                var known = item.Server.Fingerprint == prefs.Server?.Fingerprint;
                var label = $"{item.Name}   ·   {new Uri(item.Server.Address).Host}" + (known ? "   ·   Bekannt" : "");
                var button = new Button { Content = label, HorizontalContentAlignment = HorizontalAlignment.Left,
                    Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 0, 5) };
                button.Click += (_, _) => Address.Text = item.Server.Address;
                Results.Children.Add(button);
            }
            if (found.Length == 1 && string.IsNullOrWhiteSpace(Address.Text))
                Address.Text = found[0].Server.Address;
        }
        catch (Exception) { DiscoveryStatus.Text = "LAN-Suche nicht verfügbar. Serveradresse manuell eingeben."; }
        finally { SearchButton.IsEnabled = true; }
    }

    async Task<bool> Reconnect(Connection previous)
    {
        if (previous.InternetToken != null || job != null || Config.IsVisible || updateRequired) return false;
        var found = await FindServers();
        var candidate = found.FirstOrDefault(item => item.Server.Fingerprint == previous.Fingerprint)?.Server;
        if (candidate == null || candidate == previous) return false;

        // A UDP response cannot change trust. Read the catalog over pinned HTTPS first.
        var server = previous with { Address = candidate.Address };
        string? revision = null;
        var games = await server.Catalog(value => revision = value);
        if (job != null || Config.IsVisible || prefs.Server != previous || updateRequired || !IsVisible) return false;
        var settings = prefs with { Server = server };
        Package.Write(SettingsPath, settings);
        prefs = settings;
        AcceptCatalog(server, games, revision);
        await SyncPeers(true);
        return true;
    }
}
