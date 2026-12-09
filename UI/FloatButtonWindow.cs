using System.Runtime.InteropServices;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using Forms = System.Windows.Forms;

namespace Markshot.UI;

/// <summary>
/// 悬浮按钮: a round button that floats on the desktop. A click captures; with the pointer on it a row of actions
/// (截屏 / 录屏 / 文字识别 / 图片编辑器) slides out sideways at once and goes as soon as the pointer leaves. Dragging
/// moves it (it stays on a screen: dropped beyond an edge it comes back inside); right click has its menu. The window
/// never takes the focus and hides itself before a screenshot is taken.
/// </summary>
public sealed class FloatButtonWindow : Window
{
    /// <summary>The main button at size 1 (the setting goes up to twice that).</summary>
    public const double BaseSize = 46;

    private double IconScale => Math.Clamp(_config.FloatIconSize, 1, 2);
    private double MainSize => BaseSize * IconScale;
    private double MenuScale => UiScale.Factor * IconScale;
    internal const double Gap = 8;

    public static readonly string[] Actions = { "Capture", "Record", "Ocr", "Editor", "History", "AddPin", "TogglePins" };

    internal static string ResolveClickAction(string? key) =>
        key != null && (key == AppConfig.NoFloatClickAction || Actions.Contains(key)) ? key : "Capture";

    /// <summary>The row was reordered here (long-press drag).</summary>
    public event Action? OrderChanged;

    /// <summary>Whether the pins show (显示贴图 dims while they are all hidden).</summary>
    public Func<bool>? PinsShown { get; set; }

    /// <summary>关闭所有贴图 was used and none is open now: the menu offers 打开所有贴图.</summary>
    public Func<bool>? PinsClosedAll { get; set; }

    /// <summary>Whether the open pins let the mouse through (null: no pin is open, the menu leaves 鼠标穿透 out).</summary>
    public Func<bool?>? PinsClickThrough { get; set; }

    /// <summary>
    /// A screenshot was taken: the button shows it at its own size for half a second, then it slides away to the
    /// right and the button's picture is there again. Hidden for the capture, it does this as it comes back.
    /// </summary>
    public void ShowThumbnail(BitmapSource shot)
    {
        if (_suspended || _fullscreenHidden || !IsVisible)
        {
            _pendingThumb = shot; // hidden now: shown as the button comes back
            return;
        }

        _pendingThumb = null;
        _thumbTimer?.Stop();
        _thumbSlide.BeginAnimation(TranslateTransform.XProperty, null);
        _thumbSlide.X = 0;
        _thumbImage.Source = shot;
        // The whole button (as big as its picture), rounded like it.
        _thumb.Width = _thumb.Height = MainSize;
        _thumb.CornerRadius = new CornerRadius(MainSize * 0.24);
        _thumb.BorderThickness = new Thickness(0);
        _thumb.HorizontalAlignment = HorizontalAlignment.Center;
        _thumb.VerticalAlignment = VerticalAlignment.Center;
        _thumb.Visibility = Visibility.Visible;
        _icon.Opacity = 0;
        _thumbTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _thumbTimer.Tick -= SlideThumbnailAway;
        _thumbTimer.Tick += SlideThumbnailAway;
        _thumbTimer.Start();
    }

    /// <summary>
    /// The tip above the row (below it when the button is near the top of the screen), clear of the buttons — at the
    /// pointer it lay over the next ones.
    /// </summary>
    private void PlaceTip(FrameworkElement element, bool inQuickTray = false)
    {
        ToolTipService.SetPlacement(element, PlacementMode.Top);
        ToolTipService.SetVerticalOffset(element, -6);
        element.ToolTipOpening += (_, e) =>
        {
            if (inQuickTray && _quickTray?.IsOpen != true)
            {
                e.Handled = true;
                return;
            }

            var work = WorkingArea(MainPixelBounds());
            var high = _centerY - work.Top < work.Height * 0.25;
            var preferred = high ? PlacementMode.Bottom : PlacementMode.Top;
            if (_quickTray is { IsOpen: true } tray && element.IsVisible && PresentationSource.FromVisual(element) != null)
            {
                var center = element.PointToScreen(new Point(element.ActualWidth / 2, element.ActualHeight / 2));
                var dpi = VisualTreeHelper.GetDpi(element);
                var label = new TextBlock { Text = element.ToolTip as string, FontSize = 12, FontFamily = FontFamily };
                label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                preferred = TipSide(center, element.RenderSize, label.DesiredSize, dpi, work, tray.FaceBounds, inQuickTray, preferred);
            }

            ToolTipService.SetPlacement(element, preferred);
            ToolTipService.SetVerticalOffset(element, preferred == PlacementMode.Top ? -6 : preferred == PlacementMode.Bottom ? 6 : 0);
            ToolTipService.SetHorizontalOffset(element, preferred == PlacementMode.Left ? -6 : preferred == PlacementMode.Right ? 6 : 0);
        };
    }

    private PlacementMode TipSide(Point center, Size target, Size text, DpiScale dpi, Rect work, Rect tray,
        bool vertical, PlacementMode preferred)
    {
        var width = (text.Width + 16) * UiScale.Factor * dpi.DpiScaleX;
        var height = (text.Height + 10) * UiScale.Factor * dpi.DpiScaleY;
        var dx = (target.Width / 2 + 6) * dpi.DpiScaleX;
        var dy = (target.Height / 2 + 6) * dpi.DpiScaleY;
        var left = new Rect((vertical ? tray.Left - 6 * dpi.DpiScaleX : center.X - dx) - width, center.Y - height / 2, width, height);
        var right = new Rect(vertical ? tray.Right + 6 * dpi.DpiScaleX : center.X + dx, center.Y - height / 2, width, height);
        if (vertical)
        {
            // A vertical row uses its sides, not the space occupied by the button above or below.
            if (_panelLeft) return work.Contains(right) ? PlacementMode.Right : PlacementMode.Left;
            return work.Contains(left) ? PlacementMode.Left : PlacementMode.Right;
        }

        var top = new Rect(center.X - width / 2, center.Y - dy - height, width, height);
        var bottom = new Rect(center.X - width / 2, center.Y + dy, width, height);
        bool Fits(Rect r) => work.Contains(r) && !r.IntersectsWith(tray);
        if (Fits(preferred == PlacementMode.Top ? top : bottom)) return preferred;
        if (Fits(preferred == PlacementMode.Top ? bottom : top)) return preferred == PlacementMode.Top ? PlacementMode.Bottom : PlacementMode.Top;
        if (Fits(left)) return PlacementMode.Left;
        if (Fits(right)) return PlacementMode.Right;
        return preferred;
    }

    /// <summary>
    /// Back on top now and then: a program's message popup (bottom right) that came later was drawn over the button.
    /// </summary>
    private void KeepOnTop()
    {
        if (!IsVisible || _cloaked || _pressed || _moving || Reordering || _handle == IntPtr.Zero || ContextMenu is { IsOpen: true })
        {
            return;
        }

        Native.SetWindowPos(_handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOMOVE | Native.SWP_NOACTIVATE);
    }

