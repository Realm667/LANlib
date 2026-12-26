using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LANlib;

sealed class DashboardChecks : HttpMessageHandler
{
    static readonly string Device = new('d', 64), Token = new('c', 64);
    static readonly string Url = "https://landash.dg-media.com/?login#lanlib=" + new string('a', 32);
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
            (action == "pair" && doc.RootElement.GetProperty("code").GetString() != "012345"))
            throw new Exception("Abweichende LANdash-Anfrage");
        return response as HttpResponseMessage ?? new(HttpStatusCode.OK) { Content = JsonContent.Create(response) };
    }

    public static async Task Run()
    {
        using var handler = new DashboardChecks();
        using var http = new HttpClient(handler);
        var api = new DashboardApi(http);
        var profile = new PlayerProfile(new string('e', 32), "Test", null, null, false, "Testperson LANlib");
        var start = new { verificationUrl = Url, userCode = "5CD3B0E8", deviceToken = Device, expiresIn = 300, interval = 3 };
        var ok = new { status = "approved", profile, profileToken = Token };
        foreach (var address in new[] { Url + "&invalid", Url.Replace("landash.", "other."), Url.Replace("https://", "http://") })
        {
            handler.answers.Enqueue(("loginStart", null, start with { verificationUrl = address }));
            try
            {
                await api.Login((_, _) => throw new Exception("Ungültige Adresse angezeigt"), default);
                throw new Exception("Ungültige Anmeldeadresse angenommen");
            }
            catch (IOException) { Console.WriteLine("OK  Abweichende Anmeldeadresse abgewiesen"); }
        }
        handler.answers.Enqueue(("loginStart", null, start));
        using var cancel = new CancellationTokenSource();
        try
        {
            await api.Login((_, _) => cancel.Cancel(), cancel.Token);
            throw new Exception("Abbruch ignoriert");
        }
        catch (OperationCanceledException) { Console.WriteLine("OK  Abbruch ohne weitere Abfrage"); }
        handler.answers.Enqueue(("loginStart", null, start));
        handler.answers.Enqueue(("loginPoll", Device, new { status = "pending" }));
        handler.answers.Enqueue(("loginPoll", Device, ok));
        handler.answers.Enqueue(("pair", null, new { profile = profile with { RealName = null }, profileToken = Token }));
        handler.answers.Enqueue(("profile", Token, new { profile }));
        bool shown = false;
        handler.answers.Enqueue(("legacy", Token, new { profile }));
        var expected = new Account(profile, Token, true);
        var old = new Account(profile, Token);
        if (await api.Login((url, code) => shown = url == Url && code == start.userCode, default) != expected ||
            !shown || (await api.Pair("012345", default)).Profile.RealName != null || await api.Refresh(expected, default) != expected ||
            await api.Refresh(old, default) != old ||
            handler.answers.Count != 0) throw new Exception("LANdash-Profil");
        Console.WriteLine("OK  Vergleichscode, Freigabe, Kopplung und Profilaktualisierung");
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
