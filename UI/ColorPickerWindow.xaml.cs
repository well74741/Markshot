using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Markshot.UI;

public partial class ColorPickerWindow : Window
{
    private bool _updating;
    private bool _closing;
    private bool _wasDown;
    private readonly DispatcherTimer _outsideWatch = new() { Interval = TimeSpan.FromMilliseconds(30) };

    /// <summary>For tests: where the pointer is (screen pixels).</summary>
    internal static Func<Point>? PointerOverride;

    /// <summary>Tests: simulated button state, not real desktop input.</summary>
    internal static Func<bool>? ButtonsDownOverride;
    internal static bool IsolateScreenPicking; // test shield is off-screen and never reads or captures desktop input

    private bool PointerInside()
    {
        Point at;
        if (PointerOverride is { } over)
        {
            at = over();
        }
        else
        {
            GetCursorPos(out var p);
            at = new Point(p.X, p.Y);
        }

        if (PresentationSource.FromVisual(this) == null)
        {
            return true;
        }

        var local = PointFromScreen(at);
        return local.X >= 0 && local.Y >= 0 && local.X < ActualWidth && local.Y < ActualHeight;
    }

    /// <summary>For tests: a click (outside or not) as the watch sees it.</summary>
    internal void SimulateClick(Point screen)
    {
        PointerOverride = () => screen;
        _wasDown = false;
        try
        {
            if (!PointerInside() && _shield == null && OwnedWindows.Count == 0)
            {
                Cancel_Click(this, new RoutedEventArgs());
            }
        }
        finally
        {
            PointerOverride = null;
        }
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
    private bool _draggingSv;
    private double _hue;
    private double _saturation;
    private double _value;
    private double _alpha = 1;

    public Color SelectedColor { get; private set; }

    public bool Accepted { get; private set; }

    public ColorPickerWindow(Color color)
    {
        InitializeComponent();
        UiScale.AttachWindow(this);
        SliderDragBehavior.Enable(HueSlider);
        SliderDragBehavior.Enable(AlphaSlider);

        SelectedColor = color;
        SetFromColor(color);
        // Esc: stop picking a colour on screen, or close the panel (same as 取消); Enter confirms.
        PreviewKeyDown += (_, e) =>
        {
            if (AnnotationOps.RealKey(e) == Key.Escape)
            {
                if (_shield != null)
                {
                    _shield.End(false);
                }
                else
                {
                    Cancel_Click(this, new RoutedEventArgs());
                }

                e.Handled = true;
            }
            else if (AnnotationOps.RealKey(e) == Key.Enter && _shield != null)
            {
                _shield.End(true, true);
                e.Handled = true;
            }
        };
        // Clicking the panel itself while picking ends it, keeping the live colour.
        PreviewMouseDown += (_, _) => _shield?.End(true);
        // A click anywhere else closes it (as 取消) — unless the screen colour is being picked, or a dialog of its own is up.
        // Watched by polling the buttons: losing the focus alone is no reason (the pin it came from takes the keyboard
        // back right after opening it).
        _outsideWatch.Tick += (_, _) =>
        {
            if (_shield != null || _closing || OwnedWindows.Count > 0 || !IsVisible)
            {
                return;
            }

            var down = ButtonsDownOverride?.Invoke() ?? ((GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0 || (GetAsyncKeyState(0x04) & 0x8000) != 0);
            if (down && !_wasDown && !PointerInside())
            {
                Cancel_Click(this, new RoutedEventArgs());
            }

            _wasDown = down;
        };
        Loaded += (_, _) =>
        {
            _wasDown = true; // the press that opened it is not "outside"
            _outsideWatch.Start();
        };
        Closing += (_, _) => _closing = true;
        Closed += (_, _) =>
        {
            _closing = true;
            _outsideWatch.Stop();
            _shield?.End(false);
        };
        Loaded += (_, _) =>
        {
            if (Content is FrameworkElement root)
            {
                root.Opacity = 0;
                Motion.PopIn(root, fromAbove: false);
            }

            UpdateUi();
            Dispatcher.BeginInvoke(new Action(UpdateUi), DispatcherPriority.Loaded);
        };
    }

    private Color CurrentColor
    {
        get
        {
            var (r, g, b) = HsvToRgb(_hue, _saturation, _value);
            return Color.FromArgb((byte)Math.Round(_alpha * 255), r, g, b);
        }
    }

    private void SetFromColor(Color color)
    {
        var (h, s, v) = RgbToHsv(color.R, color.G, color.B);
        _hue = h;
        _saturation = s;
        _value = v;
        _alpha = color.A / 255.0;
        _updating = true;
        HueSlider.Value = _hue;
        AlphaSlider.Value = _alpha;
        _updating = false;
        UpdateUi();
    }

    private void UpdateUi()
    {
        if (!IsLoaded)
        {
            return;
        }

        var (r, g, b) = HsvToRgb(_hue, 1, 1);
        var pureHue = Color.FromRgb(r, g, b);
        SatLayer.Fill = new LinearGradientBrush(Colors.White, pureHue, 0);

        var (cr, cg, cb) = HsvToRgb(_hue, _saturation, _value);
        var opaque = Color.FromRgb(cr, cg, cb);
        AlphaSlider.Background = new LinearGradientBrush(
            Color.FromArgb(0, cr, cg, cb),
            opaque,
            0);

        var width = Math.Max(1, SvHost.ActualWidth);
        var height = Math.Max(1, SvHost.ActualHeight);
        Canvas.SetLeft(SvCursor, _saturation * width - SvCursor.Width / 2);
        Canvas.SetTop(SvCursor, (1 - _value) * height - SvCursor.Height / 2);

        HexBox.Text = $"#{cr:X2}{cg:X2}{cb:X2}";
        AlphaPercentBox.Text = $"{Math.Round(_alpha * 100)}%";
    }

    private void Sv_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _draggingSv = true;
        SvHost.CaptureMouse();
        UpdateSv(e.GetPosition(SvHost));
        e.Handled = true;
    }

    private void Sv_MouseMove(object sender, MouseEventArgs e)
    {
        if (_draggingSv)
        {
            UpdateSv(e.GetPosition(SvHost));
        }
    }

    private void Sv_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _draggingSv = false;
        SvHost.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void UpdateSv(Point point)
    {
        var width = Math.Max(1, SvHost.ActualWidth);
        var height = Math.Max(1, SvHost.ActualHeight);
        _saturation = Math.Clamp(point.X / width, 0, 1);
        _value = Math.Clamp(1 - point.Y / height, 0, 1);
        UpdateUi();
    }

    private void Hue_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updating || !IsLoaded)
        {
            return;
        }

