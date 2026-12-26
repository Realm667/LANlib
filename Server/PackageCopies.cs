using LANlib;
using System.Collections.Concurrent;
using System.IO.Compression;
using System.IO.Hashing;

record PackageProgress(string FileName, string Phase, long Bytes, long? Total = null)
{
    public bool Indeterminate => Total == null;
    public int Percent => Total > 0 ? (int)Math.Clamp(Bytes * 100d / Total.Value, 0, 100) : 0;
    public string Label => Indeterminate ? "" : $"{Percent} %";
    public string Amount => Total is long total ? $"{Size(Bytes)} / {Size(total)}" : $"Dateigröße · {Size(Bytes)}";
    static string Size(long bytes) => bytes switch
    {
        >= 1073741824 => $"{bytes / 1073741824d:N2} GB",
        >= 1048576 => $"{bytes / 1048576d:N1} MB",
        >= 1024 => $"{bytes / 1024d:N1} KB",
        _ => $"{bytes} B"
    };
}

partial class Catalog
{
    const int QuietMilliseconds = 2000;
    sealed record CopyState(long Length, DateTime Modified, long Since, string? Error = null,
        PackageProgress? Progress = null);
    readonly ConcurrentDictionary<string, CopyState> copies = new(StringComparer.OrdinalIgnoreCase);

    public bool IsPending(string path) => copies.ContainsKey(path) || dirty.ContainsKey(path);

    // The scan holds catalogLock during validation. Never take that lock in the UI or web poll.
    public PackageProgress[] Imports()
    {
        if (copies.IsEmpty && dirty.IsEmpty) return [];
        var rows = new Dictionary<string, PackageProgress>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, copy) in copies)
        {
            if (copy.Error != null || copy.Progress?.Percent == 100) continue;
            rows[path] = copy.Progress ?? new(Path.GetFileName(path),
                Environment.TickCount64 - copy.Since < QuietMilliseconds ? "Warte auf Freigabe" : "In Warteschlange", copy.Length);
        }
        foreach (var (path, length) in dirty)
            if (length >= 0) rows[path] = new(Path.GetFileName(path), "Kopieren", length);
        return rows.Values.OrderBy(r => r.Indeterminate).ThenBy(r => r.FileName, StringComparer.OrdinalIgnoreCase).ToArray();
    }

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
            var growing = state != null && state.Length != file.Length;
            copies[path] = new(file.Length, file.LastWriteTimeUtc, now,
                Progress: growing ? new(file.Name, "Kopieren", file.Length) : null);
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

    internal static Release InspectCopy(string fileName, Stream stream, CancellationToken token, Action<PackageProgress> update)
    {
        PackageProgress? last = null;
        long expanded, total;
        try
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, true);
            if (zip.GetEntry(Package.Manifest) == null)
                throw new InvalidDataException("lanlib.json fehlt.");
            expanded = zip.Entries.Sum(item => item.Length);
            total = checked(expanded + stream.Length);
            Report("ZIP prüfen", 0);
            CheckZip(zip, token, bytes => Report("ZIP prüfen", bytes));
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        {
            throw new InvalidDataException("Paket unvollständig oder beschädigt. " + ex.Message, ex);
        }
        stream.Position = 0;
        Report("SHA-256 prüfen", expanded);
        var result = Package.Inspect(stream, token, bytes =>
        {
            if (bytes < stream.Length) Report("SHA-256 prüfen", expanded + bytes);
        });
        Report("Geprüft", total);
        return result;

        void Report(string phase, long done)
        {
            if (last?.Phase == phase && done - last.Bytes < Math.Max(1, total / 1000)) return;
            last = new(fileName, phase, done, total);
            update(last);
        }
    }

    static void CheckZip(ZipArchive zip, CancellationToken token, Action<long> report)
    {
        // A preallocated file may already contain the central directory but still have missing data.
        var buffer = new byte[65536];
        var crc = new Crc32();
        long processed = 0;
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
                processed += count;
                report(processed);
            }
            if (total != item.Length || crc.GetCurrentHashAsUInt32() != item.Crc32)
                throw new InvalidDataException("Dateigröße oder CRC-Prüfsumme stimmt nicht.");
        }
    }
}
