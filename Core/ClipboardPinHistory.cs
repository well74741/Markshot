namespace Markshot.Core;

/// <summary>Recent image copies for 贴图剪贴板, not the archive of closed pins. Used on the UI dispatcher.</summary>
internal sealed class ClipboardPinHistory(int capacity = 20, long byteBudget = 128L * 1024 * 1024)
{
    internal const string CommandLabel = "贴图剪贴板";
    internal const long SeriesGapMs = 12_000;

    private readonly List<(uint Sequence, BitmapSource Image, long Bytes)> _images = new();
    private long _bytes;
    private uint _latest;
    private int _next;
    private long? _lastPinAt;

    internal void Remember(uint sequence, BitmapSource image)
    {
        // The same clipboard write can be seen by both the copy callback and the Windows listener.
        // Ignore delayed observations of older writes as well (the sequence is a wrapping DWORD).
        if (sequence == 0 || (_latest != 0 && unchecked((int)(sequence - _latest)) <= 0)) return;
        _latest = sequence;
        ResetSeries();

        var bytes = (long)image.PixelWidth * image.PixelHeight * Math.Max(4, (image.Format.BitsPerPixel + 7) / 8);
        if (bytes > byteBudget) return; // Can still pin this image directly, but don't retain it in history.
        _images.Insert(0, (sequence, image, bytes));
        _bytes += bytes;
        while (_images.Count > capacity || _bytes > byteBudget)
        {
            _bytes -= _images[^1].Bytes;
            _images.RemoveAt(_images.Count - 1);
        }
    }

    internal BitmapSource? Next(uint sequence, BitmapSource current, long now)
    {
        Remember(sequence, current);
        if (sequence == 0 || sequence != _latest)
        {
            ResetSeries();
            return current;
        }

        if (_lastPinAt is { } last && now - last >= SeriesGapMs) ResetSeries();
        if (_next == 0)
        {
            _next = 1;
            _lastPinAt = now;
            return current;
        }

        // If the current image exceeded the retention budget, every stored image is older than it.
        int index = _images.Count > 0 && _images[0].Sequence == sequence ? _next : _next - 1;
        if (index >= _images.Count) return null;
        _next++;
        _lastPinAt = now;
        return _images[index].Image;
    }

    internal void ResetSeries()
    {
        _next = 0;
        _lastPinAt = null;
    }
}
