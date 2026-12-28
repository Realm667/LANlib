namespace LANlib;

// Keep a smoothed transfer rate between archives, excluding local work and resume offsets.
sealed class DownloadEstimate
{
    long? sampleAt;
    long sampleBytes, lastProgress;
    double recentBytes, recentMs;

    public void BeginFile() => sampleAt = null;

    public void Reset()
    {
        BeginFile();
        recentBytes = recentMs = 0;
    }

    public void Report(long bytes, long now, bool finished = false)
    {
        if (sampleAt is not long from || bytes < sampleBytes)
        {
            sampleAt = now;
            sampleBytes = bytes;
            return;
        }
        long elapsed = now - from;
        if (bytes == sampleBytes || elapsed <= 0 || elapsed < 1000 && !finished) return;
        double weight = Math.Exp(-elapsed / 12000d);
        recentBytes = recentBytes * weight + (bytes - sampleBytes);
        recentMs = recentMs * weight + elapsed;
        sampleAt = lastProgress = now;
        sampleBytes = bytes;
    }

    public string Remaining(long bytes, long now)
    {
        if (bytes <= 0) return "Übertragung abgeschlossen";
        if (recentMs < 500 || now - lastProgress > 30000) return "Restzeit wird berechnet …";
        // Round to milliseconds before rounding up, so e.g. 6.000000000000001 stays six seconds.
        double seconds = Math.Max(1, Math.Ceiling(Math.Round(bytes * recentMs / (1000d * recentBytes), 3)));
        if (seconds >= long.MaxValue) return "Restzeit unbekannt";
        long left = (long)seconds;
        return $"Noch ca. {left / 3600:00}:{left / 60 % 60:00}:{left % 60:00}";
    }
}