    private readonly DispatcherTimer _topTimer = new() { Interval = TimeSpan.FromSeconds(3) }; // (a fallback: popups are caught as they show)

    private const uint EventObjectShow = 0x8002;
    private const uint WineventOutOfContext = 0x0000;
    private const uint WineventSkipOwnProcess = 0x0002;
    private delegate void WinEventProc(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
    private readonly WinEventProc _showHook;
    private IntPtr _showHookHandle;
    private bool _onTopQueued;

    /// <summary>A window was shown somewhere: if it is a top-level always-on-top one, the button goes above it.</summary>
    private void WinEventShow(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != 0 || idChild != 0 || hwnd == IntPtr.Zero || _onTopQueued || GetAncestor(hwnd, 2 /* GA_ROOT */) != hwnd)
        {
            return;
        }

        if ((Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64() & 0x8 /* WS_EX_TOPMOST */) == 0)
        {
            return;
        }

        _onTopQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _onTopQueued = false;
            KeepOnTop();
        }, DispatcherPriority.Input);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module, WinEventProc proc, uint process, uint thread, uint flags);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hook);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    /// <summary>Tests: the screenshot is on the button now.</summary>
    internal bool ShowingThumbnail => _thumb.Visibility == Visibility.Visible;

    private void SlideThumbnailAway(object? sender, EventArgs e)
    {
        _thumbTimer?.Stop();
        _icon.Opacity = _config.FloatIconOpacity;
        var slide = new DoubleAnimation(0, MainSize + 4, new Duration(TimeSpan.FromMilliseconds(220))) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
        slide.Completed += (_, _) =>
        {
            if (_thumbTimer?.IsEnabled != true)
            {
                _thumb.Visibility = Visibility.Collapsed;
                _thumbImage.Source = null;
                _thumbSlide.BeginAnimation(TranslateTransform.XProperty, null);
                _thumbSlide.X = 0;
            }
        };
        _thumbSlide.BeginAnimation(TranslateTransform.XProperty, slide);
    }

    private readonly AppConfig _config;
    private readonly Action<string> _run;
    private readonly Action _openSettings;
    private readonly Action _close;
    private readonly Grid _root;
    private readonly StackPanel _row;
    private readonly Border _main;
    private readonly System.Windows.Controls.Image _icon;
    private readonly Border _plate;
    private readonly Grid _plateHost;
    private readonly StackPanel _items;
    private readonly ScaleTransform _menuLayoutScale = new(1, 1);
    private readonly ScaleTransform _plateScale = new(1, 1);
    private readonly ScaleTransform _pressScale = new(1, 1); // pressed: the button gives a little
    private readonly Border _thumb;
    private readonly System.Windows.Controls.Image _thumbImage;
    private readonly TranslateTransform _thumbSlide = new();
    private DispatcherTimer? _thumbTimer;
    private BitmapSource? _pendingThumb; // a screenshot taken while it was hidden
    private Point _dragAnchor; // main-button centre in window DIPs, cached once (no layout in the drag path)
    private readonly ReorderBehavior _reorder;
    private readonly DispatcherTimer _fullscreenWatch = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private IntPtr _handle;
    private double _centerX;
    private double _centerY;
    private bool _panelLeft;
    private bool _expanded;
    private bool _keepSideDuringDragFold;
    private FloatQuickTrayWindow? _quickTray;
    private List<QuickTrayEntry> _quickTrayEntries = new();
    private bool _menuEnabled;
    private bool _trayEnabled;
    private DispatcherOperation? _hoverCheck;
    private bool _checkingMouseHandoff;
    private (double Size, string Color, double Opacity)? _shadowPreview;
    internal event Action<IReadOnlyList<string>>? QuickTrayReordered;
    private bool Reordering => _reorder.IsDragging || _quickTray?.IsDragging == true;
    private bool _suspended;
    private bool _fullscreenHidden;
    private bool _cloaked; // kept shown but taken out of the screen's picture (a capture): no hide / show, no old frame
    private bool _pressed;
    private bool _moving;
    private Native.POINT _pressPoint;
    private (double X, double Y) _pressCenter;
    private bool _hoverBlocked; // back after a capture with the pointer on it: stays closed until the pointer comes again
    private bool _fadingOut;

    /// <summary>Where the pointer is (screen pixels); replaceable in tests.</summary>
    internal static Func<Native.POINT> Pointer = Native.CursorPosition;
    internal static Func<Point>? DragPointerOverride; // tests: no real cursor input
    private static Native.POINT DragPointer()
    {
        if (DragPointerOverride?.Invoke() is { } point) return new Native.POINT { X = (int)point.X, Y = (int)point.Y };
        return Pointer();
    }

    /// <summary>Whether a full-screen program is in front on the button's monitor; replaceable in tests.</summary>
    public Func<bool>? FullscreenOverride;

    public FloatButtonWindow(AppConfig config, Action<string> run, Action openSettings, Action close)
    {
        _config = config;
        _run = run;
        _openSettings = openSettings;
        _close = close;
        Title = "Markshot 悬浮按钮";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Left = -32000;
        Top = -32000;
        FontFamily = new FontFamily("Microsoft YaHei UI");

        _icon = new System.Windows.Controls.Image { Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(_icon, BitmapScalingMode.HighQuality);
        // A screenshot just taken shows here for a moment (same size), then slides away to the right.
        _thumbImage = new System.Windows.Controls.Image { Stretch = Stretch.UniformToFill };
        RenderOptions.SetBitmapScalingMode(_thumbImage, BitmapScalingMode.HighQuality);
        _thumb = new Border
        {
            Child = _thumbImage,
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1.5),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF)),
            Visibility = Visibility.Collapsed,
            RenderTransform = _thumbSlide,
            IsHitTestVisible = false
        };
        _main = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)), // the whole round area takes the mouse
            Child = new Grid { Children = { _icon, new Grid { Children = { _thumb }, ClipToBounds = true, IsHitTestVisible = false } } },
            Cursor = Cursors.Hand,
            ToolTip = "单击截图 · 拖动移动 · 右键更多", // (the click's action: see ApplyLook)
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = _pressScale
        };
        ToolTipService.SetInitialShowDelay(_main, 900);
        PlaceTip(_main);
        _topTimer.Tick += (_, _) => KeepOnTop();
        _topTimer.Start();
        // Another program's always-on-top window appearing (a message popup): back on top straight away.
        _showHook = WinEventShow;
        _showHookHandle = SetWinEventHook(EventObjectShow, EventObjectShow, IntPtr.Zero, _showHook, 0, 0, WineventOutOfContext | WineventSkipOwnProcess);
        Closed += (_, _) =>
        {
            _topTimer.Stop();
            if (_showHookHandle != IntPtr.Zero)
            {
                UnhookWinEvent(_showHookHandle);
                _showHookHandle = IntPtr.Zero;
            }
        };

        _items = new StackPanel { Orientation = Orientation.Horizontal };
        var menuFace = PlateFace(_items, vertical: false);
        menuFace.LayoutTransform = _menuLayoutScale; // size the face, not the independent shadow effect
        _plate = new Border
        {
            Child = menuFace,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Hidden, // keeps its room: the window does not change size when it opens
            RenderTransform = _plateScale
        };
        // Room for every button, whatever is shown: changing the row in the settings never resizes the window
        // (a resize moved the button for a frame — it flickered left and right).
        _plateHost = new Grid { Children = { _plate } };
        UiScale.Changed += OnUiScaleChanged;
        _row = new StackPanel { Orientation = Orientation.Horizontal };
        _root = new Grid { Children = { _row }, Opacity = 0 }; // fades in once it is in place (no jump on the first frame)
        Content = _root;
        _reorder = new ReorderBehavior(_items);
        _reorder.Reordered += keys =>
        {
            _config.FloatActionOrder = string.Join(",", keys);
            _config.Save();
            OrderChanged?.Invoke(); // the settings' row follows
        };

        RefreshQuickTray();
        BuildItems();
        ApplyLook();

        _main.MouseEnter += (_, _) => ExpandOnHover();
        _main.MouseLeave += (_, _) => QueueHoverCheck();
        _row.MouseLeave += (_, _) => QueueHoverCheck();
        _reorder.DragEnded += QueueHoverCheck;
        _main.MouseLeftButtonDown += OnMainDown;
        _main.MouseMove += OnMainMove;
        _main.MouseLeftButtonUp += OnMainUp;
        _main.LostMouseCapture += (_, _) =>
        {
            if (_pressed)
            {
                EndPress(click: false);
            }
        };
        // A picture dragged onto the button is pinned on the screen.
        _main.AllowDrop = true;
        _main.DragEnter += OnDragOver;
        _main.DragOver += OnDragOver;
        _main.Drop += (_, e) =>
        {
            e.Handled = true;
            var index = 0;
            foreach (var file in DroppedFiles(e.Data))
            {
                PinFileRequested?.Invoke(file, index++);
            }

            if (!e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.Bitmap) is BitmapSource bitmap)
            {
                PinRequested?.Invoke(bitmap);
            }
        };
        _main.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowMenu();
        };

        SourceInitialized += (_, _) =>
        {
            _handle = new WindowInteropHelper(this).Handle;
            var style = Native.GetWindowLongPtr(_handle, Native.GWL_EXSTYLE).ToInt64();
            Native.SetWindowLongPtr(_handle, Native.GWL_EXSTYLE, new IntPtr(style | Native.WS_EX_TOOLWINDOW | 0x08000000 /* WS_EX_NOACTIVATE */));
        };
        Loaded += (_, _) =>
        {
            (_centerX, _centerY) = StartCenter();
            Place();
            // Shown only once it is where it belongs, side and all (it was drawn once on the wrong side: a jump).
            Dispatcher.BeginInvoke(() => FadeIn(), DispatcherPriority.Render);
        };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (_moving) { PrepareDragPosition(); PlaceDragPosition(); }
            else Place();
        }, DispatcherPriority.Loaded);
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        Closed += (_, _) =>
        {
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
            UiScale.Changed -= OnUiScaleChanged;
            _fullscreenWatch.Stop();
            WatchMouseHandoff(false);
            _hoverCheck?.Abort();
            _quickTray?.Dispose();
            _quickTray = null;
            _hoverCheck?.Abort(); // disposal can raise MouseLeave or release drag capture
            _handle = IntPtr.Zero;
            if (_moveQueued) CompositionTarget.Rendering -= ApplyPendingMove;
            _moveQueued = false;
            _pendingMove = null;
            _pressed = _moving = false;
            _root.CacheMode = null;
        };
        _fullscreenWatch.Tick += (_, _) => CheckFullscreen();
        _fullscreenWatch.Start();
    }

    public bool IsExpanded => _expanded;

    /// <summary>A picture dropped on the button (not a file): the app pins it in the middle of the screen.</summary>
    public event Action<BitmapSource>? PinRequested;

    /// <summary>A picture file dropped on the button: the app pins it (a moving one plays) in the middle of the screen.</summary>
    public event Action<string, int>? PinFileRequested;

    /// <summary>The files of a drop (at most 20).</summary>
    public static List<string> DroppedFiles(IDataObject data) =>
        data.GetData(DataFormats.FileDrop) is string[] files ? files.Where(File.Exists).Take(20).ToList() : new List<string>();

    private static void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(DataFormats.Bitmap) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    /// <summary>The pictures in a drop (files that do not open as pictures are skipped; at most 20).</summary>
    public static List<BitmapSource> DroppedImages(IDataObject data)
    {
        var images = new List<BitmapSource>();
        if (data.GetData(DataFormats.FileDrop) is string[] files)
        {
            foreach (var file in files.Take(20))
            {
                try
                {
                    images.Add(ImageFile.Load(file));
                }
                catch (Exception ex) when (ex is NotSupportedException or IOException or UnauthorizedAccessException or FileFormatException or ArgumentException or InvalidOperationException)
                {
                    Log.Info("拖到悬浮按钮的文件不是图片：" + file);
                }
            }
        }
        else if (data.GetData(DataFormats.Bitmap) is BitmapSource bitmap)
        {
            images.Add(bitmap);
        }

        return images;
    }

    /// <summary>The panel opens to the left (the button is on the right half of its screen).</summary>
    public bool PanelOnLeft => _panelLeft;

    /// <summary>The main button's centre (screen pixels).</summary>
    public Point Center => new(_centerX, _centerY);

    /// <summary>The action keys shown in the row, in order.</summary>
    public IReadOnlyList<string> ShownActions => _items.Children.OfType<FrameworkElement>()
        .Where(item => item.Visibility == Visibility.Visible).Select(item => (string)item.Tag).ToList();

    public System.Windows.Controls.Image IconImage => _icon;

    public static string Label(string key) => key switch
    {
        "Capture" => "截屏",
        "Record" => "录屏",
        "Ocr" => "文字识别",
        "Editor" => "图片编辑器",
        "History" => "贴图历史",
        "AddPin" => "添加贴图",
        "TogglePins" => "显示 / 隐藏贴图",
        AppConfig.NoFloatClickAction => "无",
        _ => key
    };

    public static string IconStyle(string key) => key switch
    {
        "Capture" => "IconCaptureMask",
        "Record" => "IconRecordMask",
        "Ocr" => "IconOcrMask",
        "History" => "IconHistoryMask",
        "AddPin" => "IconAddImageMask",
        "TogglePins" => "IconShowPinsMask",
        _ => "IconEditMask"
    };

    /// <summary>The two hover panes use the same plate and icon-button style, rotated for the vertical tray.</summary>
    internal static Grid PlateFace(Panel items, bool vertical)
    {
        var shade = new Border
        {
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(3),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x2E, 0, 0, 0)),
            Effect = new BlurEffect { Radius = 4, KernelType = KernelType.Gaussian },
            IsHitTestVisible = false
        };
        var shadeClip = new Grid { IsHitTestVisible = false, Children = { shade } };
        shadeClip.SizeChanged += (_, _) => shadeClip.Clip = new RectangleGeometry(new Rect(0, 0, shadeClip.ActualWidth, shadeClip.ActualHeight), 9, 9);
        var face = new Border { CornerRadius = new CornerRadius(9), Padding = vertical ? new Thickness(3, 5, 3, 5) : new Thickness(5, 3, 5, 3), Child = items };
        face.SetResourceReference(Border.BackgroundProperty, Theme.Key(0xFF1E1E1E));
        return new Grid { Children = { face, shadeClip } };
    }

    internal void RefreshQuickTray()
    {
        var entries = QuickTray.Normalize(_config.QuickTrayEntries);
        var entriesChanged = !_quickTrayEntries.SequenceEqual(entries);
        if (entriesChanged) _quickTrayEntries = entries;
        ApplyMenuVisibility(_config.FloatMenuEnabled, _config.QuickTrayEnabled, entriesChanged);
    }

    // Settings preview applies only to this window. Other actions can save the config at any time,
    // so never put the preview values into the shared AppConfig before the user saves settings.
    internal void PreviewMenuVisibility(bool horizontal, bool shortcuts) => ApplyMenuVisibility(horizontal, shortcuts, entriesChanged: false);

    private void ApplyMenuVisibility(bool horizontal, bool shortcuts, bool entriesChanged)
    {
        if (_menuEnabled == horizontal && _trayEnabled == shortcuts && !entriesChanged) return;
        var hideHorizontal = _menuEnabled && !horizontal;
        _menuEnabled = horizontal;
        _trayEnabled = shortcuts;
        if (hideHorizontal) CollapseHorizontal(animate: false);

        if (!shortcuts || !_quickTrayEntries.Any(entry => entry.Enabled))
        {
            _quickTray?.Dispose();
            _quickTray = null;
        }
        else if (_quickTray == null)
        {
            _quickTray = new FloatQuickTrayWindow(QueueHoverCheck, element => PlaceTip(element, inQuickTray: true), RunShortcut);
            _quickTray.Reordered += order =>
            {
                _quickTrayEntries = QuickTray.Reorder(_quickTrayEntries, order);
                QuickTrayReordered?.Invoke(order);
            };
            _quickTray.SetEntries(_quickTrayEntries);
            ApplyShadow();
        }
        else if (entriesChanged)
        {
            _quickTray.Close(animate: false);
            _quickTray.SetEntries(_quickTrayEntries);
        }

        if (_main.IsMouseOver) ExpandOnHover();
    }

    private void RunShortcut(string path)
    {
        Collapse();
        Dispatcher.BeginInvoke(() =>
        {
            try
            {
                if (QuickTray.Open(path)) return;
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                Log.Info("打开快捷方式失败：" + ex.Message);
            }
            ThemedMessage.Show(null, "快捷方式", "无法打开这个快捷方式，请检查文件或文件夹是否仍然存在。", "确定");
        }, DispatcherPriority.Background);
    }

    /// <summary>The row's buttons from the settings (order, the hidden ones out).</summary>
    public void BuildItems()
    {
        _reorder.Cancel();
        _items.Children.Clear();
        var hidden = ToolbarCatalog.Set(_config.FloatActionHidden);
        foreach (var key in ToolbarCatalog.Order(_config.FloatActionOrder, Actions))
        {
            var item = new Button
            {
                Style = (Style)Application.Current.FindResource("IconToolButton"),
                Content = new Border { Style = (Style)Application.Current.FindResource(IconStyle(key)) },
                Tag = key,
                ToolTip = Label(key) + "（长按拖动排序）",
                Visibility = hidden.Contains(key) ? Visibility.Collapsed : Visibility.Visible
            };
            PlaceTip(item);
            item.Click += (_, _) =>
            {
                if (_reorder.JustDragged || _reorder.IsDragging)
                {
                    return;
                }

                Run(key);
            };
            _items.Children.Add(item);
        }

        _plate.Visibility = _expanded && ShownActions.Count > 0 ? Visibility.Visible : Visibility.Hidden;
    }

    /// <summary>Picture, opacity and shadow from the settings (the shadow is the pins' one).</summary>
    public void ApplyLook()
    {
        var click = ResolveClickAction(_config.FloatClickAction);
        var tip = $"单击：{Label(click)} · 拖动移动 · 右键更多";
        _main.ToolTip = tip;
        System.Windows.Automation.AutomationProperties.SetHelpText(this, tip);
        FloatIcon.Load(_config).Play(_icon);
        _main.Width = MainSize;
        _main.Height = MainSize;
        _main.CornerRadius = new CornerRadius(MainSize / 2);
        _icon.Opacity = Math.Clamp(_config.FloatIconOpacity, 0.2, 1);
        UpdateMenuSize();
        ApplyShadow();
        if (_row.Children.Count == 0)
        {
            Arrange(_panelLeft);
        }

        if (IsLoaded)
        {
            Place(); // now: the size and the place change together (no frame at the old place)
        }
    }

    internal void PreviewShadow((double Size, string Color, double Opacity)? shadow)
    {
        _shadowPreview = shadow;
        ApplyShadow();
        if (IsLoaded && !_moving && !Reordering) Place();
    }

    private void ApplyShadow()
    {
        var (radius, text, alpha) = _shadowPreview ?? (_config.PinShadowSize, _config.PinShadowColor, _config.PinShadowOpacity);
        var size = Math.Clamp(radius, 0, 40);
        var shadowOpacity = Math.Clamp(alpha, 0, 1) * Math.Clamp(_config.FloatIconOpacity, 0.2, 1);
        DropShadowEffect? shadow = size >= 0.5 && shadowOpacity >= 0.01
            ? new DropShadowEffect { BlurRadius = size, ShadowDepth = 0, Color = ParseColor(text), Opacity = shadowOpacity, RenderingBias = RenderingBias.Quality }
            : null;
        shadow?.Freeze();
        _icon.Effect = shadow;
        _plate.Effect = shadow;
        var margin = Math.Max(8, size + 4);
        _quickTray?.SetShadow(shadow, margin);
        _root.Margin = new Thickness(margin);
    }

    private static Color ParseColor(string? text)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(text) && ColorConverter.ConvertFromString(text) is Color color)
            {
                return color;
            }
        }
        catch (FormatException)
        {
        }

        return Color.FromRgb(0x6A, 0x6A, 0x6A);
    }

    private void UpdateMenuSize()
    {
        var scale = MenuScale;
        _menuLayoutScale.ScaleX = _menuLayoutScale.ScaleY = scale;
        _plateHost.Width = (Actions.Length * 30 + 10 + Gap) * scale;
        SetMenuGap();
    }

    private void SetMenuGap()
    {
        // The gap is part of the hoverable plate, and scales with the icons in both directions.
        var gap = Gap * MenuScale;
        _plate.Padding = _panelLeft ? new Thickness(0, 0, gap, 0) : new Thickness(gap, 0, 0, 0);
    }

    /// <summary>The row in order for the side the panel opens to.</summary>
    private void Arrange(bool panelLeft)
    {
        _panelLeft = panelLeft;
        _row.Children.Clear();
        SetMenuGap();
        _plate.HorizontalAlignment = panelLeft ? HorizontalAlignment.Right : HorizontalAlignment.Left; // next to the button
        _plate.RenderTransformOrigin = new Point(panelLeft ? 1 : 0, 0.5);
        if (panelLeft)
        {
            _row.Children.Add(_plateHost);
            _row.Children.Add(_main);
        }
        else
        {
            _row.Children.Add(_main);
            _row.Children.Add(_plateHost);
        }
    }

    // Both plates are one hover group. A leave from either HWND is evaluated once after input routing,
    // so crossing the small gap between them does not begin an early collapse.
    private void QueueHoverCheck()
    {
        if (_hoverCheck?.Status == DispatcherOperationStatus.Pending) return;
        _hoverCheck = Dispatcher.BeginInvoke(() => CheckHover(_row.IsMouseOver, _main.IsMouseOver, Pointer()), DispatcherPriority.Input);
    }

    private void CheckHover(bool overRow, bool overMain, Native.POINT pointer)
    {
        if (!overMain) _hoverBlocked = false;
        if (overRow || _pressed || Reordering)
        {
            WatchMouseHandoff(false);
        }
        else if (_quickTray is { } tray && tray.Contains(pointer))
        {
            // The new layered window may not have drawn its hit surface yet. If the pointer passes through
            // before it ever receives an Enter, we still have to see the exit; no separate hover delay.
            WatchMouseHandoff(!tray.IsMouseOver);
        }
        else
        {
            Collapse(animate: true);
        }
    }

    private void WatchMouseHandoff(bool watch)
    {
        if (_checkingMouseHandoff == watch) return;
        _checkingMouseHandoff = watch;
        if (watch) CompositionTarget.Rendering += CheckMouseHandoff;
        else CompositionTarget.Rendering -= CheckMouseHandoff;
    }

    private void CheckMouseHandoff(object? sender, EventArgs e) => CheckHover(_row.IsMouseOver, _main.IsMouseOver, Pointer());

    private void ExpandOnHover()
    {
        if (!_pressed && !_hoverBlocked && !_suspended && !_fullscreenHidden && !_fadingOut)
            Expand();
    }

    private void Expand()
    {
        if (_menuEnabled && !_expanded && ShownActions.Count > 0)
        {
            if (_keepSideDuringDragFold) FinishHorizontalFold(); // a new hover can interrupt the fold after release
            _expanded = true;
            RefreshPinsButton();
            _plate.Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)); // the gap to the button keeps the mouse too
            _plate.Visibility = Visibility.Visible;
            AnimatePlate(_plate, _plateScale, vertical: false, opening: true);
        }

        if (_quickTray is { IsOpen: false }) PlaceQuickTray();
    }

    internal Rect MainPixelBounds()
    {
        if (_handle == IntPtr.Zero || PresentationSource.FromVisual(_main) == null || _main.ActualWidth <= 0)
            return Rect.Empty;
        // PointToScreen reads the actual HWND at the current DPI, not the last saved mouse position or Left/Top.
        var center = _main.PointToScreen(new Point(_main.ActualWidth / 2, _main.ActualHeight / 2));
        var dpi = VisualTreeHelper.GetDpi(_main);
        var halfWidth = _main.ActualWidth * dpi.DpiScaleX / 2;
        var halfHeight = _main.ActualHeight * dpi.DpiScaleY / 2;
        return new Rect(new Point(Math.Round(center.X - halfWidth), Math.Round(center.Y - halfHeight)),
            new Point(Math.Round(center.X + halfWidth), Math.Round(center.Y + halfHeight)));
    }

    private Rect WorkingArea(Rect anchor)
    {
        var x = anchor.IsEmpty ? _centerX : anchor.Left + anchor.Width / 2;
        var y = anchor.IsEmpty ? _centerY : anchor.Top + anchor.Height / 2;
        var work = Forms.Screen.FromPoint(new System.Drawing.Point((int)x, (int)y)).WorkingArea;
        return new Rect(work.X, work.Y, work.Width, work.Height);
    }

    private void PlaceQuickTray()
    {
        var anchor = MainPixelBounds();
        _quickTray?.Show(_handle, anchor, WorkingArea(anchor), VisualTreeHelper.GetDpi(_main), MenuScale);
    }

    private void Collapse() => Collapse(animate: false);

    private void Collapse(bool animate)
    {
        WatchMouseHandoff(false);
        _quickTray?.Close(animate);
        CollapseHorizontal(animate);
    }

    private void CollapseHorizontal(bool animate)
    {
        if (animate && !_expanded) return;

        _expanded = false;
        _plate.Background = null;
        if (!animate || _plate.Visibility != Visibility.Visible)
        {
            _plateScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _plate.BeginAnimation(OpacityProperty, null);
            FinishHorizontalFold();
            return;
        }

        AnimatePlate(_plate, _plateScale, vertical: false, opening: false, completed: () =>
        {
            if (!_expanded) FinishHorizontalFold();
        });
    }

    private void FinishHorizontalFold()
    {
        _plate.Visibility = Visibility.Hidden;
        if (!_keepSideDuringDragFold) return;
        _keepSideDuringDragFold = false;
        // A quick release across the screen centre must not flip a still-visible folding row.
        if (!_moving && PreferredPanelLeft() != _panelLeft) Place();
    }

    internal static void AnimatePlate(FrameworkElement plate, ScaleTransform scale, bool vertical, bool opening,
        Action? completed = null, bool fromCurrent = false)
    {
        var duration = new Duration(TimeSpan.FromMilliseconds(opening ? 90 : FoldMs));
        var fresh = opening && !fromCurrent;
        var size = fresh ? new DoubleAnimation(0.4, 1, duration) : new DoubleAnimation(opening ? 1 : 0.4, duration);
        size.EasingFunction = new CubicEase { EasingMode = opening ? EasingMode.EaseOut : EasingMode.EaseIn };
        var fade = fresh ? new DoubleAnimation(0, 1, duration) : new DoubleAnimation(opening ? 1 : 0, duration);
        if (completed != null) fade.Completed += (_, _) => completed();
        scale.BeginAnimation(vertical ? ScaleTransform.ScaleYProperty : ScaleTransform.ScaleXProperty, size);
        plate.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>Tests: the row is folding away right now.</summary>
    internal bool Folding => _plate.Visibility == Visibility.Visible && !_expanded;

    private const int FoldMs = 100;
    private const double PressedScale = 0.86;

    /// <summary>Pressed in a little (and back).</summary>
    private void Press(bool down)
    {
        var to = down ? PressedScale : 1.0;
        var motion = new DoubleAnimation(to, new Duration(TimeSpan.FromMilliseconds(down ? 70 : 120)))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        _pressScale.BeginAnimation(ScaleTransform.ScaleXProperty, motion);
        _pressScale.BeginAnimation(ScaleTransform.ScaleYProperty, motion);
    }

    /// <summary>Tests: how far the button is pressed in.</summary>
    internal double PressScale => _pressScale.ScaleX;

    /// <summary>Tests: the pointer on / off the button.</summary>
    internal void Hover(bool on)
    {
        if (on)
        {
            Expand();
        }
        else
        {
            Collapse();
        }
    }

    /// <summary>显示贴图 is dimmed while every pin is hidden.</summary>
    public void RefreshPinsButton()
    {
        foreach (var item in _items.Children.OfType<FrameworkElement>().Where(item => (string)item.Tag == "TogglePins"))
        {
            item.Opacity = PinsShown?.Invoke() == false ? 0.4 : 1;
        }
    }

    private void Run(string key)
    {
        if (key == AppConfig.NoFloatClickAction)
        {
            return; // no dispatch or hover-menu collapse for 无
        }

        if (key != "TogglePins")
        {
            Collapse(); // (显示贴图 keeps the row open: the pointer is still on it)
        }

        Dispatcher.BeginInvoke(() => _run(key), DispatcherPriority.Background);
    }

    // ---- dragging -----------------------------------------------------------------------------

    private void OnMainDown(object sender, MouseButtonEventArgs e)
    {
        _pressed = true;
        _moving = false;
        _pressPoint = DragPointer();
        _pressCenter = (_centerX, _centerY);
        _main.CaptureMouse();
        Press(down: true);
        e.Handled = true;
    }

    private void OnMainMove(object sender, MouseEventArgs e)
    {
        if (!_pressed)
        {
            return;
        }

        var now = DragPointer();
        var dx = now.X - _pressPoint.X;
        var dy = now.Y - _pressPoint.Y;
        if (!_moving && Math.Abs(dx) + Math.Abs(dy) < 5)
        {
            return;
        }

        if (!_moving)
        {
            _moving = true;
            _keepSideDuringDragFold = _plate.Visibility == Visibility.Visible;
            Collapse(animate: true); // same fold as mouse-leave, in parallel with the first drag frame
            _quickTray?.AttachFoldToDrag(Center);
            PrepareDragPosition();
            _root.CacheMode = new BitmapCache(); // small icon/shadow texture, only while dragged
            _pressScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _pressScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _pressScale.ScaleX = _pressScale.ScaleY = PressedScale;
        }

        // At most one move per drawn frame, made just before WPF draws it: a see-through window moved between its
        // frames was now and then shown once more at a place on its path.
        _pendingMove = (_pressCenter.X + dx, _pressCenter.Y + dy);
        if (!_moveQueued)
        {
            _moveQueued = true;
            CompositionTarget.Rendering += ApplyPendingMove;
        }
    }

    private (double X, double Y)? _pendingMove;
    private bool _moveQueued;

    private void ApplyPendingMove(object? sender, EventArgs e)
    {
        CompositionTarget.Rendering -= ApplyPendingMove;
        _moveQueued = false;
        if (_pendingMove is { } target)
        {
            _pendingMove = null;
            if (_pressed && _moving)
            {
                // Sample just before rendering, not the cursor position from an earlier mouse message.
                var cursor = DragPointer();
                target = (_pressCenter.X + cursor.X - _pressPoint.X, _pressCenter.Y + cursor.Y - _pressPoint.Y);
            }
            _centerX = target.X;
            _centerY = target.Y;
            PlaceDragPosition();
        }
    }

    private void PrepareDragPosition()
    {
        // One layout at the start; keep the menu's opening direction unchanged until release.
        UpdateLayout();
        _dragAnchor = _main.TranslatePoint(new Point(_main.ActualWidth / 2, _main.ActualHeight / 2), this);
    }

    private void PlaceDragPosition()
    {
        if (_handle == IntPtr.Zero) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        var x = Math.Round(_centerX - _dragAnchor.X * dpi.DpiScaleX);
        var y = Math.Round(_centerY - _dragAnchor.Y * dpi.DpiScaleY);
        Left = x / dpi.DpiScaleX;
        Top = y / dpi.DpiScaleY;
        _quickTray?.MoveDragFold(Center);
    }

    internal bool Dragging => _moving;

    /// <summary>Tests: a drag move waits for the next frame.</summary>
    internal bool MoveWaiting => _pendingMove != null;

    private void OnMainUp(object sender, MouseButtonEventArgs e)
    {
        if (_pressed)
        {
            e.Handled = true;
            EndPress(click: !_moving);
        }
    }

    private void EndPress(bool click)
    {
        var moved = _moving;
        if (moved)
        {
            // Flush the release position even if the last mouse-move frame has not been rendered yet.
            var cursor = DragPointer();
            _pendingMove = (_pressCenter.X + cursor.X - _pressPoint.X, _pressCenter.Y + cursor.Y - _pressPoint.Y);
        }
        _pressed = false;
        _moving = false;
        _root.CacheMode = null;
        Press(down: false);
        if (_moveQueued)
        {
            CompositionTarget.Rendering -= ApplyPendingMove;
            _moveQueued = false;
        }

        if (_pendingMove is { } last)
        {
            _pendingMove = null;
            _centerX = last.X; // where it was let go (placed inside the screen just below)
            _centerY = last.Y;
        }
        if (_main.IsMouseCaptured)
        {
            _main.ReleaseMouseCapture();
        }

        if (moved)
        {
            MoveTo(_centerX, _centerY, keepInside: true);
            Remember();
        }
        else if (click)
        {
            Run(ResolveClickAction(_config.FloatClickAction)); // the click's action (设置 → 悬浮按钮)
        }
    }

    /// <summary>Tests: a drag of the button by (dx, dy) screen pixels.</summary>
    internal void DragBy(double dx, double dy)
    {
        MoveTo(_centerX + dx, _centerY + dy, keepInside: true);
        Remember();
    }

    private void Remember()
    {
        _config.FloatButtonX = (int)Math.Round(_centerX);
        _config.FloatButtonY = (int)Math.Round(_centerY);
        _config.Save();
    }

    /// <summary>悬浮按钮回中: to the middle of the screen with the mouse.</summary>
    public void Recenter()
    {
        var cursor = Pointer();
        var bounds = Forms.Screen.FromPoint(new System.Drawing.Point(cursor.X, cursor.Y)).WorkingArea;
        MoveTo(bounds.Left + bounds.Width / 2.0, bounds.Top + bounds.Height / 2.0, keepInside: true);
        Remember();
        Resume();
    }

    private void MoveTo(double x, double y, bool keepInside)
    {
        if (keepInside)
        {
            (x, y) = Inside(x, y);
        }

        _centerX = x;
        _centerY = y;
        Place();
    }

    /// <summary>The button whole on the work area of the screen it is (mostly) on — never lost beyond an edge.</summary>
    private (double X, double Y) Inside(double x, double y)
    {
        var work = Forms.Screen.FromPoint(new System.Drawing.Point((int)x, (int)y)).WorkingArea;
        var half = MainSize / 2 * Scale + 2;
        x = Math.Clamp(x, work.Left + half, Math.Max(work.Left + half, work.Right - half));
        y = Math.Clamp(y, work.Top + half, Math.Max(work.Top + half, work.Bottom - half));
        return (x, y);
    }

    private double Scale => _handle != IntPtr.Zero ? VisualTreeHelper.GetDpi(this).DpiScaleX : 1;

    private (double X, double Y) StartCenter()
    {
        if (_config.FloatButtonX != int.MinValue && _config.FloatButtonY != int.MinValue)
        {
            return Inside(_config.FloatButtonX, _config.FloatButtonY); // a monitor that is gone: back on one that is there
        }

        var work = Forms.Screen.PrimaryScreen?.WorkingArea ?? new System.Drawing.Rectangle(0, 0, 1280, 720);
        var offset = (MainSize / 2 + 28) * Scale;
        return (work.Right - offset, work.Bottom - offset);
    }

    private void OnUiScaleChanged() => Dispatcher.BeginInvoke(() =>
    {
        UpdateMenuSize();
        Place();
    }, DispatcherPriority.Loaded);

    private void OnDisplayChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() => MoveTo(_centerX, _centerY, keepInside: true), DispatcherPriority.Background);

    private bool PreferredPanelLeft()
    {
        var screen = Forms.Screen.FromPoint(new System.Drawing.Point((int)_centerX, (int)_centerY)).Bounds;
        return _centerX > screen.Left + screen.Width / 2.0;
    }

    /// <summary>The window around the main button's centre; the row opens towards the middle of the screen.</summary>
    private void Place()
    {
        if (_handle == IntPtr.Zero)
        {
            return;
        }

        var left = PreferredPanelLeft();
        if (_row.Children.Count == 0 || (!_keepSideDuringDragFold && left != _panelLeft))
        {
            Arrange(left);
        }

        UpdateLayout();
        var scale = Scale;
        var margin = _root.Margin.Left;
        var mainX = _panelLeft ? ActualWidth - margin - MainSize / 2 : margin + MainSize / 2;
        var x = (int)Math.Round(_centerX - mainX * scale);
        var y = (int)Math.Round(_centerY - ActualHeight / 2 * scale);
        // Through Left / Top, not SetWindowPos: WPF draws a see-through window together with its own idea of the
        // position, and after a SetWindowPos the next frame showed it once more where it had been (a flash on the drag path).
        var dpi = VisualTreeHelper.GetDpi(this);
        Left = x / dpi.DpiScaleX;
        Top = y / dpi.DpiScaleY;
        if (!_moving)
        {
            Native.SetWindowPos(_handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOMOVE | Native.SWP_NOACTIVATE);
            if (_quickTray?.IsOpen == true) PlaceQuickTray();
            else _quickTray?.MoveDragFold(Center); // include the final clamped release position
        }
    }

    // ---- hidden during a capture / behind full-screen programs ------------------------------------

    /// <summary>
    /// Out of the way while a capture is open — and off the screen before the screenshot is taken: Windows cannot leave
    /// a see-through (layered) window out of captures, so it is hidden and the screen composed once more without it.
    /// </summary>
    public void Suspend()
    {
        var wasShown = IsVisible;
        _suspended = true;
        Collapse();
        if (wasShown)
        {
            // Gone at once (no fade to wait for: the capture opens sooner), then off the screen before it is taken.
            _fadingOut = false;
            _root.BeginAnimation(OpacityProperty, null);
            _root.Opacity = 0;
        }

        UpdateShown();
        if (wasShown)
        {
            DwmFlush();
        }
    }

    public void Resume()
    {
        _suspended = false;
        // Back with the pointer still on it (it was clicked): closed until the pointer leaves and comes again.
        var cursor = Pointer();
        _hoverBlocked = PointerOnItOverride?.Invoke() ?? (_handle != IntPtr.Zero && Native.GetWindowRect(_handle, out var rect) &&
                        cursor.X >= rect.Left && cursor.X < rect.Right && cursor.Y >= rect.Top && cursor.Y < rect.Bottom);
        UpdateShown();
    }

    /// <summary>Tests: whether the pointer is on the button.</summary>
    public Func<bool>? PointerOnItOverride;

    /// <summary>Closed after a capture until the pointer comes again (tests).</summary>
    internal bool HoverBlocked { get => _hoverBlocked; set => _hoverBlocked = value; }

    internal double Shown => _root.Opacity;

    private static readonly Duration FadeTime = new(TimeSpan.FromMilliseconds(110));

    private void FadeIn()
    {
        _fadingOut = false;
        _root.BeginAnimation(OpacityProperty, new DoubleAnimation(1, FadeTime) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
        if (_pendingThumb is { } shot)
        {
            ShowThumbnail(shot); // coming back with the screenshot taken meanwhile
        }
    }

    private void FadeOut(Action completed)
    {
        _fadingOut = true;
        var animation = new DoubleAnimation(0, new Duration(TimeSpan.FromMilliseconds(80)));
        animation.Completed += (_, _) =>
        {
            if (_fadingOut)
            {
                completed();
            }
        };
        _root.BeginAnimation(OpacityProperty, animation);
    }

    /// <summary>Fades out and returns when it is done (at most ~150 ms).</summary>
    private void FadeOutAndWait()
    {
        var frame = new DispatcherFrame();
        FadeOut(() => frame.Continue = false);
        var guard = new DispatcherTimer(TimeSpan.FromMilliseconds(150), DispatcherPriority.Send, (_, _) => frame.Continue = false, Dispatcher);
        guard.Start();
        Dispatcher.PushFrame(frame);
        guard.Stop();
        _fadingOut = false;
        _root.BeginAnimation(OpacityProperty, null);
        _root.Opacity = 0;
    }

    public bool IsHiddenForFullscreen => _fullscreenHidden;

    public void CheckFullscreen()
    {
        if (_pressed || _moving || Reordering) return; // never hide/reposition a window while it is being dragged
        var hide = _config.FloatHideFullscreen && (FullscreenOverride?.Invoke() ?? FullscreenInFront());
        if (hide != _fullscreenHidden)
        {
            _fullscreenHidden = hide;
            UpdateShown();
        }
    }

    /// <summary>Runs after the next frames are drawn.</summary>
    private static void AfterFrames(int frames, Action then)
    {
        EventHandler? tick = null;
        tick = (_, _) =>
        {
            if (--frames > 0)
            {
                return;
            }

            CompositionTarget.Rendering -= tick;
            then();
        };
        CompositionTarget.Rendering += tick;
    }

    /// <summary>
    /// Out of the screen's picture at once (DWM cloak), though still shown: hiding a see-through window and showing it
    /// again made it flash its last frame (the button with the row open, as it was clicked) when a capture ended.
    /// Clicks go through it meanwhile.
    /// </summary>
    private void Cloak(bool cloak)
    {
        if (_handle == IntPtr.Zero || _cloaked == cloak)
        {
            return;
        }

        _cloaked = cloak;
        var value = cloak ? 1 : 0;
        Native.DwmSetWindowAttribute(_handle, 13 /* DWMWA_CLOAK */, ref value, sizeof(int));
        var style = Native.GetWindowLongPtr(_handle, Native.GWL_EXSTYLE).ToInt64();
        style = cloak ? style | Native.WS_EX_TRANSPARENT : style & ~(long)Native.WS_EX_TRANSPARENT;
        Native.SetWindowLongPtr(_handle, Native.GWL_EXSTYLE, new IntPtr(style));
    }

    /// <summary>Tests: taken out of the screen's picture for a capture.</summary>
    internal bool Cloaked => _cloaked;

    private void UpdateShown()
    {
        var show = !_suspended && !_fullscreenHidden;
        if (show && _cloaked)
        {
            // Back from a capture: it was drawn see-through meanwhile, so it simply fades in where it is.
            _root.BeginAnimation(OpacityProperty, null);
            _root.Opacity = 0;
            Cloak(false);
            FadeIn();
            return;
        }

        if (!show && _suspended && !_fullscreenHidden && IsVisible && _handle != IntPtr.Zero)
        {
            Collapse();
            _fadingOut = false;
            _root.BeginAnimation(OpacityProperty, null);
            _root.Opacity = 0;
            Cloak(true);
            return;
        }

        if (_cloaked && _fullscreenHidden)
        {
            Cloak(false); // hidden the usual way instead
        }
        if (show && (!IsVisible || _fadingOut))
        {
            if (!IsVisible)
            {
                // A see-through window shows its last picture again for a frame when it is shown — the button with the
                // row open as it was clicked (a flash after a capture left without a screenshot). So: shown far off
                // the screen, drawn see-through once, then put in its place and faded in.
                _root.BeginAnimation(OpacityProperty, null);
                _root.Opacity = 0;
                Left = -32000;
                Top = -32000;
                Show();
                AfterFrames(2, () =>
                {
                    if (!_suspended && !_fullscreenHidden && IsVisible)
                    {
                        Place();
                        FadeIn();
                    }
                });
                return;
            }

            FadeIn();
        }
        else if (!show && IsVisible)
        {
            Collapse();
            if (_root.Opacity <= 0.01 && !_fadingOut)
            {
                Hide();
            }
            else if (!_fadingOut)
            {
                FadeOut(() =>
                {
                    _fadingOut = false;
                    if (_suspended || _fullscreenHidden)
                    {
                        Hide();
                    }
                });
            }
        }
    }

    /// <summary>The window in front covers its whole monitor (a video, a game, a presentation) — the button's monitor.</summary>
    private bool FullscreenInFront()
    {
        var front = Native.GetForegroundWindow();
        if (front == IntPtr.Zero || front == _handle)
        {
            return false;
        }

        Native.GetWindowThreadProcessId(front, out var process);
        if (process == Environment.ProcessId)
        {
            return false; // Markshot's own (the capture is full-screen too)
        }

        var name = new StringBuilder(64);
        Native.GetClassName(front, name, name.Capacity);
        if (name.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
        {
            return false; // the desktop
        }

        if (!Native.GetWindowRect(front, out var rect))
        {
            return false;
        }

        var monitor = Forms.Screen.FromHandle(front).Bounds;
        var mine = Forms.Screen.FromPoint(new System.Drawing.Point((int)_centerX, (int)_centerY)).Bounds;
        return monitor == mine && rect.Left <= monitor.Left && rect.Top <= monitor.Top && rect.Right >= monitor.Right && rect.Bottom >= monitor.Bottom;
    }

    // ---- menu -----------------------------------------------------------------------------------

    private ContextMenu BuildMenu()
    {
        var menu = new ContextMenu();
        void Add(string header, string key)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => Run(key);
            menu.Items.Add(item);
        }

        Add("添加贴图…", "AddPin");
        Add(ClipboardPinHistory.CommandLabel, "PasteClipboard");
        if (PinsClosedAll?.Invoke() == true)
        {
            Add("打开所有贴图", "OpenAllPins"); // the ones 关闭所有贴图 closed
        }
        else
        {
            Add("关闭所有贴图", "CloseAllPins");
        }
        if (PinsClickThrough?.Invoke() is { } through)
        {
            var clickThrough = new MenuItem { Header = "鼠标穿透", IsChecked = through, ToolTip = "所有贴图都让鼠标点击穿过（再点一次恢复）" };
            clickThrough.Click += (_, _) => Run("ToggleClickThrough");
            menu.Items.Add(clickThrough);
        }

        menu.Items.Add(new Separator());
        var hotkeys = new MenuItem { Header = "禁用所有快捷键", IsChecked = _config.HotkeysDisabled };
        hotkeys.Click += (_, _) => Run("ToggleHotkeys");
        menu.Items.Add(hotkeys);
        var settings = new MenuItem { Header = "设置…" };
        settings.Click += (_, _) => _openSettings();
        menu.Items.Add(settings);
        var fullscreen = new MenuItem { Header = "全屏时自动隐藏", IsCheckable = true, IsChecked = _config.FloatHideFullscreen };
        fullscreen.Click += (_, _) =>
        {
            _config.FloatHideFullscreen = fullscreen.IsChecked;
            _config.Save();
            CheckFullscreen();
        };
        menu.Items.Add(fullscreen);
        menu.Items.Add(new Separator());
        var close = new MenuItem { Header = "关闭悬浮按钮" };
        close.Click += (_, _) => _close();
        menu.Items.Add(close);
        var exit = new MenuItem { Header = "退出 Markshot", ToolTip = "关闭所有贴图和窗口，完全退出程序" };
        exit.Click += (_, _) => Run("Exit");
        menu.Items.Add(exit);
        return menu;
    }

    /// <summary>The right-click menu's entries (tests).</summary>
    internal IReadOnlyList<string> MenuHeaders() => BuildMenu().Items.OfType<MenuItem>().Select(item => (string)item.Header).ToList();

    private void ShowMenu()
    {
        Collapse();
        var menu = BuildMenu();
        menu.PlacementTarget = _main;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        Native.SetForegroundWindow(_handle); // so a click elsewhere closes the menu
        menu.IsOpen = true;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();
}
