using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Markshot.Core;

/// <summary>
/// Hears every change of the clipboard (any program's copy) through a message-only window
/// (AddClipboardFormatListener); it never writes to the clipboard.
/// </summary>
public sealed class ClipboardWatcher : IDisposable
{
    private const int WmClipboardUpdate = 0x031D;
    private readonly HwndSource _source;
    private readonly Func<bool> _changed;
    private readonly DispatcherTimer _retry = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
    private bool _disposed;

    public ClipboardWatcher(Func<bool> changed)
    {
        _changed = changed;
        _retry.Tick += (_, _) => ReadChange(allowRetry: false);
        _source = new HwndSource(new HwndSourceParameters("Markshot clipboard") { ParentWindow = new IntPtr(-3) /* HWND_MESSAGE */, Width = 0, Height = 0 });
        _source.AddHook(Hook);
        if (!AddClipboardFormatListener(_source.Handle)) Log.Error("无法监听剪贴板变化");
    }

    private IntPtr Hook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WmClipboardUpdate && !_disposed)
        {
            // Outside the window hook, but without debouncing distinct writes into one thumbnail update.
            _source.Dispatcher.BeginInvoke(() => ReadChange(allowRetry: true), DispatcherPriority.Send);
        }

        return IntPtr.Zero;
    }

    private void ReadChange(bool allowRetry)
    {
        _retry.Stop();
        if (_disposed) return;
        try
        {
            if (!_changed() && allowRetry) _retry.Start();
        }
        catch (Exception ex)
        {
            Log.Error("剪贴板变化处理失败", ex);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _retry.Stop();
        if (_source.IsDisposed) return;
        RemoveClipboardFormatListener(_source.Handle);
        _source.Dispose();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
}