        _hue = e.NewValue;
        UpdateUi();
    }

    private void Alpha_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updating || !IsLoaded)
        {
            return;
        }

        _alpha = Math.Clamp(e.NewValue, 0, 1);
        UpdateUi();
    }

    private void ParseHex()
    {
        var text = HexBox.Text.Trim();
        if (text.StartsWith('#'))
        {
            text = text[1..];
        }

        if (text.Length is not (6 or 8) ||
            !int.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value))
        {
            UpdateUi();
            return;
        }

        var r = (byte)((value >> 16) & 0xFF);
        var g = (byte)((value >> 8) & 0xFF);
        var b = (byte)(value & 0xFF);
        var (h, s, v) = RgbToHsv(r, g, b);
        _hue = h;
        _saturation = s;
        _value = v;
        if (text.Length == 8)
        {
            _alpha = ((value >> 24) & 0xFF) / 255.0;
        }

        _updating = true;
        HueSlider.Value = _hue;
        AlphaSlider.Value = _alpha;
        _updating = false;
        UpdateUi();
    }

    private void ParseAlphaPercent()
    {
        var text = AlphaPercentBox.Text.Trim().TrimEnd('%');
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var percent))
        {
            UpdateUi();
            return;
        }

        _alpha = Math.Clamp(percent / 100.0, 0, 1);
        _updating = true;
        AlphaSlider.Value = _alpha;
        _updating = false;
        UpdateUi();
    }

    private void HexBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (AnnotationOps.RealKey(e) == Key.Enter)
        {
            ParseHex();
            e.Handled = true;
        }
    }

    private void HexBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => ParseHex();

    private void AlphaBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (AnnotationOps.RealKey(e) == Key.Enter)
        {
            ParseAlphaPercent();
            e.Handled = true;
        }
    }

    private void AlphaBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => ParseAlphaPercent();

    /// <summary>Dragging any empty part of the panel (not a control) moves the window.</summary>
    private void Panel_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.Handled || IsInteractive(e.OriginalSource as DependencyObject))
        {
            return;
        }

        try
        {
            DragMove();
        }
        catch
        {
            // DragMove throws if the button was already released.
        }

        e.Handled = true;
    }

    private bool IsInteractive(DependencyObject? element)
    {
        while (element != null && !ReferenceEquals(element, this))
        {
            if (element is System.Windows.Controls.Primitives.ButtonBase or TextBox or Slider ||
                ReferenceEquals(element, SvHost))
            {
                return true;
            }

            element = VisualTreeHelper.GetParent(element);
        }

        return false;
    }

    /// <summary>
    /// Eyedropper: the panel stays visible; a nearly transparent layer over all
    /// screens samples the colour under the pointer live and takes the click, so
    /// picking a colour never selects an annotation in the pin or capture window.
    /// </summary>
    private void Eyedropper_Click(object sender, RoutedEventArgs e)
    {
        if (_shield != null)
        {
            return;
        }

        var original = CurrentColor;
        var previousCursor = Mouse.OverrideCursor;
        var shield = _shield = new EyedropperShield();
        shield.Sampled += color => SetFromColor(Color.FromArgb((byte)Math.Round(_alpha * 255), color.R, color.G, color.B));
        shield.Finished += (picked, clicked) =>
        {
            _shield = null;
            Mouse.OverrideCursor = previousCursor;
            EyedropperButton.ClearValue(BackgroundProperty);
            _wasDown = true; // don't treat the click that ended picking as a new outside click
            if (_closing) return;
            if (!picked)
            {
                SetFromColor(original);
            }

            if (clicked)
            {
                // A click on the screen confirms the colour (same as OK).
                Ok_Click(this, new RoutedEventArgs());
                return;
            }

            Activate();
        };

        // Active state: the button lights up and the pointer is a cross everywhere.
        EyedropperButton.Background = (Brush)FindResource("Accent");
        Mouse.OverrideCursor = Cursors.Cross;
        shield.Show();
        Activate(); // the panel keeps the keyboard (Esc / Enter); the layer never takes the focus

        var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        Native.SetWindowPos(handle, Native.HWND_TOPMOST, 0, 0, 0, 0,
            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        // Raising an owned, topmost dialog can also raise its owner. Place the shield immediately
        // below the panel afterwards, or the capture/pin window can cover its hit area and cursor.
        shield.PlaceBelow(handle);
    }

    private EyedropperShield? _shield;

    /// <summary>Full-virtual-screen, almost transparent layer used by the eyedropper.</summary>
    private sealed class EyedropperShield : Window
    {
        private bool _done;
        private bool _pressed;

        public event Action<Color>? Sampled;

        /// <summary>(picked, confirmedByClick)</summary>
        public event Action<bool, bool>? Finished;

        public EyedropperShield()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            // Alpha 1 so the layer receives mouse input while the screen stays visible
            // (GetPixel then differs from the real pixel by at most one level).
            Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            Cursor = Cursors.Cross;
            if (IsolateScreenPicking)
            {
                Left = Top = -32000;
                Width = Height = 1;
                Background = Brushes.Transparent;
                IsHitTestVisible = false;
            }
            SourceInitialized += (_, _) =>
            {
                var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                // Never activated: the colour panel is modal and took the focus straight back, which
                // ended picking at once (the cross vanished as soon as it left the panel).
                SetWindowLong(handle, -20, GetWindowLong(handle, -20) | 0x08000000 /* WS_EX_NOACTIVATE */ | Native.WS_EX_TOOLWINDOW |
                    (IsolateScreenPicking ? Native.WS_EX_TRANSPARENT : 0));
                if (IsolateScreenPicking)
                {
                    Native.SetWindowPos(handle, Native.HWND_TOPMOST, -32000, -32000, 1, 1, Native.SWP_NOACTIVATE);
                    return;
                }
                Native.SetWindowPos(handle, Native.HWND_TOPMOST,
                    Native.GetSystemMetrics(Native.SM_XVIRTUALSCREEN),
                    Native.GetSystemMetrics(Native.SM_YVIRTUALSCREEN),
                    Native.GetSystemMetrics(Native.SM_CXVIRTUALSCREEN),
                    Native.GetSystemMetrics(Native.SM_CYVIRTUALSCREEN),
                    Native.SWP_SHOWWINDOW | Native.SWP_NOACTIVATE);
            };
            MouseMove += (_, _) => Sample();
            // The layer keeps the whole click (down and up), so the window underneath never
            // sees it; the colour is taken on release.
            MouseLeftButtonDown += (_, e) =>
            {
                Sample();
                _pressed = true;
                CaptureMouse();
                e.Handled = true;
            };
            MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (_pressed)
                {
                    _pressed = false;
                    ReleaseMouseCapture();
                    Sample();
                    Finish(true, true);
                }
            };
            LostMouseCapture += (_, _) => _pressed = false;
            MouseRightButtonDown += (_, e) =>
            {
                e.Handled = true;
                Finish(false);
            };
        }

        public void PlaceBelow(IntPtr panel)
        {
            var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            Native.SetWindowPos(handle, panel, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }

        /// <summary>Ends picking from the panel (Esc / Enter / a click on the panel).</summary>
        public void End(bool picked, bool clicked = false) => Finish(picked, clicked);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        private static extern int GetWindowLong(IntPtr hWnd, int index);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
        private static extern int SetWindowLong(IntPtr hWnd, int index, int value);

        private void Sample()
        {
            if (IsolateScreenPicking) return;
            if (GetCursorPos(out var point) && TryReadScreenColor(point.X, point.Y, out var color))
            {
                Sampled?.Invoke(color);
            }
        }

        private void Finish(bool picked, bool clicked = false)
        {
            if (_done)
            {
                return;
            }

            _done = true;
            Close();
            Finished?.Invoke(picked, clicked);
        }
    }

    private static bool TryReadScreenColor(int x, int y, out Color color)
    {
        var hdc = GetDC(IntPtr.Zero);
        var colorRef = GetPixel(hdc, x, y);
        ReleaseDC(IntPtr.Zero, hdc);
        if (colorRef == uint.MaxValue)
        {
            color = Colors.Transparent;
            return false;
        }

        color = Color.FromRgb(
            (byte)(colorRef & 0xFF),
            (byte)((colorRef >> 8) & 0xFF),
            (byte)((colorRef >> 16) & 0xFF));
        return true;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr window, IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern uint GetPixel(IntPtr dc, int x, int y);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        ParseHex();
        ParseAlphaPercent();
        SelectedColor = CurrentColor;
        Accepted = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        Accepted = false;
        Close();
    }

    private static (double H, double S, double V) RgbToHsv(byte r, byte g, byte b)
    {
        var rf = r / 255.0;
        var gf = g / 255.0;
        var bf = b / 255.0;
        var max = Math.Max(rf, Math.Max(gf, bf));
        var min = Math.Min(rf, Math.Min(gf, bf));
        var delta = max - min;

        double h = 0;
        if (delta > 0.00001)
        {
            if (max == rf) h = 60 * (((gf - bf) / delta) % 6);
            else if (max == gf) h = 60 * ((bf - rf) / delta + 2);
            else h = 60 * ((rf - gf) / delta + 4);
        }

        if (h < 0) h += 360;
        var s = max <= 0 ? 0 : delta / max;
        return (h, s, max);
    }

    private static (byte R, byte G, byte B) HsvToRgb(double h, double s, double v)
    {
        h = ((h % 360) + 360) % 360;
        var c = v * s;
        var x = c * (1 - Math.Abs((h / 60) % 2 - 1));
        var m = v - c;
        var (r, g, b) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x)
        };

        return ((byte)Math.Round((r + m) * 255),
                (byte)Math.Round((g + m) * 255),
                (byte)Math.Round((b + m) * 255));
    }

    private bool _closeAnimated;

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_closeAnimated && Content is FrameworkElement root && IsLoaded && !Dispatcher.HasShutdownStarted)
        {
            // Exit animation plays before the window goes away.
            e.Cancel = true;
            _closeAnimated = true;
            IsHitTestVisible = false;
            Motion.PopOut(root, towardsAbove: false, completed: () => Dispatcher.BeginInvoke(new Action(Close)));
            return;
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _shield?.Close();
        _shield = null;
        Mouse.OverrideCursor = null;
        base.OnClosed(e);
    }
}
