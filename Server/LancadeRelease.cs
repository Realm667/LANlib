using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

using LANlib;

// A single fixed upstream. No administrator-supplied URLs or launch commands.
internal record LancadeRelease(Version Version, long Size, string Digest, DateTimeOffset Published, bool WindowsAsset)
{
    internal const string Repository = "Bibedibabedibuh/LANcade";
    internal const string Website = "https://github.com/" + Repository;
    internal const string Latest = "https://api.github.com/repos/" + Repository + "/releases/latest";
    internal string Download => $"{Website}/releases/download/desktop-{Version}/{(WindowsAsset ? "Windows-" : "")}LANcade-{Version}-Desktop.zip";

    record Asset(string Name, long Size, string State, string? Digest);
    record ReleaseData([property: JsonPropertyName("tag_name")] string Tag, bool Draft, bool Prerelease,
        [property: JsonPropertyName("published_at")] DateTimeOffset Published, Asset[] Assets);

    internal static async Task<LancadeRelease> LatestAsync(HttpClient client, CancellationToken stop)
    {
        var data = await client.GetFromJsonAsync<ReleaseData>(Latest, stop);
        if (data is not { Draft: false, Prerelease: false, Tag: not null, Assets: not null } ||
            data.Published == default || !data.Tag.StartsWith("desktop-", StringComparison.Ordinal) ||
            !Version.TryParse(data.Tag[8..], out var version) || version.Build < 0 || version.Revision >= 0 ||
            data.Tag != $"desktop-{version}")
            throw new InvalidDataException("Kein stabiles LANcade-Desktop-Release gefunden.");
        // New releases also contain a smaller ZIP under the legacy name.
        var name = $"LANcade-{version}-Desktop.zip";
        bool windows = data.Assets.Any(a => a.Name == "Windows-" + name);
        var assets = data.Assets.Where(a => a.Name == (windows ? "Windows-" + name : name)).ToArray();
        if (assets is not [{ State: "uploaded", Size: > 0 and <= 536870912, Digest: { Length: 71 } digest } asset] ||
            !digest.StartsWith("sha256:", StringComparison.Ordinal) || !digest[7..].All(char.IsAsciiHexDigit))
            throw new InvalidDataException("Eindeutiges Desktop-Paket mit SHA-256 fehlt.");
        return new(version, asset.Size, digest[7..], data.Published, windows);
    }

    internal async Task Fetch(HttpClient client, string path, Action<int> progress, CancellationToken stop)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        using var response = await client.GetAsync(Download, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        if (response.RequestMessage?.RequestUri?.Scheme != "https" ||
            response.Content.Headers.ContentLength is long length && length != Size)
            throw new InvalidDataException("Ungültige Downloadantwort von GitHub.");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true);
        var buffer = new byte[131072];
        int last = -1;
        while (true)
        {
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            int count = await input.ReadAsync(buffer, timeout.Token);
            if (count == 0) break;
            if (output.Position + count > Size) throw new InvalidDataException("Download zu groß.");
            hash.AppendData(buffer, 0, count);
            await output.WriteAsync(buffer.AsMemory(0, count), timeout.Token);
            int percent = (int)(100 * output.Position / Size);
            if (percent != last) progress(percent);
            last = percent;
        }
        if (output.Position != Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(Digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("SHA-256 oder Größe des LANcade-Downloads stimmt nicht.");
    }

    internal Release ConvertPackage(string archive, string probe, CancellationToken stop)
    {
        var game = new Game("lancade", "LANcade", Version.ToString(), "LANcade.exe",
            "Eine Sammlung von Partyspielen für bis zu zwölf Personen. Ein Windows-PC hostet die Lobby, Gäste können im Browser mitspielen. Benötigt Microsoft Edge WebView2.",
            Requires: ["net48"], Inbound: true);
        using (var zip = ZipFile.OpenRead(archive))
        {
            if (zip.Entries.Count != 2 || zip.GetEntry("LANcade.exe") is not { Length: > 0 and <= 1073741824 } exe ||
                zip.GetEntry("Start-hier.txt") is not { Length: > 0 and <= 1048576 })
                throw new InvalidDataException("Unerwarteter Inhalt im LANcade-Archiv.");
            using (var input = exe.Open())
            using (var output = new FileStream(probe, FileMode.CreateNew, FileAccess.Write))
            {
                var buffer = new byte[131072];
                int count;
                while ((count = input.Read(buffer)) > 0)
                {
                    stop.ThrowIfCancellationRequested();
                    if (output.Position + count > 1073741824) throw new InvalidDataException("LANcade.exe zu groß.");
                    output.Write(buffer, 0, count);
                }
            }
            var info = FileVersionInfo.GetVersionInfo(probe);
            if (info.ProductName != "LANcade" || info.FilePrivatePart != 0 ||
                new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart) != Version)
                throw new InvalidDataException("LANcade.exe passt nicht zur Release-Version.");
        }
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Update))
        {
            // Fixed timestamp and layout allow the same release to be imported again.
            var manifest = zip.CreateEntry(Package.Manifest, CompressionLevel.NoCompression);
            manifest.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
            using var stream = manifest.Open();
            JsonSerializer.Serialize(stream, game, Package.Json);
        }
        using var file = File.OpenRead(archive);
        return Package.Inspect(file);
    }
}
