using LANlib;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.RateLimiting;

partial class Catalog
{
    // Private LANdash keys never leave the server. Store one vote per account and game, across package versions.
    readonly string ratingPath = Path.Combine(data, "ratings.json");
    volatile Dictionary<string, Dictionary<string, PlayerRating>> ratings = [];
    bool ratingsReadable = true;

    internal void LoadRatings()
    {
        if (!File.Exists(ratingPath)) return;
        try
        {
            var stored = Package.Read<Dictionary<string, Dictionary<string, PlayerRating>>>(ratingPath);
            if (stored.Values.Any(group => group == null || group.Values.Any(PlayerRating.Invalid)))
                throw new InvalidDataException();
            ratings = stored;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            ratingsReadable = false;
            Log("Fehler", "Bewertungen nicht lesbar. Bitte ratings.json prüfen.");
        }
    }

    static PlayerRating[] PublicVotes(Dictionary<string, PlayerRating> votes) =>
        votes.Values.OrderBy(v => v.Nickname, StringComparer.CurrentCultureIgnoreCase).ToArray();

    internal PlayerRating[] AdminRatings(string id) =>
        ratings.TryGetValue(id, out var votes) ? PublicVotes(votes) : [];

    Dictionary<string, PlayerRating[]> RatingsFor(Release[] games)
    {
        var snapshot = ratings;
        return games.Where(g => snapshot.ContainsKey(g.Game.Id))
            .ToDictionary(g => g.Game.Id, g => PublicVotes(snapshot[g.Game.Id]));
    }

    internal bool Rateable(string id) => Ready && Visible(id) && !id.StartsWith("runtime-", StringComparison.Ordinal)
        && Files.Values.Any(e => e.Info.Game.Id == id);

    internal IResult Rate(string id, string voter, string name, int stars)
    {
        lock (catalogLock)
        {
            if (!Rateable(id)) return Results.NotFound();
            if (!ratingsReadable) return Results.StatusCode(503);
            var next = new Dictionary<string, Dictionary<string, PlayerRating>>(ratings);
            var votes = next.TryGetValue(id, out var previous) ? new Dictionary<string, PlayerRating>(previous) : [];
            if (stars == 0) votes.Remove(voter);
            else votes[voter] = new(name, stars);
            if (votes.Count == 0) next.Remove(id);
            else next[id] = votes;
            try { Package.Write(ratingPath, next); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Results.StatusCode(503); }
            ratings = next;
            Revision = Guid.NewGuid().ToString("N");
            return Results.Json(PublicVotes(votes), Package.Json);
        }
    }
}

sealed partial class ExternalGateway
{
    sealed record Voter(string ProfileId, string Nickname, string RatingId);
    sealed record RatingIdentity(Voter? Profile);

    internal void MapRatings(WebApplication app, bool external)
    {
        var limiter = new FixedWindowRateLimiter(new()
            { PermitLimit = 120, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
        app.Lifetime.ApplicationStopped.Register(limiter.Dispose);
        app.MapPost("/ratings/{id}", async Task<IResult> (string id, RatingVote vote, HttpContext ctx) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            if (!catalog.Rateable(id)) return Results.NotFound();
            if (vote.Stars is < 0 or > 5) return Results.BadRequest();
            if (vote.Ticket is not { Length: 64 } || !vote.Ticket.All(char.IsAsciiHexDigitLower)) return Results.Unauthorized();
            using var lease = limiter.AttemptAcquire();
            if (!lease.IsAcquired) return Results.StatusCode(429);
            try
            {
                using var http = new HttpClient(dashboard?.Invoke() ?? new HttpClientHandler
                    { AllowAutoRedirect = false, UseCookies = false })
                    { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 32768 };
                http.DefaultRequestHeaders.Authorization = new("Bearer", vote.Ticket);
                string fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);
                using var response = await http.PostAsJsonAsync(Landash, new { action = "redeemRating", fingerprint }, ctx.RequestAborted);
                if (!response.IsSuccessStatusCode)
                    return (int)response.StatusCode is 401 or 403 ? Results.Unauthorized() : Results.StatusCode(503);
                var account = (await response.Content.ReadFromJsonAsync<RatingIdentity>(ctx.RequestAborted))?.Profile;
                if (account?.RatingId is not { Length: 32 } || !account.RatingId.All(char.IsAsciiHexDigitLower) ||
                    account.ProfileId is not { Length: 32 } || !account.ProfileId.All(char.IsAsciiHexDigitLower) ||
                    string.IsNullOrWhiteSpace(account.Nickname) || account.Nickname.Length > 64 ||
                    account.Nickname.Any(char.IsControl) || external && account.ProfileId != Session(ctx).Profile)
                    return Results.Unauthorized();
                ctx.RequestAborted.ThrowIfCancellationRequested();
                return catalog.Rate(id, account.RatingId, account.Nickname, vote.Stars);
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
            { return Results.StatusCode(503); }
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(2048));
    }
}
