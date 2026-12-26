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
    record Challenge(string VerificationUrl, string UserCode, string DeviceToken, int ExpiresIn, int Interval);
    record Reply(string? Status, PlayerProfile? Profile, string? ProfileToken);
    record ApiError(string? Error);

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

    public async Task<Account> Pair(string code, CancellationToken cancel)
    {
        if (!Regex.IsMatch(code, @"\A[0-9]{6}\z")) throw new IOException("Bitte sechs Ziffern eingeben.");
        return ReadAccount(await Post<Reply>(new { action = "pair", code }, null, cancel));
    }

    public async Task<Account> Refresh(Account account, CancellationToken cancel)
    {
        var token = account.ProfileToken;
        if (!ValidToken(token)) throw Invalid();
        // Old LANlib versions used the LANcade slot. Only read an existing profile there.
        var endpoint = account.Independent ? Endpoint : LegacyProfileEndpoint;
        var reply = await Post<Reply>(new { action = "profile" }, token, cancel, endpoint);
        return ReadAccount(reply, token) with { Independent = account.Independent };
    }

    public async Task<Account> Login(Action<string, string> showChallenge, CancellationToken cancel)
    {
        var login = await Post<Challenge>(new { action = "loginStart" }, null, cancel);
        if (!Regex.IsMatch(login.VerificationUrl ?? "", @"\Ahttps://landash\.dg-media\.com/\?login#lanlib=[a-f0-9]{32}\z") ||
            !Regex.IsMatch(login.UserCode ?? "", @"\A[A-F0-9]{8}\z") || !ValidToken(login.DeviceToken) ||
            login.ExpiresIn != 300 || login.Interval != 3) throw Invalid();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(TimeSpan.FromSeconds(login.ExpiresIn));
        cancel.ThrowIfCancellationRequested();
        showChallenge(login.VerificationUrl!, login.UserCode!);
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(login.Interval), deadline.Token);
                var answer = await Post<Reply>(new { action = "loginPoll" }, login.DeviceToken, deadline.Token);
                deadline.Token.ThrowIfCancellationRequested();
                if (answer.Status == "pending") continue;
                if (answer.Status != "approved") throw Invalid();
                return ReadAccount(answer);
            }
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            throw new IOException("Anmeldung abgelaufen. Bitte erneut starten.");
        }
    }
}
