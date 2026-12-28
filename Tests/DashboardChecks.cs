using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LANlib;

sealed class DashboardChecks : HttpMessageHandler
{
    static readonly string Ticket = new('d', 64), Token = new('c', 64);
    readonly Queue<(string Action, string? Bearer, object Response)> answers = new();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        var (action, bearer, response) = answers.Dequeue();
        using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancel));
        var client = action == "legacy" ? "lancade" : "lanlib";
        if (action == "legacy") action = "profile";
        if (request.RequestUri?.AbsoluteUri != $"https://landash.dg-media.com/?api&{client}=1" ||
            request.Method != HttpMethod.Post || doc.RootElement.GetProperty("action").GetString() != action ||
            request.Headers.Authorization?.ToString() != (bearer == null ? null : "Bearer " + bearer) ||
            (action == "serverTicket" && doc.RootElement.GetProperty("fingerprint").GetString() != new string('A',64)))
            throw new Exception("Abweichende LANdash-Anfrage");
        return response as HttpResponseMessage ?? new(HttpStatusCode.OK) { Content = JsonContent.Create(response) };
    }

    public static async Task Run()
    {
        using var handler = new DashboardChecks();
        using var http = new HttpClient(handler);
        var api = new DashboardApi(http);
        var profile = new PlayerProfile(new string('e', 32), "Test", null, null, false, "Testperson LANlib");
        var expected = new Account(profile, Token, true);
        var old = new Account(profile, Token);
        handler.answers.Enqueue(("profile", Token, new { profile }));
        handler.answers.Enqueue(("legacy", Token, new { profile }));
        if (await api.Profile(Token, true, default) != expected || await api.Refresh(old, default) != old)
            throw new Exception("LANdash-Profil");
        Console.WriteLine("OK  Direktanmeldung und vorhandenes Altprofil");
        handler.answers.Enqueue(("serverTicket", Token, new { ticket=Ticket }));
        if (await api.Ticket(expected,new string('A',64),default)!=Ticket) throw new Exception("Serverfreigabe");
        Console.WriteLine("OK  Serverfreigabe nur für den gewählten Fingerabdruck");
        foreach(var value in new[]{"", "123456", new string('G',64)})
        {
            handler.answers.Enqueue(("serverTicket", Token, new { ticket=value }));
            try { await api.Ticket(expected,new string('A',64),default); throw new Exception("Ungültige Freigabe"); }
            catch(IOException) { Console.WriteLine("OK  Ungültige Freigabe abgewiesen"); }
        }
        try { await api.Ticket(old,new string('A',64),default); throw new Exception("Falsches Konto"); }
        catch(IOException) { Console.WriteLine("OK  LANcade-Zugang bleibt getrennt"); }
        foreach (var status in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.Gone })
        {
            handler.answers.Enqueue(("profile", Token, new HttpResponseMessage(status)
                { Content = JsonContent.Create(new { error = "Vorübergehend nicht verfügbar" }) }));
            try { await api.Refresh(expected, default); throw new Exception("Fehler ignoriert"); }
            catch (HttpRequestException ex) when (ex.StatusCode == status) { }
        }
        handler.answers.Enqueue(("profile", Token, new { profile = profile with { Nickname = "Neu" } }));
        var updated = await api.Refresh(expected, default);
        if (updated != expected with { Profile = profile with { Nickname = "Neu" } }) throw new Exception("Kopplung verloren");
        handler.answers.Enqueue(("profile", Token, new HttpResponseMessage(HttpStatusCode.Unauthorized)
            { Content = JsonContent.Create(new { error = "Profil nicht mehr verbunden." }) }));
        try { await api.Refresh(updated, default); throw new Exception("Widerruf ignoriert"); }
        catch (ProfileDisconnectedException) { Console.WriteLine("OK  Dauerhafte Kopplung, erneuter Abruf und Widerruf"); }
    }
}
