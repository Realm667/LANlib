using LANlib;
using System.Net;
using System.Security.Cryptography.X509Certificates;

sealed partial class ExternalGateway(string data, Catalog catalog, NetworkHub hub,
    X509Certificate2 certificate, bool localOnly, Func<HttpMessageHandler>? dashboard = null) : IHostedService
{
    const int InternetPort = 8745;
    readonly SemaphoreSlim transition = new(1, 1);
    readonly string config = Path.Combine(data, "internet.json");
    readonly object linkLock = new();
    readonly string linkPath = Path.Combine(data, "internet-link.json");
    volatile string? publicLink;
    public string? PublicLink => publicLink;
    record LinkSetting(string Host, int Port);
    WebApplication? listener;
    volatile bool enabled;
    public bool Enabled => enabled;
    record Switch(bool Enabled);

    public async Task StartAsync(CancellationToken token)
    {
        try
        {
            if (File.Exists(linkPath))
            {
                var saved = Package.Read<LinkSetting>(linkPath);
                publicLink = ServerAddresses.PublicLink(saved.Host, saved.Port);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            catalog.Log("Fehler", "Externer Link konnte nicht geladen werden.");
        }
        try
        {
            if (File.Exists(config) && Package.Read<Switch>(config).Enabled)
                await Change(true, false);
        }
        catch (Exception ex)
        {
            catalog.Log("Fehler", "Internetzugriff bleibt aus · " + ex.GetBaseException().Message);
        }
    }

    public Task StopAsync(CancellationToken token) => Change(false, false);

    public void MapAdmin(RouteGroupBuilder admin)
    {
        admin.MapPost("/internet", async Task<IResult> (Switch setting) =>
        {
            try
            {
                await Change(setting.Enabled, true);
                return Results.Ok();
            }
            catch (Exception ex)
            {
                catalog.Log("Fehler", "Internetzugriff · " + ex.GetBaseException().Message);
                return Results.Text("Einstellung konnte nicht gespeichert werden. Port 8745 und Serverrechte prüfen.", statusCode: 409);
            }
        });
        admin.MapGet("/internet", () => Results.Json(new
        {
            enabled, port = listener == null ? InternetPort : new Uri(listener.Urls.Single()).Port,
            pin = certificate.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256), devices = Devices()
        }));
        // A public NAT mapping is independent of the local listener and never opens a port.
        admin.MapPost("/internet/link", IResult (LinkSetting setting) =>
        {
            var url = ServerAddresses.PublicLink(setting.Host, setting.Port);
            if (url == null)
                return Results.Text("Bitte nur den Hostnamen oder die IP und einen Port von 1 bis 65535 eingeben.", statusCode: 400);
            try
            {
                lock (linkLock)
                {
                    Package.Write(linkPath, new LinkSetting(new Uri(url).Host, setting.Port));
                    publicLink = url;
                }
                return Results.Json(new { url });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Results.Text("Externer Link konnte nicht gespeichert werden. Serverrechte prüfen.", statusCode: 409);
            }
        });
        MapAccess(admin);
    }

    async Task Change(bool desired, bool persist)
    {
        await transition.WaitAsync();
        try
        {
            if (!desired)
            {
                enabled = false;
                DisconnectAll();
                try { if (persist) Package.Write(config, new Switch(false)); }
                finally
                {
                    if (listener is {} previous)
                    {
                        listener = null;
                        try { await previous.StopAsync(TimeSpan.FromSeconds(2)); }
                        finally { await previous.DisposeAsync(); }
                        catalog.Log("Server", "Internetzugriff ausgeschaltet");
                    }
                }
                return;
            }
            if (enabled) return;
            lock (gate) _ = Accounts;
            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
                { Args = [], ContentRootPath = AppContext.BaseDirectory });
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(options =>
            {
                options.AddServerHeader = false;
                options.Limits.MaxConcurrentConnections = 256;
                options.Limits.MaxRequestBodySize = 1024 * 1024;
                if (localOnly) options.Listen(IPAddress.Loopback, 0, endpoint => endpoint.UseHttps(certificate));
                else options.ListenAnyIP(InternetPort, endpoint => endpoint.UseHttps(certificate));
            });
            var app = builder.Build();
            try
            {
                // This host has no web interface, administration, discovery or maintenance routes.
                app.Use(Authorize);
                MapClients(app);
                ClientDistribution.Map(app);
                Hosting.MapLibrary(app, catalog, hub);
                await app.StartAsync();
                if (persist) Package.Write(config, new Switch(true));
                listener = app;
                enabled = true;
                catalog.Log("Server", "Internetzugriff eingeschaltet");
            }
            catch
            {
                await app.DisposeAsync();
                throw;
            }
        }
        finally { transition.Release(); }
    }
}
