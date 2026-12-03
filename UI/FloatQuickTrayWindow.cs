using System.Windows.Interop;
using System.Windows.Media.Effects;

namespace Markshot.UI;

/// <summary>The vertical plate has its own non-activating HWND. It never participates in the floating icon's layout.</summary>
internal sealed class FloatQuickTrayWindow : IDisposable
{
    private const int ButtonSize = 30; // IconToolButton
    private const int FaceWidth = ButtonSize + 6; // side padding, rotated from the horizontal plate
    private const int FacePadding = 10;
    private static readonly Brush MouseSurface = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
    private readonly Canvas _root = new() { ClipToBounds = true, IsHitTestVisible = false };
    private readonly Border _hit = new() { Background = MouseSurface, Visibility = Visibility.Hidden };
    private readonly StackPanel _items = new();
    private readonly Border _plate;
    private readonly ScaleTransform _scale = new(1, 1);
    private readonly ReorderBehavior _reorder;
    private readonly Action<FrameworkElement> _placeTip;
    private readonly Action<string> _launch;
    private HwndSource? _source;
    private Placement _placement;
    private Vector? _dragFoldOffset;
    private DispatcherOperation? _dpiUpdate;
    private double _shadowMargin = 8;

    internal FloatQuickTrayWindow(Action hoverChanged, Action<FrameworkElement> placeTip, Action<string> launch)
    {
        _placeTip = placeTip;
        _launch = launch;
        _plate = new Border { Child = FloatButtonWindow.PlateFace(_items, vertical: true), RenderTransform = _scale, Opacity = 0, Visibility = Visibility.Hidden };
        _root.Children.Add(_hit); // fixed hit area, including the gap, even while the plate is growing
        _root.Children.Add(_plate);
        _root.MouseLeave += (_, _) => hoverChanged();
        _reorder = new ReorderBehavior(_items, vertical: true);
        _reorder.Reordered += keys => Reordered?.Invoke(keys);
        _reorder.DragEnded += hoverChanged;
    }

