using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.RateLimiting;

sealed class WebAdmin(Func<HttpMessageHandler>? handler = null, string? windowKey = null)
{
    public const string WindowHeader = "X-LANlib-Window";
    public bool IsWindow(HttpContext ctx) => windowKey != null &&
        ctx.Connection.RemoteIpAddress is { } address && IPAddress.IsLoopback(address) &&
        ctx.Request.Headers[WindowHeader] == windowKey;

    const string Cookie = "__Host-LANlib";
    const string Dashboard = "https://landash.dg-media.com/?api&admin";
    readonly ConcurrentDictionary<string, DateTimeOffset> sessions = new();

    public static void Configure(IServiceCollection services) => services.AddRateLimiter(options =>
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.AddPolicy("login", ctx => RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "local", _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 6, Window = TimeSpan.FromMinutes(1)
            }));
    });

    public RouteGroupBuilder Map(WebApplication app)
    {
        app.UseRateLimiter();
        app.Use(async (ctx, next) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            ctx.Response.Headers.XContentTypeOptions = "nosniff";
            ctx.Response.Headers.ContentSecurityPolicy = "default-src 'self'; img-src 'self' blob:; style-src 'unsafe-inline'; script-src 'unsafe-inline'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
            await next();
        });
        app.MapGet("/login", () => Results.Stream(
            typeof(WebAdmin).Assembly.GetManifestResourceStream("LANlib.Server.Login.html")!, "text/html; charset=utf-8"));
        app.MapPost("/login", Login).RequireRateLimiting("login")
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(8192));
        var admin = app.MapGroup("");
        admin.AddEndpointFilter((context, next) =>
        {
            var request = context.HttpContext.Request;
            var id = request.Cookies[Cookie];
            if (!IsWindow(context.HttpContext) && (id == null || !sessions.TryGetValue(id, out var end) || end <= DateTimeOffset.UtcNow))
                return ValueTask.FromResult<object?>(request.Path == "/" ? Results.Redirect("/login") : Results.Unauthorized());
            if (!HttpMethods.IsGet(request.Method) && request.Headers["X-LANlib"] != "1")
                return ValueTask.FromResult<object?>(Results.StatusCode(403));
            return next(context);
        });
        admin.MapPost("/logout", (HttpContext ctx) =>
        {
            sessions.TryRemove(ctx.Request.Cookies[Cookie]!, out _);
            ctx.Response.Cookies.Delete(Cookie, Options());
            return Results.NoContent();
        });
        return admin;
    }

    static CookieOptions Options() => new() { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/" };
    record Credentials(string Login, string Password);

    async Task<IResult> Login(Credentials credentials, HttpContext ctx)
    {
        if (ctx.Request.Headers["X-LANlib"] != "1") return Results.StatusCode(403);
        if (string.IsNullOrWhiteSpace(credentials.Login) || credentials.Login.Length > 190 ||
            string.IsNullOrEmpty(credentials.Password) || credentials.Password.Length > 1024) return Results.Unauthorized();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            if (!await Verify(credentials, timeout.Token)) return Results.Unauthorized();
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException)
        {
            return Results.StatusCode(503);
        }
        var now = DateTimeOffset.UtcNow;
        foreach (var pair in sessions)
            if (pair.Value <= now) sessions.TryRemove(pair.Key, out _);
        if (ctx.Request.Cookies[Cookie] is { } previous) sessions.TryRemove(previous, out _);
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        sessions[id] = now.AddHours(4);
        ctx.Response.Cookies.Append(Cookie, id, Options());
        return Results.NoContent();
    }

    async Task<bool> Verify(Credentials credentials, CancellationToken token)
    {
        // A private cookie jar per login keeps LANdash sessions isolated between users.
        using var http = new HttpClient(handler?.Invoke() ?? new HttpClientHandler { AllowAutoRedirect = false })
            { MaxResponseContentBufferSize = 8 * 1024 * 1024 };
        var start = await http.GetFromJsonAsync<JsonElement>(Dashboard, token);
        if (!start.TryGetProperty("csrf", out var csrf) || string.IsNullOrEmpty(csrf.GetString())) throw new JsonException();
        using var request = new HttpRequestMessage(HttpMethod.Post, Dashboard)
        {
            Content = JsonContent.Create(new { action = "login", login = credentials.Login.Trim(), password = credentials.Password })
        };
        request.Headers.Add("X-CSRF", csrf.GetString());
        await request.Content.LoadIntoBufferAsync(token);
        using var response = await http.SendAsync(request, token);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.BadRequest) return false;
        response.EnsureSuccessStatusCode();
        var reply = await response.Content.ReadFromJsonAsync<JsonElement>(token);
        // From outside the event LAN the admin login returns only signedIn. Fetch the role with the new session.
        if (reply.TryGetProperty("signedIn", out var signedIn) && signedIn.ValueKind == JsonValueKind.True)
            reply = await http.GetFromJsonAsync<JsonElement>(Dashboard, token);
        return reply.TryGetProperty("me", out var me) && me.ValueKind == JsonValueKind.Object &&
            me.TryGetProperty("admin", out var role) && role.GetRawText() is "true" or "1" or "\"1\"";
    }
}
