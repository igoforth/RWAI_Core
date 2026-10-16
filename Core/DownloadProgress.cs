using System.Globalization;

namespace AICore;

// What an install reports as it goes: the whole-number percentage, and the total in bytes once every file's
// size has come from its server (null while any is still the catalog's estimate).
public sealed record InstallProgress(int Percent, long? TotalBytes);

// Download sizes in words, decimal units as downloads are quoted.
public static class DownloadSize
{
    private const double Gigabyte = 1_000_000_000d;
    private const double Megabyte = 1_000_000d;

    // Before a download, from the catalog's estimates: whole gigabytes from one up, the nearest 100 MB below.
    public static string Estimate(long bytes) =>
        bytes >= Gigabyte
            ? Math.Round(bytes / Gigabyte).ToString("0", CultureInfo.CurrentCulture) + " GB"
            : (Math.Round(bytes / Megabyte / 100d) * 100d).ToString("0", CultureInfo.CurrentCulture) + " MB";

    // A size the servers reported: a tenth of a gigabyte from one up, whole megabytes below.
    public static string Exact(long bytes) =>
        bytes >= Gigabyte
            ? (bytes / Gigabyte).ToString("0.0", CultureInfo.CurrentCulture) + " GB"
            : Math.Round(bytes / Megabyte).ToString("0", CultureInfo.CurrentCulture) + " MB";
}

// Aggregates several downloads of known or estimated size into one whole-number percentage and
// reports it only when it changes. Sizes start as catalog estimates and are corrected once a
// server sends Content-Length; the total is reported once every size is a server's.
public sealed class DownloadProgress
{
    private readonly long[] _sizes;
    private readonly bool[] _confirmed;
    private readonly long[] _done;
    private readonly Action<InstallProgress> _onProgress;
    private readonly Lock _lock = new();
    private InstallProgress _last = new(0, null);

    public DownloadProgress(IEnumerable<long> expectedSizes, Action<InstallProgress> onProgress)
    {
        ArgumentNullException.ThrowIfNull(expectedSizes);
        ArgumentNullException.ThrowIfNull(onProgress);
        _sizes = [.. expectedSizes];
        _confirmed = new bool[_sizes.Length];
        _done = new long[_sizes.Length];
        _onProgress = onProgress;
    }

    public int Percent
    {
        get
        {
            lock (_lock) return PercentLocked();
        }
    }

    // The sum of the sizes once every one came from a server, else null.
    public long? TotalBytes
    {
        get
        {
            lock (_lock) return TotalLocked();
        }
    }

    public void SetItemSize(int item, long size)
    {
        lock (_lock)
        {
            if (size > 0)
            {
                _sizes[item] = size;
                _confirmed[item] = true;
            }
            _done[item] = Math.Min(_done[item], _sizes[item]);
        }
        Publish();
    }

    public void Report(int item, long downloaded)
    {
        lock (_lock)
        {
            _done[item] = Math.Clamp(downloaded, 0, _sizes[item]);
        }
        Publish();
    }

    public void Complete(int item)
    {
        lock (_lock)
        {
            _done[item] = _sizes[item];
        }
        Publish();
    }

    private int PercentLocked()
    {
        long total = _sizes.Sum();
        return total <= 0 ? 0 : (int)Math.Min(100, _done.Sum() * 100 / total);
    }

    private long? TotalLocked() => _confirmed.Length > 0 && _confirmed.All(c => c) ? _sizes.Sum() : null;

    private void Publish()
    {
        InstallProgress progress;
        lock (_lock)
        {
            progress = new InstallProgress(PercentLocked(), TotalLocked());
            if (progress == _last) return;
            _last = progress;
        }
        _onProgress(progress);
    }
}
