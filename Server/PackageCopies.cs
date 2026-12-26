using LANlib;
using System.Collections.Concurrent;
using System.IO.Compression;
using System.IO.Hashing;

partial class Catalog
{
    const int QuietMilliseconds = 2000;
    sealed record CopyState(long Length, DateTime Modified, long Since, string? Error = null);
    readonly ConcurrentDictionary<string, CopyState> copies = new(StringComparer.OrdinalIgnoreCase);

    public bool IsPending(string path) => copies.ContainsKey(path) || dirty.ContainsKey(path);

    bool Settled(FileInfo file, Entry? cached, List<string> errors)
    {
        var path = file.FullName;
        var now = Environment.TickCount64;
        if (!copies.TryGetValue(path, out var state) && !dirty.ContainsKey(path) &&
            cached?.Info.Blocks != null && cached.Modified == file.LastWriteTimeUtc && cached.Info.Bytes == file.Length)
            return true;

        if (state == null || state.Length != file.Length || state.Modified != file.LastWriteTimeUtc ||
            dirty.ContainsKey(path))
        {
            copies[path] = new(file.Length, file.LastWriteTimeUtc, now);
            dirty.TryRemove(path, out _);
            return false;
        }
        // Avoid repeatedly decompressing a broken archive. A new write restarts the quiet period.
        if (state.Error != null && now - state.Since < 60000)
        {
            errors.Add(file.Name + " · " + state.Error);
            return false;
        }
        return now - state.Since >= QuietMilliseconds;
    }

    static void CheckZip(Stream stream, CancellationToken token)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, true);
        if (zip.GetEntry(Package.Manifest) == null)
            throw new InvalidDataException("lanlib.json fehlt.");
        // A preallocated file may already contain the central directory but still have missing data.
        var buffer = new byte[65536];
        var crc = new Crc32();
        foreach (var item in zip.Entries)
        {
            using var input = item.Open();
            crc.Reset();
            long total = 0;
            int count;
            while ((count = input.Read(buffer)) != 0)
            {
                token.ThrowIfCancellationRequested();
                total += count;
                if (total > item.Length) throw new InvalidDataException("Dateigröße stimmt nicht.");
                crc.Append(buffer.AsSpan(0, count));
            }
            if (total != item.Length || crc.GetCurrentHashAsUInt32() != item.Crc32)
                throw new InvalidDataException("Dateigröße oder CRC-Prüfsumme stimmt nicht.");
        }
        stream.Position = 0;
    }
}
