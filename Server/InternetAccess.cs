using LANlib;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;

sealed partial class ExternalGateway
{
    sealed record Access(Guid Id, string Profile, string Name, string Digest, bool Approved, DateTimeOffset Created);
    record Decision(Guid Id, bool Approve);
    readonly object gate = new();
    readonly string accessPath = Path.Combine(data, "internet-access.json");
    readonly Dictionary<Guid, CancellationTokenSource> connected = [];
    readonly Dictionary<Guid, Queue<RtcSignal>> inboxes = [];
    readonly FixedWindowRateLimiter logins = new(new FixedWindowRateLimiterOptions
        { PermitLimit = 12, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
    Access[]? saved;

    Access[] Accounts
    {
        get
        {
            saved ??= File.Exists(accessPath) ? Package.Read<Access[]>(accessPath) : [];
            var cutoff = DateTimeOffset.UtcNow.AddDays(-1);
            if (saved.Any(a => !a.Approved && a.Created <= cutoff))
                saved = saved.Where(a => a.Approved || a.Created > cutoff).ToArray();
            return saved;
        }
    }
    void Save(Access[] next)
    {
        Package.Write(accessPath, next);
        saved = next;
    }

    object Devices()
    {
        lock (gate) return Accounts.Select(a => new { a.Id, a.Name, a.Approved, a.Created }).ToArray();
    }

    void Disconnect(Guid id)
    {
        if (connected.Remove(id, out var session)) session.Cancel();
        hub.Disconnect(id);
        inboxes.Remove(id);
    }

    void DisconnectAll()
    {
        lock (gate)
        {
            foreach (var id in connected.Keys.ToArray()) Disconnect(id);
            inboxes.Clear();
        }
    }

    void MapAccess(RouteGroupBuilder admin)
    {
        admin.MapPost("/internet/decision", IResult (Decision request) =>
        {
            lock (gate)
            {
                var account = Accounts.FirstOrDefault(a => a.Id == request.Id);
                if (account == null) return Results.NotFound();
                if (request.Approve)
                    Save(Accounts.Select(a => a.Id == request.Id ? a with { Approved = true } : a).ToArray());
                else
                {
                    Save(Accounts.Where(a => a.Id != request.Id).ToArray());
                    Disconnect(account.Id);
                }
                catalog.Log("Internetzugriff", account.Name + (request.Approve ? " freigeschaltet" : " entfernt"));
                return Results.Ok();
            }
        });
    }

    static string Digest(string token) => Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(token)));
    static Access Session(HttpContext ctx) => (Access)ctx.Items[typeof(Access)]!;

    async Task Authorize(HttpContext ctx, RequestDelegate next)
    {
        ctx.Response.Headers.CacheControl = "no-store";
        if (!enabled) { ctx.Response.StatusCode = 403; return; }
        if (ctx.Request.Path == "/account-login" && HttpMethods.IsPost(ctx.Request.Method))
        {
            using var lease = logins.AttemptAcquire();
            if (!lease.IsAcquired) { ctx.Response.StatusCode = 429; return; }
            await next(ctx);
            return;
        }
        string header = ctx.Request.Headers.Authorization.ToString();
        if (header.Length != 71 || !header.StartsWith("Bearer ", StringComparison.Ordinal))
        { ctx.Response.StatusCode = 401; return; }
        CancellationToken revoke;
        lock (gate)
        {
            var hash = Digest(header[7..]);
            var account = Accounts.FirstOrDefault(a => a.Digest == hash);
            if (!enabled || account == null) { ctx.Response.StatusCode = 401; return; }
            if (!account.Approved) { ctx.Response.StatusCode = 403; return; }
            if (!connected.TryGetValue(account.Id, out var source))
                connected[account.Id] = source = new CancellationTokenSource();
            revoke = source.Token;
            ctx.Items[typeof(Access)] = account;
        }
        using var cancel = ctx.Request.Path == "/disconnect" ? default : revoke.Register(ctx.Abort);
        Interlocked.Increment(ref hub.Transfers);
        try { await next(ctx); }
        finally { Interlocked.Decrement(ref hub.Transfers); }
    }

    void MapClients(WebApplication app)
    {
        MapLogin(app);
        app.MapGet("/access", () => Results.Ok());
        app.MapPost("/presence", IResult (HttpContext ctx, Presence info) =>
        {
            var account = Session(ctx);
            lock (gate)
            {
                if (!enabled || !connected.ContainsKey(account.Id)) return Results.Unauthorized();
                if (info.Active?.Length > 256 || info.Status?.Length > 256 ||
                    info.Offers?.Length > 4096 || info.Up < 0 || info.Down < 0) return Results.BadRequest();
                // Never use addresses, listening ports or IDs supplied by an Internet client for routing.
                return hub.Register(info with { Id = account.Id, Name = account.Name, Port = 0, Pin = "",
                    Computer = null, RealName = null }, ctx.Connection.RemoteIpAddress, true);
            }
        });
        app.MapPost("/signal", IResult (HttpContext ctx, RtcSignal signal) =>
        {
            var from = Session(ctx).Id;
            lock (gate)
            {
                if (signal.Data is not { Length: > 0 and <= 16384 } || !hub.CanSignal(from, signal.Peer))
                    return Results.StatusCode(403);
                if (!inboxes.TryGetValue(signal.Peer, out var q)) inboxes[signal.Peer] = q = new();
                if (q.Count >= 128) return Results.StatusCode(429);
                q.Enqueue(signal with { Peer = from });
                return Results.Ok();
            }
        });
        app.MapGet("/signal", IResult (HttpContext ctx) =>
        {
            var to = Session(ctx).Id;
            lock (gate)
            {
                if (!inboxes.Remove(to, out var queue)) return Results.Json(Array.Empty<RtcSignal>());
                return Results.Json(queue.Where(m => hub.CanSignal(m.Peer, to)).ToArray());
            }
        });
        app.MapPost("/disconnect", IResult (HttpContext ctx) =>
        {
            lock (gate)
            {
                var id = Session(ctx).Id;
                Save(Accounts.Where(a => a.Id != id).ToArray());
                Disconnect(id);
            }
            return Results.Ok();
        });
    }
}
