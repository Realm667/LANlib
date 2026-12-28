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
        string before = Address.Text;
        SearchButton.IsEnabled = false;
        Results.Children.Clear();
        DiscoveryStatus.Text = "Suche nach LANlib-Servern …";
        try
        {
            var found = await FindServers();
            if (!Config.IsVisible || !Config.IsEnabled) return;
            DiscoveryStatus.Text = found.Length switch
            {
                0 => "Kein LAN-Server gefunden.",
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
            var match = found.FirstOrDefault(x => x.Server.Fingerprint == prefs.Server?.Fingerprint);
            if (match == null && prefs.Server == null && found.Length == 1) match = found[0];
            if (match != null && Address.Text == before &&
                (string.IsNullOrWhiteSpace(before) || before == prefs.Addresses?.Lan || sender == SearchButton))
            {
                Address.Text = match.Server.Address;
                if (found.Length == 1)
                {
                    Results.Children.Clear();
                    DiscoveryStatus.Text = match.Name + " · automatisch gefunden";
                }
            }
        }
        catch (Exception) { DiscoveryStatus.Text = "LAN-Suche nicht verfügbar. Serveradresse manuell eingeben."; }
        finally { SearchButton.IsEnabled = true; }
    }

    async Task<Connection> ChooseEndpoint(ServerAddresses addresses)
    {
        if (addresses.Mode != ConnectionMode.Lan && addresses.Internet != null &&
            (addresses.Mode == ConnectionMode.Internet || addresses.Lan == null || PairCode.Password.Length > 0))
            return await Connection.Discover(addresses.Internet);

        if (addresses.Mode == ConnectionMode.Lan || addresses.Internet == null)
            return await Connection.Discover(addresses.Lan!);

        try
        {
            using var timeout = new CancellationTokenSource(2500);
            var lan = await Connection.Discover(addresses.Lan!, timeout.Token);
            // Do not switch to a different machine reusing the office address when travelling.
            if (prefs.Server == null || prefs.Server.Fingerprint == lan.Fingerprint) return lan;
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or OperationCanceledException or System.IO.IOException) { }
        return await Connection.Discover(addresses.Internet);
    }

    async Task<bool> Reconnect(Connection previous)
    {
        bool Idle() => job == null && !Config.IsVisible && Config.IsEnabled && prefs.Server == previous &&
            !updateRequired && IsVisible;
        var addresses = prefs.Addresses ?? ServerAddresses.FromLegacy(previous);
        if (!Idle() || addresses.Mode == ConnectionMode.Internet) return false;

        FoundServer[] found;
        try { found = await FindServers(); }
        catch (Exception) { found = []; }
        if (!Idle()) return false;
        async Task<bool> Switch(Connection candidate)
        {
            // Both the discovered address and any configured second route must match the pinned certificate.
            string? revision = null;
            Release[] games;
            try
            {
                using var timeout = new CancellationTokenSource(candidate.InternetToken == null ? 3000 : 12000);
                games = await candidate.Catalog(value => revision = value, timeout.Token);
            }
            catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or OperationCanceledException or
                System.IO.IOException or System.Text.Json.JsonException) { return false; }
            if (!Idle()) return false;
            var routes = candidate.InternetToken == null ? addresses with { Lan = candidate.Address } : addresses;
            var settings = prefs with { Server = candidate, Addresses = routes };
            Package.Write(SettingsPath, settings);
            prefs = settings;
            AcceptCatalog(candidate, games, revision);
            await SyncPeers(true);
            return true;
        }

        if (addresses.LocalAlternative(previous, found) is {} lan && await Switch(lan)) return true;
        if (!Idle() || previous.InternetToken != null || addresses.Internet == null ||
            addresses.Mode != ConnectionMode.Automatic) return false;
        var secret = SavedLogin(data, previous);
        return addresses.ExternalAlternative(previous, secret?.Token) is {} external && await Switch(external);
    }
}
