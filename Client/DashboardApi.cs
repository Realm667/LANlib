using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.RegularExpressions;

namespace LANlib;

record PlayerProfile(string ProfileId, string Nickname, string? Color, string? AvatarUrl, bool CheckedIn, string? RealName = null);
record Account(PlayerProfile Profile, string ProfileToken, bool Independent = false);
sealed class ProfileDisconnectedException : Exception;

sealed class DashboardApi(HttpClient http)
{
    const string Endpoint = "https://landash.dg-media.com/?api&lanlib=1";
    const string LegacyProfileEndpoint = "https://landash.dg-media.com/?api&lancade=1";
    record Reply(PlayerProfile? Profile, string? ProfileToken);
    record Grant(string Ticket);
    record ApiError(string? Error);
    record Session(string? Csrf, bool SignedIn = false);

    // This short-lived cookie session is only for the player login. LANlib servers get a ticket, never credentials.
    public async Task<Account> SignIn(string username, string password, CancellationToken cancel)
    {
        const string api = "https://landash.dg-media.com/?api";
        const string player = api + "&player";
        if (string.IsNullOrWhiteSpace(username) || username.Trim().Length > 190 || password.Length == 0)
            throw new ArgumentException("Bitte Benutzername oder E-Mail und Passwort eingeben.");
        var start = await http.GetFromJsonAsync<Session>(player, cancel);
        async Task<T> Submit<T>(string url, string? csrf, object body) where T : class
        {
            if (string.IsNullOrWhiteSpace(csrf) || csrf.Length > 256 || csrf.Any(char.IsControl)) throw Invalid();
            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
            request.Headers.Add("X-CSRF", csrf);
            await request.Content.LoadIntoBufferAsync(cancel);
            using var response = await http.SendAsync(request, cancel);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<T>(cancel) ?? throw Invalid();
        }

        var session = await Submit<Session>(player, start?.Csrf,
            new { action = "login", login = username.Trim(), password });
        // External LANdash logins rotate the cookie and return only signedIn. The LAN returns the new state directly.
        if (session.SignedIn && session.Csrf == null)
            session = await http.GetFromJsonAsync<Session>(api, cancel) ?? throw Invalid();
        var result = await Submit<Reply>(api + "&lc=1", session.Csrf,
            new { action = "lcLanlibSignIn", client = "lanlib", shareName = true });
        return ReadAccount(result);
    }

    async Task<T> Post<T>(object body, string? token, CancellationToken cancel, string? profileEndpoint = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, profileEndpoint ?? Endpoint) { Content = JsonContent.Create(body) };
        if (token != null) request.Headers.Authorization = new("Bearer", token);
        using var response = await http.SendAsync(request, cancel);
        // Only LANdash's explicit revocation response invalidates a saved pairing.
        if (profileEndpoint != null && response.StatusCode == HttpStatusCode.Unauthorized &&
            (await response.Content.ReadFromJsonAsync<ApiError>(cancel))?.Error == "Profil nicht mehr verbunden.")
            throw new ProfileDisconnectedException();
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(cancel) ?? throw Invalid();
    }

    static IOException Invalid() => new("Ungültige Antwort von LANdash.");
    static bool ValidToken(string? token) => Regex.IsMatch(token ?? "", @"\A[a-f0-9]{64}\z");

    static Account ReadAccount(Reply reply, string? token = null)
    {
        var player = reply.Profile;
        token ??= reply.ProfileToken;
        if (player == null || !Regex.IsMatch(player.ProfileId ?? "", @"\A[a-f0-9]{32}\z") ||
            string.IsNullOrWhiteSpace(player.Nickname) || player.Nickname.Length > 64 ||
            player.Nickname.Any(char.IsControl) || !ValidToken(token)) throw Invalid();
        var fullName = player.RealName?.Trim();
        if (string.IsNullOrEmpty(fullName) || fullName.Length > 128 || fullName.Any(char.IsControl)) fullName = null;
        return new(player with { RealName = fullName }, token!, true);
    }

    public async Task<string> Ticket(Account account, string fingerprint, CancellationToken cancel)
    {
        if (!account.Independent || !ValidToken(account.ProfileToken) ||
            !Regex.IsMatch(fingerprint, @"\A[A-F0-9]{64}\z")) throw Invalid();
        var result = await Post<Grant>(new { action = "serverTicket", fingerprint }, account.ProfileToken, cancel, Endpoint);
        return ValidToken(result.Ticket) ? result.Ticket : throw Invalid();
    }

    public async Task<Account> Refresh(Account account, CancellationToken cancel)
    {
        return await Profile(account.ProfileToken, account.Independent, cancel);
    }

    public async Task<Account> Profile(string token, bool independent, CancellationToken cancel)
    {
        if (!ValidToken(token)) throw Invalid();
        // Old LANlib versions used the LANcade slot. Only read an existing profile there.
        var endpoint = independent ? Endpoint : LegacyProfileEndpoint;
        var reply = await Post<Reply>(new { action = "profile" }, token, cancel, endpoint);
        return ReadAccount(reply, token) with { Independent = independent };
    }
}
