using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;

namespace LANlib;

public record Connection(string Address, string Fingerprint, [property: System.Text.Json.Serialization.JsonIgnore] string? InternetToken = null)
{
    public static Uri Endpoint(string input)
    {
        string host = input.Trim();
        if (!host.Contains("://")) host = "https://" + host;
        var uri = new Uri(host);
        if (uri.Scheme != "https" || uri.UserInfo != "" || uri.AbsolutePath != "/" || uri.Query != "" || uri.Fragment != "")
            throw new ArgumentException("Rechnername oder IP-Adresse angeben.");
        return uri.IsDefaultPort && !host.TrimEnd('/').EndsWith(":443", StringComparison.Ordinal)
            ? new UriBuilder(uri) { Port = 8743 }.Uri : uri;
    }

    internal static string Canonical(Uri uri) => uri.IsDefaultPort ? $"https://{uri.Host}:443/" : uri.AbsoluteUri;

    public HttpClient Open(Action<string>? probe = null)
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            ServerCertificateCustomValidationCallback = (_, cert, _, _) =>
            {
                if (cert == null || DateTime.Now > cert.NotAfter || DateTime.Now < cert.NotBefore) return false;
                string hash = cert.GetCertHashString(HashAlgorithmName.SHA256);
                probe?.Invoke(hash);
                return Fingerprint == hash;
            }
        };
        var client = new HttpClient(handler) { BaseAddress = Endpoint(Address), Timeout = TimeSpan.FromSeconds(12) };
        if (InternetToken != null) client.DefaultRequestHeaders.Authorization = new("Bearer", InternetToken);
        return client;
    }

    public static async Task<Connection> Discover(string address, CancellationToken token = default)
    {
        string? found = null;
        var server = new Connection(Canonical(Endpoint(address)), "");
        using var client = server.Open(value => found = value);
        try { using var response = await client.GetAsync("status", token); }
        catch (HttpRequestException) when (found != null) { return server with { Fingerprint = found }; }
        throw new IOException("Kein gültiges Serverzertifikat.");
    }

    public async Task<Release[]> Catalog(Action<string?>? revision = null, CancellationToken token = default)
        => (await Listing(revision, token)).Games;

    public async Task<CatalogListing> Listing(Action<string?>? revision = null, CancellationToken token = default)
    {
        using var client = Open();
        client.DefaultRequestHeaders.Add("X-LANlib-Visibility","1");
        using var response = await client.GetAsync("games", token);
        response.EnsureSuccessStatusCode();
        var result = response.Headers.Contains("X-LANlib-Visibility")
            ? await response.Content.ReadFromJsonAsync<CatalogListing>(Package.Json, token)
            : new CatalogListing(await response.Content.ReadFromJsonAsync<Release[]>(Package.Json, token)
                ?? throw new InvalidDataException("Leerer Server antwortet."), []);
        if (result?.Games == null || result.Hidden == null || result.Ratings == null ||
            result.Ratings.Values.Any(votes => votes == null || votes.Any(PlayerRating.Invalid)))
            throw new InvalidDataException("Ungültiger Katalog.");
        foreach (var item in result.Games) Validate(item);
        revision?.Invoke(response.Headers.TryGetValues("X-LANlib-Catalog", out var values) ? values.FirstOrDefault() : null);
        return result;
    }

    public static void Validate(Release item)
    {
        item.Game.Validate();
        if (item.Blocks is { } blocks && (blocks.LongLength != (item.Bytes - 1) / Release.BlockSize + 1 ||
            blocks.Any(hash => hash.Length != 64 || !hash.All(char.IsAsciiHexDigit))))
            throw new InvalidDataException("Ungültige Blockliste.");
        if (item.Hash.Length != 64 || !item.Hash.All(char.IsAsciiHexDigit) ||
            item.Bytes <= 0 || item.Expanded < 0) throw new InvalidDataException("Ungültige Paketdaten.");
    }

    public async Task Download(Release item, string file, Action<long> progress, CancellationToken token)
    {
        Validate(item);
        using var client = Open();
        using var request = new HttpRequestMessage(HttpMethod.Get, "packages/" + item.Hash);
        long offset = File.Exists(file) ? new FileInfo(file).Length : 0;
        if (offset == item.Bytes) return;
        if (offset > 0 && offset < item.Bytes) request.Headers.Range = new RangeHeaderValue(offset, null);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        if (response.StatusCode == HttpStatusCode.OK) offset = 0;
        else if (response.StatusCode != HttpStatusCode.PartialContent || response.Content.Headers.ContentRange?.From != offset)
            throw new IOException("Ungültige Downloadposition.");
        if (response.Content.Headers.ContentLength != item.Bytes - offset) throw new IOException("Paketgröße hat sich geändert.");
        await using var target = new FileStream(file, offset == 0 ? FileMode.Create : FileMode.Append, FileAccess.Write,
            FileShare.None, 131072, true);
        await using var source = await response.Content.ReadAsStreamAsync(token);
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
        byte[] buffer = new byte[131072];
        progress(offset);
        while (true)
        {
            idle.CancelAfter(TimeSpan.FromSeconds(45));
            int bytes = await source.ReadAsync(buffer, idle.Token);
            if (bytes == 0) break;
            await target.WriteAsync(buffer.AsMemory(0, bytes), token);
            progress(target.Position);
        }
        if (target.Position != item.Bytes) throw new IOException("Download unterbrochen.");
    }
}