    internal event Action<IReadOnlyList<string>>? Reordered;
    internal bool IsDragging => _reorder.IsDragging;
    internal bool IsMouseOver => _root.IsMouseOver;
    internal bool IsOpen { get; private set; }
    internal bool OpensDown => _placement.Down;
    internal Rect FaceBounds => IsOpen ? _placement.Face : Rect.Empty;
    internal Rect PixelBounds => _source is { } source && Native.GetWindowRect(source.Handle, out var r)
        ? new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top) : Rect.Empty;
    internal bool Contains(Native.POINT p) => IsOpen && _placement.Hit.Contains(p.X, p.Y);

    internal void SetEntries(IEnumerable<QuickTrayEntry> entries)
    {
        _reorder.Cancel();
        _items.Children.Clear();
        foreach (var entry in entries.Where(entry => entry.Enabled))
        {
            var title = Path.GetFileName(Path.TrimEndingDirectorySeparator(entry.Path));
            if (string.IsNullOrEmpty(title)) title = entry.Path;
            var button = new Button
            {
                Style = (Style)Application.Current.FindResource("IconToolButton"),
                Focusable = false,
                Tag = entry.Path,
                ToolTip = title + "（长按拖动排序）",
                Content = new System.Windows.Controls.Image { Source = QuickTray.Icon(entry.Path), Width = 20, Height = 20 }
            };
            _placeTip(button);
            button.Click += (_, _) =>
            {
                if (IsOpen && !_reorder.IsDragging && !_reorder.JustDragged) _launch(entry.Path);
            };
            _items.Children.Add(button);
        }
    }

    internal bool HasItems => _items.Children.Count > 0;

    internal void SetShadow(Effect? effect, double margin)
    {
        _plate.Effect = effect;
        _shadowMargin = margin;
    }

    internal bool Show(IntPtr owner, Rect anchor, Rect work, DpiScale dpi, double menuScale)
    {
        if (!HasItems || owner == IntPtr.Zero || anchor.IsEmpty) return false;
        var placement = PlaceAt(anchor, work, _items.Children.Count, dpi, menuScale, _shadowMargin);
        if (IsOpen && _placement == placement) return true;

        // Do not move a folding layered window with old pixels still in its surface. A new surface at the
        // final position is cheaper than flashing the old frame at the new position for one composition.
        if (!IsOpen && _source != null && (_dragFoldOffset.HasValue || _placement != placement))
            Close(animate: false);

        var opening = !IsOpen;
        var resuming = opening && _plate.Visibility == Visibility.Visible;
        var move = _placement.Window != placement.Window;
        var created = _source == null;
        _placement = placement;
        if (created) CreateSurface(owner, placement.Window);
        LayoutPlate(placement);

        var window = placement.Window;
        if (created || move)
        {
            var flags = Native.SWP_NOACTIVATE | (created ? Native.SWP_SHOWWINDOW : Native.SWP_NOZORDER);
            if (!Native.SetWindowPos(_source!.Handle, Native.HWND_TOPMOST, (int)window.X, (int)window.Y,
                    (int)window.Width, (int)window.Height, flags))
            {
                Close(animate: false);
                return false;
            }
        }

        IsOpen = true;
        _root.IsHitTestVisible = true;
        _hit.Visibility = Visibility.Visible;
        if (opening)
        {
            FloatButtonWindow.AnimatePlate(_plate, _scale, vertical: true, opening: true, fromCurrent: resuming);
            _plate.Visibility = Visibility.Visible;
        }
        return true;
    }

    private void CreateSurface(IntPtr owner, Rect window)
    {
        // Create the blank HWND at its final physical position. It is shown only once in its lifetime;
        // hiding then re-showing a WPF layered HWND can re-display its cached frame before WPF draws again.
        _source = new HwndSource(new HwndSourceParameters("Markshot 快捷方式", (int)window.Width, (int)window.Height)
        {
            PositionX = (int)window.X,
            PositionY = (int)window.Y,
            ParentWindow = owner, // WS_POPUP: ownership, not parent-relative coordinates
            WindowStyle = unchecked((int)0x80000000), // WS_POPUP
            ExtendedWindowStyle = Native.WS_EX_TOOLWINDOW | 0x08000000, // WS_EX_NOACTIVATE
            UsesPerPixelOpacity = true
        }) { RootVisual = _root };
        _source.AddHook(HitTestWindow);
        _source.DpiChanged += (_, _) =>
        {
            _dpiUpdate?.Abort();
            _dpiUpdate = _root.Dispatcher.BeginInvoke(() =>
            {
                if (_source != null) LayoutPlate(_placement);
            }, DispatcherPriority.Loaded);
        };
    }

    private IntPtr HitTestWindow(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != 0x0084 /* WM_NCHITTEST */) return IntPtr.Zero;
        var position = lParam.ToInt64();
        if (Contains(new Native.POINT { X = unchecked((short)position), Y = unchecked((short)(position >> 16)) }))
            return IntPtr.Zero;

        // The shadow can overlap the main button, but it must never steal the mouse from it.
        handled = true;
        return new IntPtr(-1); // HTTRANSPARENT
    }

    private void LayoutPlate(Placement placement)
    {
        var transform = _source!.CompositionTarget.TransformFromDevice;
        void Fit(FrameworkElement element, Rect area)
        {
            Canvas.SetLeft(element, (area.Left - placement.Window.Left) * transform.M11);
            Canvas.SetTop(element, (area.Top - placement.Window.Top) * transform.M22);
            element.Width = area.Width * transform.M11;
            element.Height = area.Height * transform.M22;
        }
        Fit(_hit, placement.Hit);
        Fit(_plate, placement.Face);
        ((FrameworkElement)_plate.Child).LayoutTransform = new ScaleTransform(
            placement.Face.Width * transform.M11 / FaceWidth,
            placement.Face.Height * transform.M22 / (_items.Children.Count * ButtonSize + FacePadding));
        _plate.RenderTransformOrigin = new Point(0.5, placement.Down ? 0 : 1);
    }

    internal void Close(bool animate)
    {
        var wasOpen = IsOpen;
        IsOpen = false;
        _reorder.Cancel();
        _root.IsHitTestVisible = false;
        _hit.Visibility = Visibility.Hidden;
        if (!animate)
        {
            ClearPlate();
            ReleaseSurface(); // instant for capture/fullscreen; never later re-show a stale surface
        }
        else if (wasOpen)
        {
            FloatButtonWindow.AnimatePlate(_plate, _scale, vertical: true, opening: false, completed: () =>
            {
                if (IsOpen) return;
                ClearPlate();
                // Hover folds stay on their transparent surface. A drag moved the HWND away from its layout anchor.
                if (_dragFoldOffset.HasValue) ReleaseSurface();
            });
        }
    }

    internal void AttachFoldToDrag(Point iconCenter)
    {
        if (!IsOpen && _source != null && _plate.Visibility == Visibility.Visible)
            _dragFoldOffset = _placement.Window.Location - iconCenter;
    }

    internal void MoveDragFold(Point iconCenter)
    {
        if (_dragFoldOffset is not { } offset || _source is not { } source) return;
        var destination = iconCenter + offset;
        // Only translate the folding HWND; never measure, resize or change its opening direction on a drag frame.
        Native.SetWindowPos(source.Handle, IntPtr.Zero, (int)Math.Round(destination.X), (int)Math.Round(destination.Y),
            0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }

    private void ClearPlate()
    {
        _plate.Visibility = Visibility.Hidden;
        _plate.BeginAnimation(UIElement.OpacityProperty, null);
        _scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
    }

    private void ReleaseSurface()
    {
        _dragFoldOffset = null;
        _dpiUpdate?.Abort();
        _dpiUpdate = null;
        if (_source is not { } source) return;
        _source = null;
        if (source.IsDisposed) return; // Windows can destroy the owned HWND first when the main icon closes
        source.RootVisual = null;
        source.Dispose();
    }

    public void Dispose() => Close(animate: false);

    internal readonly record struct Placement(Rect Face, Rect Hit, Rect Window, bool Down);

    /// <summary>All coordinates are physical screen pixels, including negative monitor origins.</summary>
    internal static Placement PlaceAt(Rect anchor, Rect work, int count, DpiScale dpi, double uiScale, double shadowMargin)
    {
        var gap = Math.Max(1, Math.Round(FloatButtonWindow.Gap * uiScale * dpi.DpiScaleY));
        var desiredHeight = (count * ButtonSize + FacePadding) * uiScale * dpi.DpiScaleY;
        var above = anchor.Top - work.Top;
        var below = work.Bottom - anchor.Bottom;
        var down = above < desiredHeight + gap && (below >= desiredHeight + gap || below > above);
        var available = Math.Max(2, down ? below : above);
        gap = Math.Min(gap, Math.Floor(available / 2));
        var height = Math.Max(1, Math.Min(Math.Round(desiredHeight), Math.Floor(available - gap)));
        var width = Math.Max(1, Math.Round(FaceWidth * uiScale * dpi.DpiScaleX * Math.Min(1, height / desiredHeight)));
        var x = Math.Round(anchor.Left + (anchor.Width - width) / 2);
        var y = down ? anchor.Bottom + gap : anchor.Top - gap - height;
        var face = new Rect(x, y, width, height);
        // One pixel of invisible overlap keeps transitions continuous despite HWND edge rounding.
        var hit = new Rect(x, down ? anchor.Bottom - 1 : y, width, height + gap + 1);
        var window = Rect.Union(face, hit);
        window.Inflate(Math.Ceiling(shadowMargin * dpi.DpiScaleX), Math.Ceiling(shadowMargin * dpi.DpiScaleY));
        return new Placement(face, hit, window, down);
    }
}
