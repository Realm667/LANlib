using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;

namespace LANlib;

public partial class MainWindow
{
    record ExternalLogin(Guid Id, string Fingerprint, string Profile, string Token);
    record AccessResult(Guid Id, string Token, string ProfileId);

    static T? LocalSecret<T>(string file) where T : class
    {
        if (!File.Exists(file)) return null;
        return JsonSerializer.Deserialize<T>(ProtectedData.Unprotect(File.ReadAllBytes(file), null,
            DataProtectionScope.CurrentUser), Package.Json);
    }
    static void StoreSecret<T>(string file, T value)
    {
        byte[] bytes = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(value, Package.Json),
            null, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(file + ".tmp", bytes);
        File.Move(file + ".tmp", file, true);
    }

    static ExternalLogin? SavedLogin(string folder, Connection server)
    {
        var login = LocalSecret<ExternalLogin>(Path.Combine(folder, "internet.bin"));
        var account = LocalSecret<Account>(Path.Combine(folder, "landash.bin"));
        return login != null && login.Fingerprint == server.Fingerprint &&
            login.Profile == account?.Profile.ProfileId ? login : null;
    }

    internal static Preferences LoadSettings(string path)
    {
        var config = Package.Read<Preferences>(path);
        var addresses = config.Addresses ?? ServerAddresses.FromLegacy(config.Server);
        config = config with { Addresses = addresses };
        if (config.Server is not {} server || server.Address != addresses.Internet) return config;
        try
        {
            if (SavedLogin(Path.GetDirectoryName(path)!, server) is {} saved)
                return config with { Server = server with { InternetToken = saved.Token } };
        }
        catch (Exception) { }
        return config with { Server = addresses.Mode == ConnectionMode.Automatic && addresses.Lan != null
            ? new Connection(addresses.Lan, server.Fingerprint) : null };
    }

    async Task<Connection?> ConnectExternal(Connection server)
    {
        var saved = SavedLogin(data, server);
        if (saved == null)
        {
            var account = ReadProfile();
            if (account is not { Independent: true }) account = await SignIn(default);
            if (account == null) return null;
            if (MessageBox.Show(this, $"Zugriff als {account.Profile.Nickname} bei {server.Address} anfragen?\n\n" +
                "Der Server erhält deinen Nickname und deine LANlib-Profil-ID. Ein Admin muss diesen PC freigeben.",
                "LANlib · Internetzugriff", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return null;
            using var dashboard = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
                { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 32768 };
            string ticket;
            try { ticket = await new DashboardApi(dashboard).Ticket(account, server.Fingerprint, default); }
            catch (ProfileDisconnectedException)
            {
                ForgetProfile();
                throw new IOException("LANdash-Anmeldung wurde aufgehoben. Bitte erneut anmelden.");
            }
            using var client = server.Open();
            using var reply = await client.PostAsJsonAsync("account-login", new { ticket });
            if (!reply.IsSuccessStatusCode)
                throw new IOException("Anmeldung fehlgeschlagen. Serverversion ab 0.4.26 und Internetzugang prüfen.");
            var result = await reply.Content.ReadFromJsonAsync<AccessResult>();
            if (result == null || result.Id == Guid.Empty || result.ProfileId != account.Profile.ProfileId ||
                result.Token is not { Length: 64 } || !result.Token.All(char.IsAsciiHexDigit))
                throw new IOException("Ungültige Anmeldeantwort.");
            saved = new ExternalLogin(result.Id, server.Fingerprint, result.ProfileId, result.Token);
            if (prefs.Server is { InternetToken: not null } previous) DisconnectExternal(previous);
            StoreSecret(Path.Combine(data, "internet.bin"), saved);
        }
        var external = server with { InternetToken = saved.Token };
        using var check = external.Open();
        using var response = await check.GetAsync("access");
        if (response.StatusCode == HttpStatusCode.Forbidden)
            throw new IOException($"Freigabe ausstehend · Kennung {saved.Id.ToString("N")[..8]}. Nach Freigabe erneut verbinden.");
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            File.Delete(Path.Combine(data, "internet.bin"));
            throw new IOException("Freigabe entzogen. Über „Verbinden“ kannst du erneut Zugriff anfragen.");
        }
        response.EnsureSuccessStatusCode();
        return external;
    }

    async void DisconnectExternal(Connection previous)
    {
        if (previous.InternetToken == null) return;
        job?.Cancel();
        queuePaused = false;
        pending.Clear();
        online = false;
        prefs = prefs with { Server = null };
        await syncing.WaitAsync();
        try
        {
            var old = peers;
            peers = null;
            if (old != null) await old.DisposeAsync();
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.Message); }
        finally { syncing.Release(); }
        try
        {
            using var http = previous.Open();
            using var result = await http.PostAsync("disconnect", null);
        }
        catch (Exception) { }
        Render();
    }
}
