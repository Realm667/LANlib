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
    record PairResult(Guid Id, string Token, PlayerProfile Profile, string ProfileToken);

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
        string code = PairCode.Password.Trim();
        if (code.Length > 0)
        {
            PairCode.Clear();
            if (code.Length != 6 || !code.All(char.IsAsciiDigit))
                throw new IOException("Bitte den sechsstelligen LANdash-Kopplungscode eingeben.");
            if (MessageBox.Show(this, "Nur bei einem vertrauenswürdigen Server fortfahren. Der Server löst den Code bei LANdash ein " +
                "und leitet das Profil an diesen PC weiter. Die bisherige LANlib-Kopplung wird ersetzt. LANcade bleibt verbunden.",
                "LANdash über LANlib koppeln", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return null;
            using var client = server.Open();
            using var reply = await client.PostAsJsonAsync("pair", new { code });
            if (!reply.IsSuccessStatusCode) throw new IOException("Kopplung fehlgeschlagen. Code prüfen und später erneut versuchen.");
            var result = await reply.Content.ReadFromJsonAsync<PairResult>();
            if (result == null || result.Profile?.ProfileId is not { Length: 32 } profileId ||
                !profileId.All(char.IsAsciiHexDigit) || result.Token is not { Length: 64 } || !result.Token.All(char.IsAsciiHexDigit) ||
                result.ProfileToken is not { Length: 64 } || !result.ProfileToken.All(char.IsAsciiHexDigit))
                throw new IOException("Ungültige Kopplungsantwort.");
            saved = new ExternalLogin(result.Id, server.Fingerprint, profileId, result.Token);
            using var dashboard = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
                { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 2 * 1024 * 1024 };
            var verified = await new DashboardApi(dashboard).Refresh(
                new Account(result.Profile, result.ProfileToken, true), CancellationToken.None);
            if (verified.Profile.ProfileId != profileId) throw new IOException("LANdash-Profil stimmt nicht überein.");
            if (prefs.Server is { InternetToken: not null } previous) DisconnectExternal(previous);
            StoreSecret(ProfilePath, verified);
            StoreSecret(Path.Combine(data, "internet.bin"), saved);
            LoadProfile();
            try { await UpdateAvatar(dashboard, verified.Profile, CancellationToken.None); LoadProfile(); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.Message); }
        }
        if (saved == null) throw new IOException("Bitte neben dem LANdash-Code auf „Code abrufen“ klicken oder den sechsstelligen Code eingeben.");
        var external = server with { InternetToken = saved.Token };
        using var check = external.Open();
        using var response = await check.GetAsync("access");
        if (response.StatusCode == HttpStatusCode.Forbidden)
            throw new IOException($"Freigabe ausstehend · Kennung {saved.Id.ToString("N")[..8]}. Nach Freigabe ohne Code erneut verbinden.");
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new IOException("Freigabe wurde entzogen. Einen neuen Kopplungscode anfordern.");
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
