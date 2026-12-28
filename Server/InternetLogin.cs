using LANlib;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

sealed partial class ExternalGateway
{
    const string Landash = "https://landash.dg-media.com/?api&lanlib=1";
    record PairCode(string Code);

    void MapPairing(WebApplication app)
    {
        app.MapPost("/pair", async Task<IResult> (PairCode input, HttpContext ctx) =>
        {
            if (input.Code is not { Length: 6 } || !input.Code.All(char.IsAsciiDigit)) return Results.BadRequest();
            try
            {
                using var http = new HttpClient(dashboard?.Invoke() ?? new HttpClientHandler
                    { AllowAutoRedirect = false, UseCookies = false })
                    { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 32768 };
                using var response = await http.PostAsJsonAsync(Landash, new { action = "pair", code = input.Code }, ctx.RequestAborted);
                if (!response.IsSuccessStatusCode) return Results.Unauthorized();
                var result = await response.Content.ReadFromJsonAsync<JsonElement>(ctx.RequestAborted);
                var profile = result.GetProperty("profile");
                var name = profile.GetProperty("nickname").GetString();
                var account = profile.GetProperty("profileId").GetString();
                var profileToken = result.GetProperty("profileToken").GetString();
                if (string.IsNullOrWhiteSpace(name) || name.Length > 64 || name.Any(char.IsControl) ||
                    !Regex.IsMatch(account ?? "", @"\A[a-f0-9]{32}\z") ||
                    !Regex.IsMatch(profileToken ?? "", @"\A[a-f0-9]{64}\z")) return Results.Unauthorized();
                string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                var device = new Access(Guid.NewGuid(), account!, name, Digest(token), false, DateTimeOffset.UtcNow);
                lock (gate)
                {
                    if (!enabled) return Results.StatusCode(403);
                    var current = Accounts.ToList();
                    if (current.Count >= 512) return Results.StatusCode(429);
                    current.Add(device);
                    Save(current.ToArray());
                    catalog.Log("Internetzugriff", "Neue LANdash-Anfrage · " + name);
                }
                // The LANdash credential only travels back to the pairing client. It is not stored here.
                return Results.Json(new { profile, profileToken, token, device.Id });
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException or KeyNotFoundException or InvalidOperationException)
            { return Results.StatusCode(503); }
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(2048));
    }
}
