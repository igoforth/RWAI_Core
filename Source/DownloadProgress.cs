namespace AICore;

// Aggregates several downloads of known or estimated size into one whole-number percentage and
// reports it only when it changes. Sizes start as catalog estimates and are corrected once a
// server sends Content-Length.
public sealed class DownloadProgress
{
    private readonly long[] _sizes;
    private readonly long[] _done;
    private readonly Action<int> _onPercent;
    private readonly Lock _lock = new();
    private int _lastPercent;

    public DownloadProgress(IEnumerable<long> expectedSizes, Action<int> onPercent)
    {
        ArgumentNullException.ThrowIfNull(expectedSizes);
        ArgumentNullException.ThrowIfNull(onPercent);
        _sizes = [.. expectedSizes];
        _done = new long[_sizes.Length];
        _onPercent = onPercent;
    }

    public int Percent
    {
        get
        {
            lock (_lock)
            {
                long total = _sizes.Sum();
                return total <= 0 ? 0 : (int)Math.Min(100, _done.Sum() * 100 / total);
            }
        }
    }

    public void SetItemSize(int item, long size)
    {
        lock (_lock)
        {
            if (size > 0) _sizes[item] = size;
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

    private void Publish()
    {
        int percent;
        lock (_lock)
        {
            percent = Percent;
            if (percent == _lastPercent) return;
            _lastPercent = percent;
        }
        _onPercent(percent);
    }
}
