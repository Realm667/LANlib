using LANlib;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;

partial class Catalog
{
    string WizardFolder => Path.Combine(root, "imports");
    int building;

    async Task<IResult> CreatePackage(HttpContext ctx)
    {
        if (!Ready || Interlocked.Exchange(ref building, 1) != 0)
            return Results.Text("Bitte den laufenden Import abwarten.", statusCode: 409);
        Interlocked.Increment(ref ManagementWrites);
        string? temp = null;
        try
        {
            var token = ctx.RequestAborted;
            var request = ctx.Request;
            if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var type) ||
                HeaderUtilities.RemoveQuotes(type.Boundary).Value is not { Length: > 0 and <= 128 } boundary)
                return Results.BadRequest();
            var reader = new MultipartReader(boundary, request.Body) { BodyLengthLimit = 65536 };
            var first = await reader.ReadNextSectionAsync(token);
            if (first == null) return Results.BadRequest();
            var game = await JsonSerializer.DeserializeAsync<Game>(first.Body, Package.Json, token);
            if (game?.Id == null || game.Exe == null || game.Id == "lancade" || game.Id.StartsWith("runtime-"))
                return Results.Text("Eine eigene Spiel-ID wählen.", statusCode: 400);
            game.Validate();
            reader.BodyLengthLimit = null;
            if (!Directory.Exists(root) || Linked(WizardFolder)) throw new IOException();
            Directory.CreateDirectory(WizardFolder);
            var destination = Path.Combine(WizardFolder, game.Id + ".lanlib.zip");
            bool Exists() => File.Exists(destination) || Directory.Exists(Sidecar.Folder(destination)) ||
                Files.Values.Any(e => e.Info.Game.Id == game.Id) || versions.ContainsKey(game.Id + "/" + game.Version);
            if (Exists()) throw new InvalidDataException("Diese Spiel-ID oder Paketversion ist bereits vergeben.");
            temp = Path.Combine(WizardFolder, Guid.NewGuid().ToString("N") + ".tmp");
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
                {
                    using (var manifest = zip.CreateEntry(Package.Manifest).Open())
                        await JsonSerializer.SerializeAsync(manifest, game, Package.Json, token);
                    var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Package.Manifest };
                    while (await reader.ReadNextSectionAsync(token) is {} part)
                    {
                        if (!ContentDispositionHeaderValue.TryParse(part.ContentDisposition, out var disposition) ||
                            HeaderUtilities.RemoveQuotes(disposition.FileName).Value is not { Length: > 0 } encoded)
                            throw new InvalidDataException("Dateiname fehlt.");
                        string path = Uri.UnescapeDataString(encoded);
                        Package.CheckPath(path);
                        if (!paths.Add(path)) throw new InvalidDataException("Doppelter Pfad im Paket.");
                        using var target = zip.CreateEntry(path, CompressionLevel.Fastest).Open();
                        await part.Body.CopyToAsync(target, token);
                    }
                }
                output.Position = 0;
                Package.Inspect(output, token);
            }
            token.ThrowIfCancellationRequested();
            lock (catalogLock)
            {
                if (Linked(WizardFolder) || Exists()) throw new IOException();
                File.Move(temp, destination);
            }
            Log("Paket", "Erstellt · " + game.Title + " " + game.Version);
            RefreshMetadata();
            return Results.Ok();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var message = ex is InvalidDataException ? ex.Message :
                "Paket konnte nicht erstellt werden. Eingaben, Speicher und Schreibrechte in games\\imports prüfen.";
            Log("Fehler", message);
            return Results.Text(message, statusCode: 400);
        }
        finally
        {
            Interlocked.Decrement(ref ManagementWrites);
            Interlocked.Exchange(ref building, 0);
            try { if (temp != null && !Linked(WizardFolder)) File.Delete(temp); } catch (Exception) { }
        }
    }
}
