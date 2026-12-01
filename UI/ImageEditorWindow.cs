using System.Windows.Media.Animation;
using System.Windows.Controls.Primitives;
using Markshot.Annotations;
using Markshot.Core.Recording;
using Microsoft.Win32;

namespace Markshot.UI;

/// <summary>
/// 图片编辑器: a normal window around the pin's annotation canvas — all annotation tools work the
/// same as on a pin. The canvas is transparent and has its own size (画布尺寸, 矩形裁切); the opened
/// picture is an element on it (<see cref="ImageAnnotation"/>) next to pasted pictures and annotations,
/// in any layer order. Angle, 调节框, colours, path cut-out, keystone and warp work on the selected
/// picture (or the first one). Every operation is one undo step. Opens files, takes dropped files,
/// saves in the common formats and pins the result back onto the screen.
/// </summary>
public sealed partial class ImageEditorWindow : PinWindow
{
    private const int PreviewSide = 1400;

    /// <summary>What is undone together with the elements: the canvas (and, for the memory budget, the pictures' bitmaps).</summary>
    private sealed record State(BitmapSource Base, IReadOnlyList<BitmapSource> Pictures);

    private readonly DockPanel _layout = new();
    private FrameworkElement? _panel;
    private readonly Canvas _stage; // the picture sits on it anywhere: dragged with the middle button, zoomed at the mouse
    private Point _pan; // where the picture's top-left corner is on the stage (DIP)
    private readonly Border _dropHint;
    private TextBlock _dropText = null!;
    private readonly Border _emptyHint;
    private readonly Border _sessionBar;
    private readonly TextBlock _sessionText = new() { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _sessionApply;
    private readonly TextBlock _statusSize = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _statusHint = MarqueeText(new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(16, 0, 12, 0) });

    private static TextBlock MarqueeText(TextBlock block)
    {
        Marquee.SetEnabled(block, true); // a long hint scrolls instead of being cut off
        return block;
    }
    private readonly Canvas _toolbarLayer = new() { ClipToBounds = true };
    private readonly System.Windows.Shapes.Rectangle _checker = new() { IsHitTestVisible = false };
    private Point _toolbarAnchor = new(0.5, 14); // the floating bar: centre (fraction of the width), gap to the bottom
    private readonly Border _cropSize = new() { CornerRadius = new CornerRadius(3), Padding = new Thickness(3, 1, 3, 1), Visibility = Visibility.Collapsed };
    private readonly TextBox _cropWidth = new();
    private readonly TextBox _cropHeight = new();
    private Action? _panelWidth;
    private (State State, List<Annotation> Items)? _initial; // the picture as it was opened (重置所有修改)
    private readonly TextBlock _statusZoom = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Width = 48, TextAlignment = TextAlignment.Center };
    private readonly TextBox _widthBox = new();
    private readonly TextBox _heightBox = new();
    private Border? _styleSection;
    private bool _lockOriginalImage;
    private ToggleButton? _lockOriginalSwitch;
    private FrameworkElement? _lockOriginalRow;
    private System.Windows.Shapes.Rectangle? _lockBody;
    private Border? _resetAllFooter;
    private FrameworkElement? _panelStack;
    private FrameworkElement? _radiusRow;
    private FrameworkElement? _shadowRow;
    private FrameworkElement? _borderRow;
    private FrameworkElement? _borderColorRow;
    private FrameworkElement? _opacityRow;
    private readonly Dictionary<string, (Slider Slider, TextBlock Value)> _styleSliders = new();
    private readonly Border _borderSwatch = new() { Width = 22, Height = 14, CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1) };
    private readonly Dictionary<string, RadioButton> _backgroundButtons = new();
    private readonly TextBox _fitMargin = new();
    private readonly CheckBox _keepRatio = new() { Content = "锁定比例", IsChecked = true, FontSize = 12 };

    /// <summary>移动吸附: moved elements snap to the canvas and each other (remembered).</summary>
    private readonly CheckBox _snapMoves = new() { Content = "移动吸附", FontSize = 12, Margin = new Thickness(16, 0, 0, 0), ToolTip = "移动元素时吸附到画布和其他元素的边缘、中线（按住 Alt 临时不吸附）" };
    private readonly Slider _angle = new() { Minimum = -180, Maximum = 180, IsMoveToPointEnabled = true };
    private readonly TextBlock _angleValue = new() { FontSize = 12, Width = 40, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly Dictionary<string, (Slider Slider, TextBlock Value)> _sliders = new();
    private readonly ToggleButton _invert;
    private readonly Dictionary<EditGroup, Button> _resetButtons = new();
    // The picture before the first change of each group, while only that group has changed it since.
    private readonly Dictionary<EditGroup, (State State, List<Annotation> Items)> _beforeGroup = new();
    private EditGroup? _lastGroup;
    private readonly DispatcherTimer _adjustTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private BitmapSource? _proxy;
    private BitmapSource? _proxyOf;
    private ImageAnnotation? _adjustTarget; // whose colours are being moved (finished when the controls rest)
    private ImageAnnotation? _sessionPicture; // what a 调节框 / path / keystone / warp works on
    private ImageAnnotation? _panelPicture; // whose numbers the panel shows
    private ImageAnnotation? _anglePicture; // turned live while the angle slider moves
    private double _angleBase;
    private long _noticeUntil;
    private readonly List<Annotation> _group = new(); // 多选 (two or more; one element is the plain selection)
    private bool _marqueeOn;
    private Point _marqueeStart;
    private int _marqueeMode; // 0 replace, 1 add (Shift), 2 remove (Ctrl)
    private bool _groupMoving;
    private bool _groupCopyDrag;
    private int[] _groupDragSelection = Array.Empty<int>();
    private bool _inferLegacyOriginal;
    private bool _insertOriginalInHistory;
    private bool _groupMoved;
    private Point _groupLast;
    private Rect _groupStart;
    private Point _groupPress;
    private List<Annotation>? _sessionItems; // what a session works on when it is not one picture (merged for it)
    private ImageAnnotation? _sessionMerged;
    private Annotation? _pendingPaste; // pasted, not placed yet: Esc takes it back, a click elsewhere keeps it
    private int _pasteDepth;
    private bool _adjustPending;
    private bool _syncingControls;
    private EditorOverlay? _overlay;
    private string? _path;
    private PinWindow? _sourcePin;
    private PinWindow? _waitingPin; // hidden while this editor is open: it is topmost and would cover the window
    private bool _hasImage;
    private bool _unsavedNew;
    private long _savedChange;
    private bool _forceClose;
    private bool _firstFit = true;
    private Point _panStart;
    private Point _panOrigin;
    private bool _panning;

    /// <summary>The panel's groups of picture changes (each has its own 重置).</summary>
    private enum EditGroup
    {
        Size,
        Turn,
        Cut,
        Colour
    }

    public ImageEditorWindow(BitmapSource? image = null, string? path = null, List<Annotation>? annotations = null, PinWindow? sourcePin = null)
        : this(image == null ? ImageOps.FromPixels(new byte[4], 1, 1) : ImageOps.Normalize(image), image != null, path, annotations, sourcePin)
    {
    }

    private ImageEditorWindow(BitmapSource image, bool hasImage, string? path, List<Annotation>? annotations, PinWindow? sourcePin)
        : base(image, 0, 0, image, annotations)
    {
        _path = path;
        _sourcePin = sourcePin;
        _waitingPin = sourcePin;
        _hasImage = hasImage;
        _lockOriginalImage = App.Config.LockOriginalImage;
        // Not saved anywhere yet (a capture, a long screenshot): closing asks first.
        _unsavedNew = hasImage && path == null && sourcePin == null;
        if (hasImage)
        {
            // The picture is an element at the bottom of the stack, on a transparent canvas of its size.
            var initial = Editor.Items.OfType<ImageAnnotation>().FirstOrDefault(p => p.IsInitialImage);
            if (initial == null && IsEmptySource(image))
            {
                initial = Editor.Items.OfType<ImageAnnotation>().FirstOrDefault(); // imported editor/pin scene on an empty canvas
                if (initial != null)
                {
                    initial.IsInitialImage = true;
                    _inferLegacyOriginal = true;
                }
            }
            _insertOriginalInHistory = initial == null;
            Editor.Items.Insert(0, new ImageAnnotation { Image = image, Rect = new Rect(0, 0, image.PixelWidth, image.PixelHeight), IsInitialImage = initial == null });
            ApplyOriginalProtection();
            _baseImage = ImageOps.Blank(image.PixelWidth, image.PixelHeight);
            Editor.Source = _baseImage;
            Img.Source = _baseImage;
        }

        AllowsTransparency = false;
        WindowStyle = WindowStyle.SingleBorderWindow;
        ResizeMode = ResizeMode.CanResize;
        ShowInTaskbar = true;
        ShowActivated = true;
        Topmost = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var work = SystemParameters.WorkArea;
        Width = Math.Min(1240, work.Width - 40);
        Height = Math.Min(820, work.Height - 40);
        MinWidth = 900;
        MinHeight = 520;
        FontFamily = new FontFamily("Microsoft YaHei UI");
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Markshot;component/Assets/markshot.ico"));
        SetResourceReference(BackgroundProperty, Theme.Key(0xFF1A1A1A));
        Theme.TrackTitleBar(this);
        UpdateTitle();

        // The pin's image area moves onto a free stage; the toolbar sits above it.
        var canvas = RootGrid;
        Content = null;
        // The checkerboard behind see-through parts covers only the visible part of the picture: on the
        // picture itself it would be tiled over the whole (zoomed) size, which made zooming in slow.
        ImageHost.Background = Brushes.Transparent;
        // The margin catches presses beyond the image for both adjustment handles and drawing.
        // Keep InputLayer itself at the image origin so a captured drag uses the same canvas coordinates.
        var marginInput = new System.Windows.Shapes.Rectangle { Fill = Brushes.Transparent, Margin = new Thickness(-20000) };
        ImageHost.Children.Insert(0, marginInput);
        marginInput.MouseLeftButtonDown += (_, e) =>
        {
            if (CanDrawFromCanvasMargin) Input_MouseLeftButtonDown(marginInput, e);
        };
        marginInput.MouseMove += (_, e) =>
        {
            if (CanDrawFromCanvasMargin)
            {
                Input_MouseMove(marginInput, e);
                marginInput.Cursor = InputLayer.Cursor;
                e.Handled = true;
            }
            else
            {
                marginInput.Cursor = null;
            }
        };
        _checker.Fill = CheckerBrush();
        Theme.Changed += OnThemeChanged;
        _stage = new Canvas { ClipToBounds = true, Background = Brushes.Transparent, Focusable = false };
        _stage.Children.Add(_checker);
        _stage.Children.Add(canvas);
        _stage.PreviewMouseWheel += Stage_PreviewMouseWheel;
        _stage.PreviewMouseDown += Stage_PreviewMouseDown;
        _stage.PreviewMouseMove += Stage_PreviewMouseMove;
        _stage.PreviewMouseUp += Stage_PreviewMouseUp;
        _stage.PreviewMouseLeftButtonDown += Stage_SelectDown;
        _stage.PreviewMouseMove += Stage_SelectMove;
        _stage.PreviewMouseLeftButtonUp += Stage_SelectUp;
        _stage.LostMouseCapture += (_, e) =>
        {
            if (_groupMoving && ReferenceEquals(e.OriginalSource, _stage)) EndSelectDrag(_groupLast);
        };
        _stage.MouseLeftButtonDown += (_, _) =>
        {
            // A click on the empty space around the image: deselect.
            if (!ImageHost.IsMouseOver && _overlay == null)
            {
                _textEditor.Commit();
                ClearSelection();
            }
        };
        _stage.SizeChanged += (_, e) =>
        {
            if (_firstFit && _hasImage && _stage.ActualWidth > 0)
            {
                Fit();
                return;
            }

            // The picture keeps its place relative to the middle of the view.
            MoveTo(new Point(_pan.X + (e.NewSize.Width - e.PreviousSize.Width) / 2, _pan.Y + (e.NewSize.Height - e.PreviousSize.Height) / 2));
        };

        _emptyHint = EmptyHint();
        _dropHint = new Border
        {
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
            BorderThickness = new Thickness(2),
            Margin = new Thickness(10),
            CornerRadius = new CornerRadius(8),
            BorderBrush = (Brush)Application.Current.FindResource("Accent"),
            Background = new SolidColorBrush(Color.FromArgb(0x30, 0x4C, 0x8D, 0xFF)),
            Child = _dropText = new TextBlock { Text = "松开以打开图片", Foreground = Brushes.White, FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
        };

        _sessionApply = new Button { Content = "应用", Style = (Style)Application.Current.FindResource("PrimaryButton"), MinWidth = 64, Height = 28, Margin = new Thickness(14, 0, 0, 0) };
        _sessionApply.Click += (_, _) => ApplySession();
        var sessionCancel = new Button { Content = "取消", Style = (Style)Application.Current.FindResource("FooterButton"), MinWidth = 64, Height = 28, Margin = new Thickness(8, 0, 0, 0) };
        sessionCancel.Click += (_, _) => CancelSession();
        var sessionRow = new StackPanel { Orientation = Orientation.Horizontal };
        _sessionText.SetResourceReference(TextBlock.ForegroundProperty, Theme.Key(0xFFF0F0F0));
        sessionRow.Children.Add(_sessionText);
        sessionRow.Children.Add(_sessionApply);
        sessionRow.Children.Add(sessionCancel);
        _sessionBar = new Border
        {
            Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 10, 0, 0),
            Padding = new Thickness(14, 7, 8, 7),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Child = sessionRow
        };
        _sessionBar.SetResourceReference(Border.BackgroundProperty, "PanelBackground");
        _sessionBar.SetResourceReference(Border.BorderBrushProperty, "PanelBorder");
        UiScale.Attach(_sessionBar);

        var middle = new Grid();
        middle.Children.Add(_stage);
        middle.Children.Add(_emptyHint);
        middle.Children.Add(_sessionBar);
        middle.Children.Add(_toolbarLayer);
        middle.Children.Add(_dropHint);

        _invert = TextToggle("反色", "颜色取反");
        var panel = BuildPanel();
        var status = BuildStatusBar();
        // The annotation bar floats at the bottom of the picture area; its grip moves it anywhere.
        _toolbarLayer.Children.Add(Toolbar);
        Toolbar.SizeChanged += (_, _) => PlaceToolbar();
        _toolbarLayer.SizeChanged += (_, _) => PlaceToolbar();
        Toolbar.DragFinished += RememberToolbarPlace;
        BuildCropSize();
        _toolbarLayer.Children.Add(_cropSize);
        DockPanel.SetDock(status, Dock.Bottom);
        DockPanel.SetDock(panel, Dock.Right);
        _layout.Children.Add(status);
        _layout.Children.Add(panel);
        _layout.Children.Add(middle);
        _layout.SetResourceReference(Panel.BackgroundProperty, Theme.Key(0xFF1A1A1A));
        Content = _layout;

        Toolbar.Visibility = Visibility.Visible;
        Toolbar.OpenRequested += OpenDialog;
        Toolbar.NewRequested += NewCanvasDialogAsk;
        Toolbar.PasteRequested += PasteImage;
        Toolbar.PinRequested += PinToScreen;
        Toolbar.ToolChanged += _ => CancelSession();
        Toolbar.ToolChanged += _ => ClearGroup();
        Toolbar.ToolChanged += _ => Dispatcher.BeginInvoke(new Action(UpdateHint), DispatcherPriority.Input);
        Toolbar.VariantChanged += _ => Dispatcher.BeginInvoke(new Action(UpdateHint), DispatcherPriority.Input);
        PreviewMouseUp += (_, _) => Dispatcher.BeginInvoke(new Action(AfterInput), DispatcherPriority.Input);
        PreviewKeyUp += (_, _) => Dispatcher.BeginInvoke(new Action(AfterInput), DispatcherPriority.Input);
        SourceInitialized += (_, _) =>
        {
            // A lone Alt (Alt + wheel sizes the brush) must not put the window into menu mode.
            System.Windows.Interop.HwndSource.FromHwnd(new System.Windows.Interop.WindowInteropHelper(this).Handle)?.AddHook(
                (IntPtr _, int message, IntPtr wParam, IntPtr _, ref bool handled) =>
                {
                    if (message == 0x0112 && (wParam.ToInt64() & 0xFFF0) == 0xF100)
                    {
                        handled = true;
                    }

                    return IntPtr.Zero;
                });
        };
        Toolbar.PreviewMouseLeftButtonUp += (_, _) => Dispatcher.BeginInvoke(new Action(ReclaimKeyboard), DispatcherPriority.Input);

        _history.CaptureExtra = () =>
        {
            BakeAdjust(); // a step always holds finished pixels
            return CurrentState();
        };
        _history.RestoreExtra = extra =>
        {
            // The elements are new copies now: nothing may hold on to the old ones.
            CancelSession();
            ClearGroup();
            _pendingPaste = null;
            _adjustPending = false;
            _adjustTarget = null;
            _anglePicture = null;
            if (extra is State state)
            {
                RestoreState(state);
            }
            else
            {
                RefreshPanel(); // a capture's step: same canvas
            }

            // Undo / redo: which group changed the picture last is not known any more.
            _beforeGroup.Clear();
            _lastGroup = null;
            UpdateResetButtons();
        };
        _history.ExtraSize = extra => extra is State s
            ? s.Pictures.Append(s.Base).Select(bitmap => ((object)bitmap, bitmap.PixelWidth * 4L * bitmap.PixelHeight)).ToArray()
            : Array.Empty<(object, long)>();
        _adjustTimer.Tick += (_, _) =>
        {
            // Still holding a slider: the same step goes on.
            if (Mouse.LeftButton != MouseButtonState.Pressed)
            {
                BakeAdjust();
            }
        };

        AllowDrop = true;
        DragEnter += OnDrag;
        DragOver += OnDrag;
        DragLeave += (_, _) => _dropHint.Visibility = Visibility.Collapsed;
        Drop += OnDrop;
        ContextMenuOpening += (_, e) =>
        {
            if (!ImageHost.IsMouseOver)
            {
                e.Handled = true;
            }
        };
        Closing += OnClosingEditor;
        PreviewMouseDown += (_, e) =>
        {
            if (KeysBelongToUi && e.OriginalSource is DependencyObject source && !InsideTextBox(source))
            {
                Dispatcher.BeginInvoke(new Action(ReclaimKeyboard), DispatcherPriority.Input);
            }
        };
        Closed += (_, _) =>
        {
            Theme.Changed -= OnThemeChanged;
            if (_panelWidth != null)
            {
                UiScale.Changed -= _panelWidth; // static event: it kept the whole closed editor alive
            }

            _adjustTimer.Stop();
            _waitingPin?.ShowAgain(); // not re-pinned: the pin it came from comes back as it was
        };
        _initial = (CurrentState(), Editor.Items.Select(item => item.Clone()).ToList());
        Loaded += (_, _) =>
        {
            EnterEditMode();
            RefreshPanel();
            Fit();
        };
    }

    private protected override bool IsEditor => true;

    /// <summary>For tests: where 贴到屏幕 goes instead of the app (base image, annotations, composed picture).</summary>
    public Func<BitmapSource, List<Annotation>, BitmapSource, PinWindow>? PinAction { get; init; }

    private protected override double MinZoom => 0.02;

    /// <summary>The picture as it is now (annotations and adjustments included).</summary>
    public BitmapSource Composite => ComposeEditedImage();

    public int ImageWidth => _baseImage.PixelWidth;

    public int ImageHeight => _baseImage.PixelHeight;

    /// <summary>The elements that are no pictures.</summary>
    public int AnnotationCount => Editor.Items.Count(item => item is not ImageAnnotation);

    /// <summary>What the panel's picture operations work on: the selected picture, else the first one.</summary>
    private ImageAnnotation? Target => new[] { _sessionPicture, _selected as ImageAnnotation }
        .Concat(_group.OfType<ImageAnnotation>()).Concat(Editor.Items.OfType<ImageAnnotation>())
        .FirstOrDefault(p => p != null && CanModifyElement(p));

    public bool OriginalImageLocked { get => _lockOriginalImage; set => SetOriginalLock(value); }

    private protected override bool CanModifyElement(Annotation item) =>
        !item.Protected && !(_lockOriginalImage && item is ImageAnnotation { IsInitialImage: true });

    private void ApplyOriginalProtection()
    {
        foreach (var item in Editor.Items) item.Protected = _lockOriginalImage && item is ImageAnnotation { IsInitialImage: true };
    }

    private void SetOriginalLock(bool locked)
    {
        if (_lockOriginalImage == locked) return;
        CancelSession();
        CancelKeyPreview();
        BakeAdjust();
        CancelGesture();
        _lockOriginalImage = locked;
        App.Config.LockOriginalImage = locked;
        App.Config.Save();
        ApplyOriginalProtection();
        SelectElements(SelectedElements.Where(CanModifyElement).ToList());
        ShowLockIcon(locked);
        RefreshPanel();
        Editor.InvalidateVisual();
    }

    /// <summary>The lock icon shows only while the original picture is protected (the accent colour through its mask).</summary>
    private void ShowLockIcon(bool locked)
    {
        if (_lockBody != null)
        {
            _lockBody.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private protected override void ElementsChanged()
    {
        ApplyOriginalProtection();
        RefreshPanel();
    }

    private protected override void BeforeElementMutation()
    {
        CancelKeyPreview();
        BakeAdjust();
        if (_anglePicture != null) ApplyAngle(); // finish the preceding edit before arming a copy
    }

    private protected override bool CancelGesture()
    {
        if (!_groupMoving && !_marqueeOn) return base.CancelGesture();
        var selection = _groupDragSelection;
        var reverted = _groupMoving && _history.CancelGesture(Editor.Items);
        _groupMoving = _groupCopyDrag = _groupMoved = _marqueeOn = false;
        _groupDragSelection = Array.Empty<int>();
        ResetGroupAdjustment();
        Editor.Marquee = null;
        Editor.Guides = null;
        if (_stage.IsMouseCaptured) _stage.ReleaseMouseCapture();
        if (reverted)
            SelectElements(selection.Where(i => i >= 0 && i < Editor.Items.Count).Select(i => Editor.Items[i]).ToArray());
        UpdateUndoButtons();
        ElementsChanged();
        Editor.InvalidateVisual();
        return true;
    }

    private static bool IsEmptySource(BitmapSource image)
    {
        if (image.Format != PixelFormats.Bgra32 && image.Format != PixelFormats.Pbgra32) return false;
        var stride = image.PixelWidth * 4;
        var rows = Math.Min(32, image.PixelHeight);
        var buffer = new byte[stride * rows];
        for (var y = 0; y < image.PixelHeight; y += rows)
        {
            var count = Math.Min(rows, image.PixelHeight - y);
            image.CopyPixels(new Int32Rect(0, y, image.PixelWidth, count), buffer, stride, 0);
            for (var i = 3; i < count * stride; i += 4) if (buffer[i] != 0) return false;
        }
        return true;
    }

    /// <summary>Where that picture is on the canvas (tests).</summary>
    public Rect PictureRect => Target?.Rect ?? Rect.Empty;

    public double PictureAngle => Target?.Rotation ?? 0;

    private ImageAdjust _adjust => Target?.Adjust ?? new ImageAdjust();

    private State CurrentState() => new(_baseImage, Editor.Items.OfType<ImageAnnotation>()
        .SelectMany(picture => new[] { picture.Image, picture.Origin }).OfType<BitmapSource>().Distinct().ToList());

    public bool HasImage => _hasImage;

    public string? FilePath => _path;

    /// <summary>Edited since the last save / copy / pin.</summary>
    public bool IsDirty => _hasImage && (_unsavedNew || _history.ChangeCount != _savedChange || _adjustPending);

    private protected override bool KeysBelongToUi =>
        Keyboard.FocusedElement is TextBox box && !ReferenceEquals(box, TextEditor) && !ReferenceEquals(box, WatermarkEditor);

    // ------------------------------------------------------------------ panel

    private static TextBlock Label(string text, double size = 12)
    {
        var label = new TextBlock { Text = text, FontSize = size, VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, Theme.Key(0xFFA8A8A8));
        return label;
    }

    /// <summary>A switch that looks like the panel's buttons (blue while on).</summary>
    private static ToggleButton TextToggle(string text, string tip) => new()
    {
        Content = text,
        ToolTip = tip,
        Style = (Style)Application.Current.FindResource("FooterToggle"),
        MinWidth = 0,
        Height = 30,
        Padding = new Thickness(8, 0, 8, 0),
        Margin = new Thickness(0, 0, 6, 6)
    };

    private static Button TextButton(string text, string tip, Action click)
    {
        var button = new Button
        {
            Content = text,
            ToolTip = tip,
            Style = (Style)Application.Current.FindResource("FooterButton"),
            MinWidth = 0,
            Height = 30,
            Padding = new Thickness(8, 0, 8, 0),
            Margin = new Thickness(0, 0, 6, 6)
        };
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>A panel section: its title with a fold button on the left (remembered), its controls below; Tag = the controls.</summary>
    private static Border Section(string title, Button? reset, params UIElement[] children)
    {
        var stack = new StackPanel();
        var heading = new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        heading.SetResourceReference(TextBlock.ForegroundProperty, Theme.Key(0xFFE6E6E6));
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8), LastChildFill = true };
        var body = new StackPanel();
        var turn = new RotateTransform(0);
        var fold = new Button
        {
            Style = (Style)Application.Current.FindResource("ChevronButton"),
            Width = 18,
            Height = 20,
            Margin = new Thickness(-4, 0, 4, 0),
            ToolTip = "收起 / 展开",
            Content = new System.Windows.Shapes.Path
            {
                Style = (Style)Application.Current.FindResource("IconPath"),
                Data = (Geometry)Application.Current.FindResource("IconChevron"),
                Width = 10,
                Height = 10,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = turn
            }
        };
        void Show(bool folded, bool animate)
        {
            body.Visibility = folded ? Visibility.Collapsed : Visibility.Visible;
            header.Margin = new Thickness(0, 0, 0, folded ? 0 : 8);
            var angle = folded ? -90.0 : 0.0;
            if (animate)
            {
                turn.BeginAnimation(RotateTransform.AngleProperty, new System.Windows.Media.Animation.DoubleAnimation(angle, Motion.Bar));
                if (!folded)
                {
                    body.Opacity = 0;
                    Motion.PopIn(body, fromAbove: true, duration: Motion.Bar);
                }
            }
            else
            {
                turn.Angle = angle;
            }
        }

        var foldedNames = ToolbarCatalog.Set(App.Config?.EditorFoldedSections);
        Show(foldedNames.Contains(title), animate: false);
        fold.Click += (_, _) =>
        {
            var names = ToolbarCatalog.Set(App.Config.EditorFoldedSections);
            var folded = !names.Remove(title);
            if (folded)
            {
                names.Add(title);
            }

            App.Config.EditorFoldedSections = string.Join(",", names);
            App.Config.Save();
            Show(folded, animate: true);
        };
        DockPanel.SetDock(fold, Dock.Left);
        header.Children.Add(fold);
        if (reset != null)
        {
            reset.Height = 24;
            reset.FontSize = 11.5;
            reset.Margin = new Thickness(0);
            DockPanel.SetDock(reset, Dock.Right);
            header.Children.Add(reset);
        }

        header.Children.Add(heading);
        stack.Children.Add(header);
        foreach (var child in children)
        {
            body.Children.Add(child);
        }

        stack.Children.Add(body);
        var card = new Border { Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 8), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Child = stack, Tag = body };
        card.SetResourceReference(Border.BackgroundProperty, Theme.Key(0xFF222222));
        card.SetResourceReference(Border.BorderBrushProperty, Theme.Key(0x14FFFFFF));
        return card;
    }

    private FrameworkElement BuildPanel()
    {
        foreach (var box in new[] { _widthBox, _heightBox })
        {
            box.Style = (Style)Application.Current.FindResource("InputBox");
            InputMethod.SetIsInputMethodEnabled(box, false); // numbers only
            box.Width = 60;
            box.Padding = new Thickness(6, 4, 6, 4);
            box.PreviewKeyDown += (_, e) =>
            {
                if (AnnotationOps.RealKey(e) == Key.Enter)
                {
                    ApplyTypedSize();
                    e.Handled = true;
                }
                else if (AnnotationOps.RealKey(e) == Key.Escape)
                {
                    RefreshPanel();
                    ReclaimKeyboard();
                    e.Handled = true;
                }
            };
        }

        _widthBox.TextChanged += (_, _) => KeepRatio(_widthBox);
        _heightBox.TextChanged += (_, _) => KeepRatio(_heightBox);
        _keepRatio.SetResourceReference(ForegroundProperty, Theme.Key(0xFFD8D8D8));
        _snapMoves.SetResourceReference(ForegroundProperty, Theme.Key(0xFFD8D8D8));
        _snapMoves.IsChecked = App.Config.EditorSnap;
        _snapMoves.Click += (_, _) =>
        {
            App.Config.EditorSnap = _snapMoves.IsChecked == true;
            App.Config.Save();
        };
        var sizeRow = new StackPanel { Orientation = Orientation.Horizontal };
        sizeRow.Children.Add(_widthBox);
        sizeRow.Children.Add(new TextBlock { Text = "×", Margin = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.Gray });
        sizeRow.Children.Add(_heightBox);
        var applySize = TextButton("应用", "改变画布尺寸：内容居中不缩放，多出的地方透明（图片本身的大小：选中图片拖它的调节框）", ApplyTypedSize);
        applySize.Margin = new Thickness(8, 0, 0, 0);
        sizeRow.Children.Add(applySize);

        var turnRow = new WrapPanel();
        turnRow.Children.Add(TextButton("左转 90°", "逆时针旋转 90°", () => Turn(false)));
        turnRow.Children.Add(TextButton("右转 90°", "顺时针旋转 90°", () => Turn(true)));
        turnRow.Children.Add(TextButton("水平镜像", "左右翻转", () => Flip(true)));
        turnRow.Children.Add(TextButton("垂直镜像", "上下翻转", () => Flip(false)));
        _angle.ValueChanged += (_, _) => PreviewAngle();
        var angleRow = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
        var angleLabel = Label("角度");
        angleLabel.Margin = new Thickness(0, 0, 8, 0);
        DockPanel.SetDock(angleLabel, Dock.Left);
        DockPanel.SetDock(_angleValue, Dock.Right);
        _angleValue.SetResourceReference(TextBlock.ForegroundProperty, Theme.Key(0xFFC8C8C8));
        _angleValue.Text = "0°";
        angleRow.Children.Add(angleLabel);
        angleRow.Children.Add(_angleValue);
        angleRow.Children.Add(_angle);
        var applyAngle = TextButton("应用角度", "转动选中的图片（没选中时是第一张）；画布不变，批注不受影响", ApplyAngle);
        applyAngle.Margin = new Thickness(0, 6, 0, 0);
        applyAngle.HorizontalAlignment = HorizontalAlignment.Left;

        var cutRow = new WrapPanel();
        cutRow.Children.Add(TextButton("矩形裁切", "把画布裁成拖出的区域（图片和批注保持可编辑）", () => StartSession(EditorOverlayMode.Crop)));
        cutRow.Children.Add(TextButton("路径裁切", "沿手绘路径抠选中的图片，路径外变透明", () => StartSession(EditorOverlayMode.Path)));
        cutRow.Children.Add(TextButton("梯形校正", "先选中元素：拖动四个角对准倾斜的矩形，校正为正矩形", () => StartSession(EditorOverlayMode.Keystone)));
        cutRow.Children.Add(TextButton("网格形变", "先选中元素：像 PS 的变形，单击交叉拆分网格，拖动交点、边角和手柄弯曲", () => StartSession(EditorOverlayMode.Mesh)));

        var colour = new StackPanel();
        colour.Children.Add(AdjustSlider("亮度", "Brightness", -100, 100, 0));
        colour.Children.Add(AdjustSlider("对比度", "Contrast", -100, 100, 0));
        colour.Children.Add(AdjustSlider("饱和度", "Saturation", -100, 100, 0));
        colour.Children.Add(AdjustSlider("色相", "Hue", -180, 180, 0));
        colour.Children.Add(AdjustSlider("色温", "Temperature", -100, 100, 0));
        colour.Children.Add(AdjustSlider("锐化", "Sharpen", 0, 100, 0));
        colour.Children.Add(AdjustSlider("模糊", "Blur", 0, 20, 0));
        colour.Children.Add(AdjustSlider("透明度", "Opacity", 0, 100, 100));
        var toggles = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) }; // the same size and spacing as the other button rows
        _invert.Click += (_, _) => AdjustChanged();
        toggles.Children.Add(_invert);
        toggles.Children.Add(TextButton("曲线…", "打开曲线表调整明暗", OpenCurves));
        toggles.Children.Add(TextButton("一键增强", "自动拉开明暗、稍加饱和度（调色的曲线里可以再改；Ctrl+Z 撤销）", AutoEnhance));
        colour.Children.Add(toggles);

        Button Reset(EditGroup group, string tip)
        {
            var button = TextButton("重置", tip, () => ResetGroup(group));
            _resetButtons[group] = button;
            return button;
        }

        var stack = new StackPanel { Margin = new Thickness(10) };
        var fitContent = TextButton("适应内容", "画布正好包住所有图片和批注（拖出画布的部分也收进来），四周留出边距", () => FitCanvasToContent(FitMargin));
        fitContent.Margin = new Thickness(0, 0, 8, 0);
        _fitMargin.Style = (Style)Application.Current.FindResource("InputBox");
        InputMethod.SetIsInputMethodEnabled(_fitMargin, false);
        _fitMargin.Width = 44;
        _fitMargin.Padding = new Thickness(4, 3, 4, 3);
        _fitMargin.Text = Math.Clamp(App.Config.EditorFitMargin, 0, 500).ToString(CultureInfo.InvariantCulture);
        _fitMargin.ToolTip = "适应内容时四周留出的边距（像素）";
        var fitRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        fitRow.Children.Add(fitContent);
        var marginLabel = Label("边距");
        marginLabel.Margin = new Thickness(0, 0, 6, 0);
        fitRow.Children.Add(marginLabel);
        fitRow.Children.Add(_fitMargin);
        fitRow.Children.Add(Label(" px"));
        stack.Children.Add(Section("画布与尺寸", Reset(EditGroup.Size, "回到改尺寸之前（之后做过其他图片操作时不可用，可用 Ctrl+Z 撤销）"), sizeRow, new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0), Children = { _keepRatio, _snapMoves } }, fitRow, BackgroundRow()));
        _radiusRow = StyleSlider("圆角", "Radius", 0, 120);
        _shadowRow = StyleSlider("阴影", "Shadow", 0, 60);
        _borderRow = StyleSlider("描边", "Border", 0, 24);
        _borderColorRow = BorderColorRow();
        _opacityRow = StyleSlider("透明度", "Opacity", 0, 100);
        _styleSliders["Opacity"].Slider.Minimum = 5;
        _lockOriginalSwitch = new ToggleButton { Style = (Style)FindResource("PlateToggle"), IsChecked = _lockOriginalImage,
            ToolTip = "保护最初打开的图片，不能拖动、变形、擦除或删除；新增图片和批注仍可编辑" };
        // The lock icon (a white mask, coloured by its background) shows only while the picture is protected.
        _lockBody = new System.Windows.Shapes.Rectangle
        {
            Width = 13,
            Height = 13,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 5, 0),
            Fill = new ImageBrush(new BitmapImage(new Uri("pack://application:,,,/Markshot;component/Assets/Icons/lock.png")))
            {
                Stretch = Stretch.Uniform
            }
        };
        _lockBody.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, Theme.Key(0xFF4C8DFF));
        _lockBody.OpacityMask = new ImageBrush(new BitmapImage(new Uri("pack://application:,,,/Markshot;component/Assets/Icons/lock.png")))
        {
            Stretch = Stretch.Uniform
        };
        _lockOriginalSwitch.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { _lockBody, new TextBlock { Text = "锁定原始图片", VerticalAlignment = VerticalAlignment.Center } }
        };
        ShowLockIcon(_lockOriginalImage);
        _lockOriginalSwitch.Click += (_, _) => SetOriginalLock(_lockOriginalSwitch.IsChecked == true);
        _lockOriginalRow = new StackPanel { Margin = new Thickness(0, 0, 0, 10), Children = { _lockOriginalSwitch } };
        _styleSection = Section("元素样式", null, _lockOriginalRow, _radiusRow, _shadowRow, _borderRow, _borderColorRow, _opacityRow);
        // Always there (it rests while no picture is selected); 裁切与变形 takes its old place at the top.
        ((UIElement)_styleSection.Tag).IsEnabled = false;
        stack.Children.Add(Section("裁切与变形", Reset(EditGroup.Cut, "回到裁切 / 变形之前（之后做过其他图片操作时不可用，可用 Ctrl+Z 撤销）"), cutRow));
        stack.Children.Add(Section("旋转与镜像", Reset(EditGroup.Turn, "回到旋转 / 镜像之前（之后做过其他图片操作时不可用，可用 Ctrl+Z 撤销）"), turnRow));
        stack.Children.Add(_styleSection);
        _adjustReset = TextButton("重置", "调色恢复默认", ResetAdjust);
        stack.Children.Add(Section("调色", _adjustReset, colour));
        stack.Children.Add(Section("抠色与替换颜色", null, KeyColorRows()));
        var resetAll = TextButton("重置所有修改", "回到打开时的样子（图片和批注；可用 Ctrl+Z 撤销）", ResetAll);
        _resetAllButton = resetAll;
        resetAll.HorizontalAlignment = HorizontalAlignment.Stretch;
        resetAll.Margin = new Thickness(0, 0, 4, 0);
        var clearImage = TextButton("清空图片", "关掉这张图片，回到空的编辑器（没保存的修改会先询问）", () => ClearDocument());
        clearImage.HorizontalAlignment = HorizontalAlignment.Stretch;
        clearImage.Margin = new Thickness(4, 0, 0, 0);
        var footerRow = new Grid();
        footerRow.ColumnDefinitions.Add(new ColumnDefinition());
        footerRow.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(clearImage, 1);
        footerRow.Children.Add(resetAll);
        footerRow.Children.Add(clearImage);
        UiScale.Attach(stack);
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = stack };
        _panelStack = stack;
        // 重置所有修改 stays at the bottom of the panel, never scrolled out of sight.
        var footer = new Border { Padding = new Thickness(10, 8, 10, 10), BorderThickness = new Thickness(0, 1, 0, 0), Child = footerRow };
        footer.SetResourceReference(Border.BorderBrushProperty, Theme.Key(0x14FFFFFF));
        UiScale.Attach(footer);
        _resetAllFooter = footer;
        var column = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(footer, Dock.Bottom);
        column.Children.Add(footer);
        column.Children.Add(scroll);
        var frame = new Border { Width = 262, BorderThickness = new Thickness(1, 0, 0, 0), Child = column };
        _panel = frame;
        frame.SetResourceReference(Border.BackgroundProperty, Theme.Key(0xFF151515));
        frame.SetResourceReference(Border.BorderBrushProperty, Theme.Key(0x14FFFFFF));
        _panelWidth = () => frame.Width = 262 * UiScale.Factor;
        UiScale.Changed += _panelWidth;
        frame.Width = 262 * UiScale.Factor;
        return frame;
    }

    private int FitMargin => int.TryParse(_fitMargin.Text.Trim(), out var margin) ? Math.Clamp(margin, 0, 500) : 0;

    /// <summary>画布背景: 透明 / 白 / 黑 / 自选 (it is the canvas bitmap's colour: undo, sizes and saving follow by themselves).</summary>
    private FrameworkElement BackgroundRow()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (key, label) in new[] { ("Transparent", "透明"), ("White", "白"), ("Black", "黑"), ("Custom", "自选") })
        {
            var button = new RadioButton { Content = label, GroupName = "CanvasBackground" + GetHashCode(), Style = (Style)Application.Current.FindResource("SegmentRadio") };
            button.Click += (_, _) => BackgroundClicked(key);
            _backgroundButtons[key] = button;
            row.Children.Add(button);
        }

        var plate = new Border { CornerRadius = new CornerRadius(5), Padding = new Thickness(2), Child = row, HorizontalAlignment = HorizontalAlignment.Left };
        plate.SetResourceReference(Border.BackgroundProperty, Theme.Key(0xFF2A2A2A));
        var line = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var label2 = Label("背景");
        label2.Width = 32;
        label2.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(label2, Dock.Left);
        line.Children.Add(label2);
        line.Children.Add(plate);
        line.ToolTip = "画布的底色。存 JPG 时用它垫底（透明时垫白色）";
        return line;
    }

    private void BackgroundClicked(string key)
    {
        if (_syncingControls)
        {
            return;
        }

        Color? color = key switch
        {
            "Transparent" => Colors.Transparent,
            "White" => Colors.White,
            "Black" => Colors.Black,
            _ => null
        };
        if (color == null)
        {
            var current = CanvasColor;
            var picker = new ColorPickerWindow(current.A == 0 ? Colors.White : current) { Owner = this };
            picker.ShowDialog();
            if (!picker.Accepted)
            {
                RefreshPanel(); // back to the colour it has
                return;
            }

            color = Color.FromRgb(picker.SelectedColor.R, picker.SelectedColor.G, picker.SelectedColor.B);
        }

        SetBackground(color.Value);
    }

    /// <summary>The canvas' background colour (transparent when it has none).</summary>
    public Color CanvasColor
    {
        get
        {
            var pixel = new byte[4];
            new FormatConvertedBitmap(_baseImage, PixelFormats.Bgra32, null, 0).CopyPixels(new Int32Rect(0, 0, 1, 1), pixel, 4, 0);
            return pixel[3] == 0 ? Colors.Transparent : Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
        }
    }

    private BitmapSource CanvasFill(int width, int height)
    {
        var color = CanvasColor;
        return color.A == 0 ? ImageOps.Blank(width, height) : ImageOps.Solid(width, height, color);
    }

    /// <summary>画布背景 (one undo step).</summary>
    public void SetBackground(Color color)
    {
        if (!_hasImage || CanvasColor == color || (color.A == 0 && CanvasColor.A == 0))
        {
            RefreshPanel();
            return;
        }

        _textEditor.Commit();
        BakeAdjust();
        _history.Checkpoint(Editor.Items);
        SetBitmap(color.A == 0 ? ImageOps.Blank(_baseImage.PixelWidth, _baseImage.PixelHeight) : ImageOps.Solid(_baseImage.PixelWidth, _baseImage.PixelHeight, color));
        UpdateUndoButtons();
        RefreshPanel();
    }

    /// <summary>The selected pictures (a 多选 of pictures counts): what 元素样式's shadow / outline change.</summary>
    private List<ImageAnnotation> StyledPictures => SelectedElements.OfType<ImageAnnotation>().ToList();

    /// <summary>Everything 元素样式 can change: pictures, shapes, lines, text … (not the watermark or 抠除 holes).</summary>
    private List<Annotation> StyledElements => SelectedElements.Where(item => item is not (WatermarkAnnotation or CutoutAnnotation)).ToList();

    /// <summary>Rounded corners: a picture (not a free shape) or a rectangle.</summary>
    private static bool HasCorners(Annotation item) => item is ImageAnnotation { IsShaped: false } or RectAnnotation;

    /// <summary>A row applies to every selected element (others have it their own way: it greys out).</summary>
    private bool StyleApplies(string key)
    {
        var elements = StyledElements;
        return elements.Count > 0 && key switch
        {
            "Radius" => elements.All(HasCorners),
            "Shadow" or "Border" => elements.All(item => item is ImageAnnotation), // a shape has its own stroke
            _ => true
        };
    }

    private FrameworkElement StyleSlider(string title, string key, double max, double maximum)
    {
        var slider = new Slider { Minimum = 0, Maximum = maximum, IsMoveToPointEnabled = true };
        var value = new TextBlock { FontSize = 12, Width = 34, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Text = "0" };
        value.SetResourceReference(TextBlock.ForegroundProperty, Theme.Key(0xFFC8C8C8));
        _styleSliders[key] = (slider, value);
        slider.ValueChanged += (_, _) =>
        {
            value.Text = Math.Round(slider.Value).ToString("0", CultureInfo.InvariantCulture);
            if (!_syncingControls)
            {
                SetPictureStyle(key, Math.Round(slider.Value));
            }
        };
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
        var label = Label(title);
        label.Width = 48;
        DockPanel.SetDock(label, Dock.Left);
        DockPanel.SetDock(value, Dock.Right);
        row.Children.Add(label);
        row.Children.Add(value);
        row.Children.Add(slider);
        return row;
    }

    private FrameworkElement BorderColorRow()
    {
        _borderSwatch.SetResourceReference(Border.BorderBrushProperty, Theme.Key(0x55FFFFFF));
        var button = new Button { Style = (Style)Application.Current.FindResource("FooterButton"), MinWidth = 0, Width = 44, Height = 26, Padding = new Thickness(0), Content = _borderSwatch, ToolTip = "描边颜色" };
        button.Click += (_, _) =>
        {
            if (StyledPictures.FirstOrDefault() is not { } first)
            {
                return;
            }

            var picker = new ColorPickerWindow(first.BorderColor) { Owner = this };
            picker.ShowDialog();
            if (picker.Accepted)
            {
                SetBorderColor(Color.FromRgb(picker.SelectedColor.R, picker.SelectedColor.G, picker.SelectedColor.B));
            }
        };
        var row = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        var label = Label("描边色");
        label.Width = 48;
        label.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(label, Dock.Left);
        row.Children.Add(label);
        button.HorizontalAlignment = HorizontalAlignment.Left;
        row.Children.Add(button);
        return row;
    }

    /// <summary>元素样式 of the selected pictures (a slider drag is one undo step).</summary>
    public void SetPictureStyle(string key, double value)
    {
        var elements = StyledElements;
        if (elements.Count == 0 || !StyleApplies(key))
        {
            return;
        }

        _history.CheckpointCoalesced(Editor.Items, (elements[0], "style", key));
        foreach (var element in elements)
        {
            switch (key, element)
            {
                case ("Opacity", _): element.Opacity = Math.Clamp(value / 100, 0.05, 1); break;
                case ("Radius", ImageAnnotation picture): picture.Radius = value; break;
                case ("Radius", RectAnnotation rect): rect.CornerRadius = value; break;
                case ("Shadow", ImageAnnotation picture): picture.ShadowSize = value; break;
                case ("Border", ImageAnnotation picture): picture.BorderWidth = value; break;
            }
        }

        UpdateUndoButtons();
        RebuildMosaics();
        Editor.InvalidateVisual();
    }

    public void SetBorderColor(Color color)
    {
        var pictures = StyledPictures;
        if (pictures.Count == 0)
        {
            return;
        }

        _history.Checkpoint(Editor.Items);
        foreach (var picture in pictures)
        {
            picture.BorderColor = color;
            if (picture.BorderWidth < 0.5)
            {
                picture.BorderWidth = 4; // a colour chosen: the outline shows
            }
        }

        UpdateUndoButtons();
        UpdateStylePanel();
        Editor.InvalidateVisual();
    }

    // ------------------------------------------------------------------ 抠色 / 替换颜色

    private Color _keyColor = Colors.White;
    private Color _replaceColor = Color.FromRgb(0xFF, 0x1E, 0x1E);
    private readonly Border _keySwatch = new() { Width = 26, Height = 16, CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1) };
    private readonly Border _replaceSwatch = new() { Width = 26, Height = 16, CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1) };
    private readonly Slider _keyTolerance = new() { Minimum = 0, Maximum = 100, Value = 25, IsMoveToPointEnabled = true };
    private ToggleButton? _keyPickButton;
    private bool _pickingKey;

    /// <summary>The colour to take out / replace (吸取 from the canvas or chosen), how close counts, and the two actions.</summary>
    private UIElement KeyColorRows()
    {
        var rows = new StackPanel();
        _keySwatch.Background = new SolidColorBrush(_keyColor);
        _replaceSwatch.Background = new SolidColorBrush(_replaceColor);
        _keyTolerance.ValueChanged += (_, _) => KeyPreviewChanged(); // the preview follows while dragging
        _keySwatch.SetResourceReference(Border.BorderBrushProperty, Theme.Key(0x55FFFFFF));
        _replaceSwatch.SetResourceReference(Border.BorderBrushProperty, Theme.Key(0x55FFFFFF));

        var pickRow = new WrapPanel();
        var keyButton = SwatchButton(_keySwatch, "选择要处理的颜色", color => KeyColor = color, () => _keyColor);
        _keyPickButton = TextToggle("吸取", "在画布上单击吸取要处理的颜色（Esc 取消）");
        _keyPickButton.Click += (_, _) => SetPickingKey(_keyPickButton.IsChecked == true);
        pickRow.Children.Add(LabeledRow("颜色", keyButton));
        pickRow.Children.Add(_keyPickButton);
        rows.Children.Add(pickRow);

        var value = new TextBlock { FontSize = 12, Width = 34, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Text = "25" };
        value.SetResourceReference(TextBlock.ForegroundProperty, Theme.Key(0xFFC8C8C8));
        _keyTolerance.ValueChanged += (_, _) => value.Text = Math.Round(_keyTolerance.Value).ToString("0", CultureInfo.InvariantCulture);
        var tolerance = new DockPanel { Margin = new Thickness(0, 2, 0, 6), ToolTip = "颜色相差多少以内算同一种颜色（边缘会柔和过渡）" };
        var label = Label("容差");
        label.Width = 48;
        DockPanel.SetDock(label, Dock.Left);
        DockPanel.SetDock(value, Dock.Right);
        tolerance.Children.Add(label);
        tolerance.Children.Add(value);
        tolerance.Children.Add(_keyTolerance);
        rows.Children.Add(tolerance);

        var actions = new WrapPanel();
        actions.Children.Add(TextButton("抠除颜色", "选中的图片里这种颜色变成透明（Ctrl+Z 撤销）", () => KeyOut()));
        actions.Children.Add(TextButton("替换为", "选中的图片里这种颜色换成右边的颜色，保留明暗（Ctrl+Z 撤销）", () => ReplaceKeyColor()));
        var replaceButton = SwatchButton(_replaceSwatch, "替换成的颜色", color => ReplaceColor = color, () => _replaceColor);
        replaceButton.Margin = new Thickness(0, 0, 6, 6);
        actions.Children.Add(replaceButton);
        rows.Children.Add(actions);
        return rows;
    }

    private FrameworkElement LabeledRow(string text, FrameworkElement control)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 6, 6) };
        var label = Label(text);
        label.Width = 48;
        label.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(label);
        row.Children.Add(control);
        return row;
    }

    private Button SwatchButton(Border swatch, string tip, Action<Color> chosen, Func<Color> current)
    {
        var button = new Button { Style = (Style)Application.Current.FindResource("FooterButton"), MinWidth = 0, Width = 44, Height = 30, Padding = new Thickness(0), Content = swatch, ToolTip = tip };
        button.Click += (_, _) =>
        {
            var picker = new ColorPickerWindow(current()) { Owner = this };
            picker.ShowDialog();
            if (picker.Accepted)
            {
                chosen(Color.FromRgb(picker.SelectedColor.R, picker.SelectedColor.G, picker.SelectedColor.B));
            }
        };
        return button;
    }

    /// <summary>The colour 抠除 / 替换 works on.</summary>
    public Color KeyColor
    {
        get => _keyColor;
        set
        {
            _keyColor = value;
            _keySwatch.Background = new SolidColorBrush(value);
            KeyPreviewChanged();
        }
    }

    /// <summary>The colour 替换为 puts in.</summary>
    public Color ReplaceColor
    {
        get => _replaceColor;
        set
        {
            _replaceColor = value;
            _replaceSwatch.Background = new SolidColorBrush(value);
            KeyPreviewChanged();
        }
    }

    public double KeyTolerance
    {
        get => _keyTolerance.Value;
        set => _keyTolerance.Value = value;
    }

    private void SetPickingKey(bool on)
    {
        _pickingKey = on && _hasImage;
        if (_keyPickButton != null)
        {
            _keyPickButton.IsChecked = _pickingKey;
        }

        // A cross over the whole canvas while picking (it wins over the pictures' and annotations' own cursors).
        _stage.Cursor = _pickingKey ? Cursors.Cross : null;
        _stage.ForceCursor = _pickingKey;
        if (_pickingKey)
        {
            Notice("在画布上单击要处理的颜色");
        }
    }

    /// <summary>吸取: the colour at a canvas point (pictures and annotations as they look).</summary>
    public void PickKeyAt(Point canvasPoint)
    {
        if (_keyPreview is { } preview)
        {
            // During a preview the picture shows the result: the colour comes from the picture as it was.
            var local = ToLocal(preview.Picture, canvasPoint);
            var x = (int)Math.Floor(local.X);
            var y = (int)Math.Floor(local.Y);
            if (x >= 0 && y >= 0 && x < preview.Proxy.PixelWidth && y < preview.Proxy.PixelHeight)
            {
                var pixel = new byte[4];
                new FormatConvertedBitmap(preview.Proxy, PixelFormats.Bgra32, null, 0).CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
                KeyColor = Color.FromRgb(pixel[2], pixel[1], pixel[0]);
                SetPickingKey(false);
                return;
            }
        }

        if (PenEyedropper.Sample(EyedropSource, canvasPoint) is { } color)
        {
            KeyColor = Color.FromRgb(color.R, color.G, color.B);
        }

        SetPickingKey(false);
    }

    /// <summary>抠除颜色 of the target picture: a live preview first (容差 and the colour follow), 应用 / 取消 under the canvas.</summary>
    public void KeyOut() => StartKeyPreview(replace: false);

    /// <summary>替换颜色 of the target picture: a live preview first, like 抠除颜色.</summary>
    public void ReplaceKeyColor() => StartKeyPreview(replace: true);

    private sealed record KeyPreviewState(ImageAnnotation Picture, BitmapSource Original, BitmapSource Proxy, bool Replace);

    private KeyPreviewState? _keyPreview;
    private Border? _keyBar;
    private TextBlock? _keyBarText;
    private readonly DispatcherTimer _keyTimer = new() { Interval = TimeSpan.FromMilliseconds(30) };

    /// <summary>A colour preview is showing (应用 / 取消 pending).</summary>
    public bool IsKeyPreviewing => _keyPreview != null;

    private void StartKeyPreview(bool replace)
    {
        if (_keyPreview is { } running)
        {
            _keyPreview = running with { Replace = replace }; // the other button: the same preview, the other action
            UpdateKeyBar();
            RefreshKeyPreview();
            return;
        }

        if (Target is not { Image: not null } picture)
        {
            Notice("先选中一张图片");
            return;
        }

        BakeAdjust();
        var original = picture.Image!;
        var side = Math.Max(original.PixelWidth, original.PixelHeight);
        // Big pictures preview on a copy of at most 1600 px (live while dragging 容差); 应用 works on the full size.
        var proxy = side <= 1600 ? original : ImageOps.Resize(original, Math.Max(1, original.PixelWidth * 1600 / side), Math.Max(1, original.PixelHeight * 1600 / side));
        _keyPreview = new KeyPreviewState(picture, original, proxy, replace);
        UpdateKeyBar();
        RefreshKeyPreview();
    }

    private void UpdateKeyBar()
    {
        if (_keyBar == null)
        {
            _keyBarText = new TextBlock { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
            _keyBarText.SetResourceReference(TextBlock.ForegroundProperty, Theme.Key(0xFFF0F0F0));
            var apply = new Button { Content = "应用", Style = (Style)Application.Current.FindResource("PrimaryButton"), MinWidth = 64, Height = 28, Margin = new Thickness(14, 0, 0, 0) };
            apply.Click += (_, _) => ApplyKeyPreview();
            var cancel = new Button { Content = "取消", Style = (Style)Application.Current.FindResource("FooterButton"), MinWidth = 64, Height = 28, Margin = new Thickness(8, 0, 0, 0) };
            cancel.Click += (_, _) => CancelKeyPreview();
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(_keyBarText);
            row.Children.Add(apply);
            row.Children.Add(cancel);
            _keyBar = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 64), // under the canvas, above the annotation bar
                Padding = new Thickness(14, 7, 8, 7),
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Child = row
            };
            _keyBar.SetResourceReference(Border.BackgroundProperty, "PanelBackground");
            _keyBar.SetResourceReference(Border.BorderBrushProperty, "PanelBorder");
            UiScale.Attach(_keyBar);
            ((Panel)_sessionBar.Parent).Children.Add(_keyBar);
            _keyTimer.Tick += (_, _) =>
            {
                _keyTimer.Stop();
                RefreshKeyPreview();
            };
        }

        _keyBarText!.Text = _keyPreview?.Replace == true
            ? "替换颜色预览：拖动右侧「容差」、换颜色或再吸取，效果实时显示。Enter 应用，Esc 取消"
            : "抠除颜色预览：拖动右侧「容差」、换颜色或再吸取，效果实时显示。Enter 应用，Esc 取消";
        if (_keyPreview != null)
        {
            if (_keyBar.Visibility != Visibility.Visible || Motion.IsHiding(_keyBar))
            {
                Motion.PopIn(_keyBar, fromAbove: false);
            }
        }
        else if (_keyBar.Visibility == Visibility.Visible)
        {
            Motion.PopOut(_keyBar, towardsAbove: false);
        }
    }

    /// <summary>The preview again with the current colour(s) and 容差.</summary>
    private void RefreshKeyPreview()
    {
        if (_keyPreview is not { } preview)
        {
            return;
        }

        preview.Picture.Image = preview.Replace
            ? ColorOps.Replace(preview.Proxy, _keyColor, _replaceColor, _keyTolerance.Value)
            : ColorOps.Key(preview.Proxy, _keyColor, _keyTolerance.Value);
        Editor.InvalidateVisual();
    }

    private void KeyPreviewChanged()
    {
        if (_keyPreview != null)
        {
            _keyTimer.Stop();
            _keyTimer.Start();
        }
    }

    /// <summary>应用: the full-size result, one undo step.</summary>
    public void ApplyKeyPreview()
    {
        if (_keyPreview is not { } preview)
        {
            return;
        }

        _keyTimer.Stop();
        _keyPreview = null;
        preview.Picture.Image = preview.Original;
        UpdateKeyBar();
        var key = _keyColor;
        var to = _replaceColor;
        var tolerance = _keyTolerance.Value;
        ColourStep(preview.Picture, image => preview.Replace ? ColorOps.Replace(image, key, to, tolerance) : ColorOps.Key(image, key, tolerance),
            preview.Replace ? "已替换颜色（Ctrl+Z 撤销）" : "已抠除该颜色（Ctrl+Z 撤销）");
    }

    /// <summary>取消: the picture as it was.</summary>
    public void CancelKeyPreview()
    {
        if (_keyPreview is not { } preview)
        {
            return;
        }

        _keyTimer.Stop();
        _keyPreview = null;
        preview.Picture.Image = preview.Original;
        UpdateKeyBar();
        Editor.InvalidateVisual();
    }

    private protected override void BeforeHistory() => CancelKeyPreview();

    private void ColourStep(ImageAnnotation picture, Func<BitmapSource, BitmapSource> change, string done)
    {
        if (!CanModifyElement(picture)) return;
        GeometryStep(EditGroup.Colour, () =>
        {
            Realize(picture);
            picture.Image = change(picture.Image!);
            picture.Origin = null; // the result is the new starting point for 调色
            picture.Adjust = null;
        });
        Notice(done);
    }

    /// <summary>元素样式 shows while pictures are selected, with the first one's values.</summary>
    private void UpdateStylePanel()
    {
        if (_styleSection == null)
        {
            return;
        }

        ApplyOriginalProtection();
        var first = StyledElements.FirstOrDefault();
        var controls = (UIElement)_styleSection.Tag;
        controls.IsEnabled = true; // the lock switch must remain usable when locking clears the original's selection
        controls.Opacity = 1;
        if (_lockOriginalSwitch != null)
        {
            _lockOriginalSwitch.IsChecked = _lockOriginalImage;
            _lockOriginalSwitch.IsEnabled = Editor.Items.OfType<ImageAnnotation>().Any(p => p.IsInitialImage);
            ShowLockIcon(_lockOriginalImage);
        }
        foreach (var row in new[] { _radiusRow, _shadowRow, _borderRow, _borderColorRow, _opacityRow })
        {
            if (row == null) continue;
            row.IsEnabled = first != null;
            row.Opacity = first == null ? 0.5 : 1;
        }
        var pictures = StyledPictures;
        // Rows come and go with the kind of element (the section eases to its new height); rows that do not suit
        // all the selected elements grey out.
        AnimateSectionHeight(_styleSection, () =>
        {
            _radiusRow!.Visibility = first == null || StyledElements.Any(HasCorners) ? Visibility.Visible : Visibility.Collapsed;
            var pictureRows = first == null || pictures.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            _shadowRow!.Visibility = pictureRows;
            _borderRow!.Visibility = pictureRows;
            _borderColorRow!.Visibility = pictureRows;
        });
        foreach (var (row, key) in new[] { (_radiusRow!, "Radius"), (_shadowRow!, "Shadow"), (_borderRow!, "Border"), (_borderColorRow!, "Border") })
        {
            var on = first != null && StyleApplies(key);
            row.IsEnabled = on;
            row.Opacity = on ? 1 : 0.4;
        }

        if (first == null)
        {
            return;
        }

        var firstPicture = pictures.FirstOrDefault();
        var syncingStyle = _syncingControls;
        _syncingControls = true;
        _styleSliders["Opacity"].Slider.Value = Math.Round(first.Opacity * 100);
        _styleSliders["Radius"].Slider.Value = first is RectAnnotation corner ? corner.CornerRadius : firstPicture?.Radius ?? 0;
        _syncingControls = syncingStyle;
        if (firstPicture == null)
        {
            return;
        }

        first = firstPicture;

        var syncing = _syncingControls;
        _syncingControls = true;
        _styleSliders["Radius"].Slider.Value = ((ImageAnnotation)first).Radius;
        _styleSliders["Shadow"].Slider.Value = ((ImageAnnotation)first).ShadowSize;
        _styleSliders["Border"].Slider.Value = ((ImageAnnotation)first).BorderWidth;
        _borderSwatch.Background = new SolidColorBrush(((ImageAnnotation)first).BorderColor);
        _syncingControls = syncing;
    }

    /// <summary>一键增强: the brightness stretched over the full range (through the curve), a touch more colour.</summary>
    public void AutoEnhance()
    {
        if (Target is not { Image: not null } picture)
        {
            return;
        }

        BakeAdjust();
        var levels = ImageOps.AutoLevels(picture.Origin ?? picture.Image!);
        if (levels == null)
        {
            Notice("这张图的明暗已经很充分，不需要增强");
            return;
        }

        var current = picture.Adjust ?? new ImageAdjust();
        SetAdjustAndControls(current with { Curve = levels, Saturation = current.Saturation == 0 ? 10 : current.Saturation });
        Notice("已自动增强（可在曲线里微调，Ctrl+Z 撤销）");
    }

    private FrameworkElement AdjustSlider(string title, string key, double min, double max, double start)
    {
        var slider = new Slider { Minimum = min, Maximum = max, Value = start, IsMoveToPointEnabled = true };
        var value = new TextBlock { FontSize = 12, Width = 34, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Text = start.ToString("0", CultureInfo.InvariantCulture) };
        value.SetResourceReference(TextBlock.ForegroundProperty, Theme.Key(0xFFC8C8C8));
        _sliders[key] = (slider, value);
        slider.ValueChanged += (_, _) =>
        {
            value.Text = Math.Round(slider.Value).ToString("0", CultureInfo.InvariantCulture);
            AdjustChanged();
        };
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
        var label = Label(title);
        label.Width = 48;
        DockPanel.SetDock(label, Dock.Left);
        DockPanel.SetDock(value, Dock.Right);
        row.Children.Add(label);
        row.Children.Add(value);
        row.Children.Add(slider);
        return row;
    }

    private FrameworkElement BuildStatusBar()
    {
        Button Small(string text, string tip, Action click)
        {
            var button = TextButton(text, tip, click);
            button.Height = 24;
            button.Margin = new Thickness(4, 0, 0, 0);
            button.FontSize = 11.5;
            return button;
        }

        _statusSize.SetResourceReference(TextBlock.ForegroundProperty, Theme.Key(0xFFA8A8A8));
        _statusZoom.SetResourceReference(TextBlock.ForegroundProperty, Theme.Key(0xFFC8C8C8));
        var bar = new DockPanel { Margin = new Thickness(10, 4, 10, 4) };
        var zoom = new StackPanel { Orientation = Orientation.Horizontal };
        zoom.Children.Add(Small("−", "缩小（Ctrl+-）", () => ZoomStep(1 / 1.25)));
        zoom.Children.Add(_statusZoom);
        zoom.Children.Add(Small("+", "放大（Ctrl++）", () => ZoomStep(1.25)));
        zoom.Children.Add(Small("适应", "适应窗口（Ctrl+0）", Fit));
        zoom.Children.Add(Small("100%", "实际大小（Ctrl+1）", () => SetZoom(1)));
        DockPanel.SetDock(zoom, Dock.Right);
        bar.Children.Add(zoom);
        DockPanel.SetDock(_statusSize, Dock.Left);
        bar.Children.Add(_statusSize);
        _statusHint.SetResourceReference(TextBlock.ForegroundProperty, Theme.Key(0xFF8A8A8A));
        bar.Children.Add(_statusHint);
        var frame = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = bar };
        frame.SetResourceReference(Border.BorderBrushProperty, Theme.Key(0x14FFFFFF));
        UiScale.Attach(bar);
        return frame;
    }

    private Border EmptyHint()
    {
        var open = new Button { Content = "打开图片…", Style = (Style)Application.Current.FindResource("PrimaryButton"), Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        open.Click += (_, _) => OpenDialog();
        var text = new TextBlock { Text = "把图片拖到这里，或点击打开", FontSize = 15, HorizontalAlignment = HorizontalAlignment.Center };
        text.SetResourceReference(TextBlock.ForegroundProperty, Theme.Key(0xFF9A9A9A));
        var formats = new TextBlock { Text = "PNG · JPEG · WebP · BMP · GIF · TIFF · ICO", FontSize = 12, Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        formats.SetResourceReference(TextBlock.ForegroundProperty, Theme.Key(0xFF6E6E6E));
        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(text);
        stack.Children.Add(formats);
        stack.Children.Add(open);
        UiScale.Attach(stack);
        return new Border { Child = stack, Background = Brushes.Transparent };
    }

    private void UpdateTitle() => Title = (_path != null ? Path.GetFileName(_path) + " - " : "") + "Markshot 图片编辑器  " + AppVersion.Display.Split('+')[0];

    /// <summary>Puts the current image's numbers into the controls.</summary>
    private void RefreshPanel()
    {
        _syncingControls = true;
        _widthBox.Text = _hasImage ? _baseImage.PixelWidth.ToString(CultureInfo.InvariantCulture) : "";
        _heightBox.Text = _hasImage ? _baseImage.PixelHeight.ToString(CultureInfo.InvariantCulture) : "";
        if (_anglePicture != null)
        {
            _anglePicture.Rotation = _angleBase; // a previewed angle that was not applied
            _anglePicture = null;
            Editor.InvalidateVisual();
        }

        _angle.Value = 0;
        _panelPicture = Target;
        _sliders["Brightness"].Slider.Value = _adjust.Brightness;
        _sliders["Contrast"].Slider.Value = _adjust.Contrast;
        _sliders["Saturation"].Slider.Value = _adjust.Saturation;
        _sliders["Opacity"].Slider.Value = _adjust.Opacity;
        _sliders["Hue"].Slider.Value = _adjust.Hue;
        _sliders["Temperature"].Slider.Value = _adjust.Temperature;
        _sliders["Sharpen"].Slider.Value = _adjust.Sharpen;
        _sliders["Blur"].Slider.Value = _adjust.Blur;
        _invert.IsChecked = _adjust.Invert;
        var background = CanvasColor;
        var named = background.A == 0 ? "Transparent" : background == Colors.White ? "White" : background == Colors.Black ? "Black" : "Custom";
        foreach (var (key, button) in _backgroundButtons)
        {
            button.IsChecked = key == named;
        }

        UpdateStylePanel();
        _syncingControls = false;
        _emptyHint.Visibility = _hasImage ? Visibility.Collapsed : Visibility.Visible;
        _checker.Visibility = _hasImage ? Visibility.Visible : Visibility.Collapsed;
        ImageHost.Visibility = _hasImage ? Visibility.Visible : Visibility.Collapsed;
        if (_panelStack != null)
        {
            // The controls rest without a picture; the panel itself still scrolls.
            _panelStack.IsEnabled = _hasImage;
            _resetAllFooter!.IsEnabled = _hasImage;
        }

        UpdateResetButtons();
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        _statusSize.Text = _hasImage ? $"画布 {_baseImage.PixelWidth} × {_baseImage.PixelHeight} 像素" + (_path != null ? "　·　" + _path : "") : "";
        _statusZoom.Text = $"{_zoom * 100:0}%";
    }

    // ------------------------------------------------------------------ zoom and pan

    /// <summary>Zooms keeping the picture point under <paramref name="anchor"/> (stage DIP; default: the middle of the view) in place.</summary>
    private void SetZoom(double zoom, Point? anchor = null)
    {
        var at = anchor ?? new Point(_stage.ActualWidth / 2, _stage.ActualHeight / 2);
        var before = _zoom;
        _zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        Editor.PictureScaling = _zoom >= 3 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality;
        var ratio = _zoom / before;
        _pan = new Point(at.X - (at.X - _pan.X) * ratio, at.Y - (at.Y - _pan.Y) * ratio);
        ApplyBounds();
        MoveTo(_pan);
        _textEditor.Refresh();
        var pointer = Mouse.GetPosition(ImageHost);
        UpdateCursor(new Point(pointer.X / _zoom, pointer.Y / _zoom));
        if (_overlay != null)
        {
            _overlay.Zoom = _zoom;
            _overlay.InvalidateVisual();
        }

        UpdateStatus();
    }

    private void ZoomStep(double factor) => SetZoom(_zoom * factor);

    /// <summary>
    /// Fits the picture into the view and puts it in the middle (F). A very long one fits its short
    /// side and starts at its top.
    /// </summary>
    public void Fit()
    {
        if (!_hasImage || _stage.ActualWidth <= 0)
        {
            return;
        }

        var width = Math.Max(50, _stage.ActualWidth - 40);
        var height = Math.Max(50, _stage.ActualHeight - 40);
        double w = _baseImage.PixelWidth, h = _baseImage.PixelHeight;
        var tall = Math.Max(h / w, w / h) > 3;
        var fit = tall ? Math.Max(width / w, height / h) : Math.Min(width / w, height / h);
        _firstFit = false;
        SetZoom(Math.Min(1, fit));
        Center();
        if (tall)
        {
            // A long screenshot starts at its beginning.
            MoveTo(new Point(w * _zoom > _stage.ActualWidth ? 20 : _pan.X, h * _zoom > _stage.ActualHeight ? 20 : _pan.Y));
        }
    }

    /// <summary>
    /// F: back to fitted and in the middle with a short glide (zoom and place eased together, ~180 ms) — after the
    /// canvas was dragged away the jump in one frame lost the eye.
    /// </summary>
    public void FitAnimated()
    {
        if (!_hasImage || _stage.ActualWidth <= 0)
        {
            return;
        }

        var (fromZoom, fromPan) = (_zoom, _pan);
        Fit();
        var (toZoom, toPan) = (_zoom, _pan);
        if (Math.Abs(toZoom - fromZoom) < 1e-4 && (toPan - fromPan).Length < 1)
        {
            return;
        }

        // back to where it was, then on to the fitted view frame by frame
        SetZoom(fromZoom);
        MoveTo(fromPan);
        _fitClock.Restart();
        _fitFrom = (fromZoom, fromPan);
        _fitTo = (toZoom, toPan);
        if (!_fitting)
        {
            _fitting = true;
            CompositionTarget.Rendering += FitFrame;
        }
    }

    private readonly System.Diagnostics.Stopwatch _fitClock = new();
    private (double Zoom, Point Pan) _fitFrom, _fitTo;
    private bool _fitting;
    private const double FitMs = 180;

    private void FitFrame(object? sender, EventArgs e)
    {
        var t = Math.Min(1, _fitClock.Elapsed.TotalMilliseconds / FitMs);
        var eased = 1 - Math.Pow(1 - t, 3); // ease out
        // the zoom moves evenly to the eye (geometric), the place in step with it
        var zoom = _fitFrom.Zoom * Math.Pow(_fitTo.Zoom / _fitFrom.Zoom, eased);
        var pan = new Point(_fitFrom.Pan.X + (_fitTo.Pan.X - _fitFrom.Pan.X) * eased, _fitFrom.Pan.Y + (_fitTo.Pan.Y - _fitFrom.Pan.Y) * eased);
        SetZoom(zoom);
        MoveTo(pan);
        if (t >= 1 || !IsLoaded)
        {
            CompositionTarget.Rendering -= FitFrame;
            _fitting = false;
        }
    }

    /// <summary>The picture in the middle of the view at the current zoom.</summary>
    public void Center() =>
        MoveTo(new Point((_stage.ActualWidth - _baseImage.PixelWidth * _zoom) / 2, (_stage.ActualHeight - _baseImage.PixelHeight * _zoom) / 2));

    /// <summary>Puts the picture's corner at <paramref name="position"/>; a part of it always stays in view.</summary>
    private void MoveTo(Point position)
    {
        const double keep = 48;
        double w = _baseImage.PixelWidth * _zoom, h = _baseImage.PixelHeight * _zoom;
        _pan = new Point(
            Math.Clamp(position.X, Math.Min(0, keep - w), Math.Max(0, _stage.ActualWidth - keep)),
            Math.Clamp(position.Y, Math.Min(0, keep - h), Math.Max(0, _stage.ActualHeight - keep)));
        Canvas.SetLeft(RootGrid, Math.Round(_pan.X));
        Canvas.SetTop(RootGrid, Math.Round(_pan.Y));
        Dispatcher.BeginInvoke(new Action(PlaceCropSize), DispatcherPriority.Render);
        var visible = Rect.Intersect(new Rect(Math.Round(_pan.X), Math.Round(_pan.Y), w, h), new Rect(0, 0, _stage.ActualWidth, _stage.ActualHeight));
        if (visible.IsEmpty)
        {
            _checker.Width = _checker.Height = 0;
            return;
        }

        Canvas.SetLeft(_checker, visible.X);
        Canvas.SetTop(_checker, visible.Y);
        _checker.Width = visible.Width;
        _checker.Height = visible.Height;
    }

    private const double MaxZoom = 32;

    // ------------------------------------------------------------------ the floating annotation bar

    private void PlaceToolbar()
    {
        double width = Toolbar.ActualWidth, height = Toolbar.ActualHeight, areaWidth = _toolbarLayer.ActualWidth, areaHeight = _toolbarLayer.ActualHeight;
        if (areaWidth <= 0 || width <= 0)
        {
            return;
        }

        Canvas.SetLeft(Toolbar, Math.Round(Math.Clamp(_toolbarAnchor.X * areaWidth - width / 2, 4, Math.Max(4, areaWidth - width - 4))));
        Canvas.SetTop(Toolbar, Math.Round(Math.Clamp(areaHeight - _toolbarAnchor.Y - height, 4, Math.Max(4, areaHeight - height - 4))));
    }

    /// <summary>Dragged by its grip: it keeps that place (also when the window is resized or the settings row opens).</summary>
    private void RememberToolbarPlace()
    {
        var areaWidth = Math.Max(1, _toolbarLayer.ActualWidth);
        var left = Canvas.GetLeft(Toolbar);
        var top = Canvas.GetTop(Toolbar);
        _toolbarAnchor = new Point((left + Toolbar.ActualWidth / 2) / areaWidth, _toolbarLayer.ActualHeight - top - Toolbar.ActualHeight);
        PlaceToolbar();
    }

    /// <summary>Where the floating bar is (tests).</summary>
    public Rect ToolbarBounds => new(Canvas.GetLeft(Toolbar), Canvas.GetTop(Toolbar), Toolbar.ActualWidth, Toolbar.ActualHeight);

    public Size ToolbarArea => new(_toolbarLayer.ActualWidth, _toolbarLayer.ActualHeight);

    // ------------------------------------------------------------------ the status bar: what works now

    /// <summary>The keys and mouse actions for what is going on (tool, selection, a crop …).</summary>
    public string Hint => _statusHint.Text;

    private void UpdateHint()
    {
        if (Environment.TickCount64 < _noticeUntil)
        {
            return; // a short notice is on show
        }

        const string view = "滚轮缩放 · 中键拖动画布 · F 适应窗口";
        string text;
        if (!_hasImage)
        {
            text = "打开或拖入一张图片（已有图片时，拖入的图片会作为元素加入）";
        }
        else if (_overlay != null)
        {
            text = _overlay.Mode switch
            {
                EditorOverlayMode.Crop => "拖出保留区域 · 拖边角调整 · 拖框内移动",
                EditorOverlayMode.Path => "按住沿边缘画一圈 · Shift 直线段",
                EditorOverlayMode.Transform => "拖四角等比缩放（Shift 自由）· 框边外拖动旋转（Shift 15°）· 点击远处应用",
                EditorOverlayMode.Mesh => _overlay.WarpSplit
                    ? "拖动图片带动最近的交点 · 拖交点 / 边角移动 · 拖蓝色手柄弯曲边线"
                    : "单击图片交叉拆分一次（虚线预览位置），之后只需拖动",
                _ => "拖四个角对准倾斜的矩形"
            } + " · Enter 应用 · Esc 取消 · " + view;
        }
        else if (_textEditor.IsActive)
        {
            text = "输入文字 · Enter 完成 · Shift+Enter 换行 · Alt+滚轮 字号 · Ctrl+B 粗体 · Esc 完成";
        }
        else if (_polyline != null)
        {
            text = "单击放拐点 · 双击 / Enter / 右键结束 · Backspace 撤回 · Shift 45° · Esc 放弃";
        }
        else if (_pendingPaste != null && ReferenceEquals(_selected, _pendingPaste))
        {
            text = "粘贴中：拖动摆放 · 拖手柄缩放 / 旋转 · Enter 或点击空白处完成 · Esc 取消粘贴";
        }
        else if (_group.Count > 1)
        {
            text = $"已选 {_group.Count} 个元素 · 拖框内移动 · 拖手柄缩放 · 拖弧形箭头旋转 · Ctrl+C 复制 · Shift 加选 / Ctrl 减选";
        }
        else if (_selected != null)
        {
            text = "拖动移动 · 拖手柄缩放 / 旋转 · Alt+滚轮 大小 · Ctrl+滚轮 透明度 · Ctrl+C / V 复制粘贴 · Delete 删除 · Esc 取消选择";
        }
        else
        {
            text = _tool switch
            {
                AnnotationTool.Rectangle or AnnotationTool.Ellipse => "拖动绘制 · Shift 正方形 / 圆 · Ctrl 圆角 · 按住空格移动 · Alt+滚轮 线宽 · Tab 换样式",
                AnnotationTool.Arrow or AnnotationTool.Line => "拖动绘制 · Shift 45° · E 旋转 · 按住空格移动 · Alt+滚轮 粗细 · Tab 箭头 / 直线",
                AnnotationTool.Polyline => "单击放第一个点 · 也可拖出一段 · Alt+滚轮 粗细",
                AnnotationTool.Pen or AnnotationTool.Highlighter => "拖动书写 · 按住 Alt 单击吸色 · Shift 直线 · Alt+滚轮 笔刷大小 · Shift+滚轮 软边 · Ctrl+滚轮 透明度 · Tab 画笔 / 荧光笔",
                AnnotationTool.Mosaic => "拖出打码区域 · Alt+滚轮 程度 · Tab 画笔马赛克",
                AnnotationTool.Spotlight => "拖出聚焦区域：里面保持原样，外面变暗 · Shift 方形 · Alt 从中心 · Tab 序号",
                AnnotationTool.MosaicBrush => "涂抹打码 · Shift 直线 · Alt+滚轮 笔刷大小 · Tab 区域马赛克",
                AnnotationTool.Text => "双击空白处新建文字 · 单击已有文字编辑 · 拖动移动 · Alt+滚轮 字号",
                AnnotationTool.Watermark => "拖动移动水印 · 双击修改文字 · Alt+滚轮 字号",
                AnnotationTool.Number => "单击放序号 · Alt+滚轮 大小",
                AnnotationTool.Eraser => "拖动擦掉批注 · Alt+滚轮 橡皮大小 · Ctrl+滚轮 擦除强度 · Tab 抠除",
                AnnotationTool.Cutout => "拖动把图片和批注一起擦成透明 · Alt+滚轮 大小 · Tab 擦除",
                _ => "选择：单击选中 · 空白处拖动框选 · Shift 加选 · Ctrl 减选 · Ctrl+A 全选 · 右键调整层级 · Ctrl+V 粘贴图片"
            } + " · " + view;
        }

        _statusHint.Text = text;
        _statusHint.ToolTip = text;
    }

    /// <summary>The picture's top-left corner on the stage (tests).</summary>
    public Point PanOffset => _pan;

    /// <summary>
    /// The wheel zooms at the mouse. With an element selected or a tool active, Alt + wheel is the
    /// element's / tool's size and Ctrl + wheel its opacity.
    /// </summary>
    private void Stage_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var modifiers = Keyboard.Modifiers;
        var drawing = _overlay == null && (_textEditor.IsActive || _selected != null || _tool is not (AnnotationTool.None or AnnotationTool.Select));
        if (drawing && (modifiers & (ModifierKeys.Alt | ModifierKeys.Control)) != 0)
        {
            OnMouseWheel(this, e);
            e.Handled = true;
            return;
        }

        if (_overlay == null && SoftnessWheel(e.Delta))
        {
            e.Handled = true;
            return;
        }

        ZoomAt(e.Delta, e.GetPosition(_stage));
        e.Handled = true;
    }

    /// <summary>One wheel notch of zoom at a point of the view.</summary>
    public void ZoomAt(int delta, Point at) => SetZoom(_zoom * (delta > 0 ? 1.1 : 1 / 1.1), at);

    private bool CanDrawFromCanvasMargin => _hasImage && _overlay == null && !_panning && !_pickingKey &&
        !_marqueeOn && !_groupMoving && IsDrawingToolActive;

    private void Stage_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        // The keyboard goes back to the canvas when it is clicked (the size boxes apply on Enter only).
        if (KeysBelongToUi && (Keyboard.FocusedElement as DependencyObject) != null)
        {
            ReclaimKeyboard();
        }

        if (e.ChangedButton == MouseButton.Middle)
        {
            BeginCanvasPan(e.GetPosition(_stage), left: false);
            e.Handled = true;
        }
    }

    private void Stage_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_panning && e.LeftButton == MouseButtonState.Pressed && Editor.Items.Any(item => item is MosaicAnnotation or MosaicBrushAnnotation))
        {
            FollowMosaics(); // a picture dragged under a mosaic: it shows what is under it now
        }

        if (!_panning)
        {
            return;
        }

        if (e.MiddleButton != MouseButtonState.Pressed)
        {
            EndPan(); // the release happened elsewhere
            return;
        }

        ContinueCanvasPan(e.GetPosition(_stage));
        e.Handled = true;
    }

    private void Stage_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_panning && e.ChangedButton == MouseButton.Middle)
        {
            EndPan();
            e.Handled = true;
        }
    }

    private void BeginCanvasPan(Point point, bool left = false)
    {
        Mouse.Captured?.ReleaseMouseCapture();
        _panning = true;
        _panStart = point;
        _panOrigin = _pan;
        _stage.CaptureMouse();
        Mouse.OverrideCursor = Cursors.SizeAll;
    }

    private void ContinueCanvasPan(Point point) => MoveTo(_panOrigin + (point - _panStart));

    private void EndPan()
    {
        _panning = false;
        Mouse.OverrideCursor = null;
        if (_stage.IsMouseCaptured)
        {
            _stage.ReleaseMouseCapture();
        }
    }

    /// <summary>A middle-button drag of the picture by <paramref name="delta"/> (tests).</summary>
    public void PanBy(Vector delta) => MoveTo(_pan + delta);

    // ------------------------------------------------------------------ the document

    /// <summary>Starts over on an image (opened / dropped); not one undo step.</summary>
    public void LoadImage(BitmapSource image, string? path)
    {
        CancelKeyPreview();
        CancelSession();
        _textEditor.Commit();
        ClearSelection();
        _adjustTimer.Stop();
        _adjustPending = false;
        Editor.Items.Clear();
        _history.Clear();
        _beforeGroup.Clear();
        _lastGroup = null;
        _initial = null; // set when the new picture is in
        _savedChange = _history.ChangeCount;
        _hasImage = true;
        _path = path;
        ClearGroup();
        _pendingPaste = null;
        _waitingPin?.ShowAgain(); // another picture now: the pin it came from is unrelated from here on
        _waitingPin = null;
        _sourcePin = null;
        _unsavedNew = path == null;
        _proxy = null;
        _proxyOf = null;
        _adjustTarget = null;
        _anglePicture = null;
        var normal = ImageOps.Normalize(image);
        Editor.Items.Add(new ImageAnnotation { Image = normal, Rect = new Rect(0, 0, normal.PixelWidth, normal.PixelHeight), IsInitialImage = true });
        SetBitmap(ImageOps.Blank(normal.PixelWidth, normal.PixelHeight));
        Editor.InvalidateVisual();
        UpdateUndoButtons();
        UpdateTitle();
        RefreshPanel();
        _initial = (CurrentState(), Editor.Items.Select(item => item.Clone()).ToList());
        Fit();
        UpdateHint();
    }

    /// <summary>清空图片: back to the empty editor (asks first when there are unsaved changes). False when that was cancelled.</summary>
    public bool ClearDocument(bool ask = true)
    {
        if (!_hasImage || (ask && !ConfirmDiscard()))
        {
            return false;
        }

        CancelKeyPreview();
        CancelSession();
        _textEditor.Commit();
        ClearSelection();
        _adjustTimer.Stop();
        _adjustPending = false;
        Editor.Items.Clear();
        _history.Clear();
        _beforeGroup.Clear();
        _lastGroup = null;
        _initial = null;
        _savedChange = _history.ChangeCount;
        _hasImage = false;
        _path = null;
        ClearGroup();
        _pendingPaste = null;
        // The pin this came from was cleared away with it: it does not come back on the screen (it goes to the pin history).
        _waitingPin?.CloseImmediately();
        _waitingPin = null;
        _sourcePin = null;
        _unsavedNew = false;
        _proxy = null;
        _proxyOf = null;
        _adjustTarget = null;
        _anglePicture = null;
        SetBitmap(ImageOps.FromPixels(new byte[4], 1, 1));
        Editor.InvalidateVisual();
        UpdateUndoButtons();
        UpdateTitle();
        RefreshPanel();
        UpdateHint();
        return true;
    }

    /// <summary>The bitmap under the annotations changes (size included); mosaics are rebuilt from it.</summary>
    private void SetBitmap(BitmapSource image)
    {
        _baseImage = image;
        _pixelWidth = image.PixelWidth;
        _pixelHeight = image.PixelHeight;
        Editor.Source = image;
        Img.Source = image;
        RebuildMosaics();
        ApplyBounds();
        MoveTo(_pan);
        Editor.InvalidateVisual();
    }

    private void RestoreState(State state)
    {
        _adjustTimer.Stop();
        _adjustPending = false;
        _adjustTarget = null;
        _anglePicture = null;
        SetBitmap(state.Base);
        RefreshPanel();
    }

    private BitmapSource? _mosaicSource;
    private string? _mosaicKey;

    private string PictureKey() => string.Join(";", Editor.Items.OfType<ImageAnnotation>().Select(p =>
        $"{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(p.Image)},{p.Rect},{p.Rotation},{p.Opacity},{p.Hidden},{p.Radius},{p.ShadowSize},{p.BorderWidth},{p.EraseMasks?.Count ?? 0}")) + $"|{_baseImage.PixelWidth}x{_baseImage.PixelHeight}";

    // The colour-key tool deliberately samples picture layers, not pen or shape marks.
    private BitmapSource EyedropSource => MosaicSource;

    /// <summary>What a mosaic blurs: the pictures as they lie on the canvas.</summary>
    private protected override BitmapSource MosaicSource
    {
        get
        {
            var key = PictureKey();
            if (_mosaicSource == null || _mosaicKey != key)
            {
                _mosaicKey = key;
                _mosaicSource = ImageOps.Render(_baseImage.PixelWidth, _baseImage.PixelHeight, dc =>
                {
                    foreach (var picture in Editor.Items.OfType<ImageAnnotation>())
                    {
                        AnnotationEditor.DrawItem(dc, picture);
                    }
                });
            }

            return _mosaicSource;
        }
    }

    private DispatcherTimer? _mosaicFollow;

    /// <summary>A picture is being dragged / resized under mosaics: they follow it a few times a second, not only at the end.</summary>
    private void FollowMosaics()
    {
        if (_mosaicFollow == null)
        {
            _mosaicFollow = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(70) };
            _mosaicFollow.Tick += (_, _) =>
            {
                _mosaicFollow.Stop();
                if (_mosaicKey != PictureKey() && Editor.Items.Any(item => item is MosaicAnnotation or MosaicBrushAnnotation))
                {
                    RebuildMosaics();
                    Editor.InvalidateVisual();
                }
            };
        }

        if (!_mosaicFollow.IsEnabled)
        {
            _mosaicFollow.Start();
        }
    }

    private void RebuildMosaics()
    {
        foreach (var item in Editor.Items.Where(item => item is MosaicAnnotation or MosaicBrushAnnotation))
        {
            MosaicBuilder.Rebuild(item, MosaicSource);
        }
    }

    /// <summary>After a click or a key: the panel follows the selection, mosaics what moved under them.</summary>
    private void AfterInput()
    {
        UpdateStylePanel();
        if (Editor.Guides != null && Mouse.LeftButton != MouseButtonState.Pressed)
        {
            Editor.Guides = null;
            Editor.InvalidateVisual();
        }

        if (_pendingPaste != null && !ReferenceEquals(_selected, _pendingPaste))
        {
            _pendingPaste = null; // placed: a click elsewhere keeps it
        }

        UpdateHint();
        if (_overlay != null)
        {
            return;
        }

        if (_anglePicture != null && !ReferenceEquals(Target, _anglePicture))
        {
            ApplyAngle(); // another picture chosen: the angle stays with the one it was set for
        }

        if (!ReferenceEquals(Target, _panelPicture))
        {
            RefreshPanel();
        }

        if (_mosaicKey != PictureKey() && Editor.Items.Any(item => item is MosaicAnnotation or MosaicBrushAnnotation))
        {
            RebuildMosaics();
            Editor.InvalidateVisual();
        }
    }

    /// <summary>吸附: the canvas' edges / middle and the other elements' edges / middles pull a moved element (Alt: free).</summary>
    private protected override Point SnapMove(Annotation moving, Rect wanted) => Snap(new[] { moving }, wanted);

    private Point Snap(IReadOnlyList<Annotation> moving, Rect wanted)
    {
        if (PenEyedropper.AltDown || !App.Config.EditorSnap)
        {
            Editor.Guides = null;
            return wanted.TopLeft;
        }

        var others = Editor.Items.Where(item => !moving.Contains(item) && Selectable(item)).Select(AnnotationEditor.RotatedBounds);
        var (shift, guides) = Snapping.Snap(wanted, new Rect(0, 0, _baseImage.PixelWidth, _baseImage.PixelHeight), others, 6 / _zoom);
        Editor.Guides = guides.Count > 0 ? guides : null;
        return new Point(wanted.X + shift.X, wanted.Y + shift.Y);
    }

    private Rect GroupBounds() => AnnotationEditor.BoundsOfGroup(_group);

    /// <summary>对齐 / 分布 of a 多选 (one undo step).</summary>
    public void AlignGroup(string how)
    {
        if (_group.Count < 2)
        {
            return;
        }

        var moves = Snapping.Align(_group.Select(AnnotationEditor.RotatedBounds).ToList(), how);
        if (moves.All(move => move.Length < 0.01))
        {
            return;
        }

        _history.Checkpoint(Editor.Items);
        for (var i = 0; i < _group.Count; i++)
        {
            _group[i].Translate(moves[i].X, moves[i].Y);
        }

        UpdateUndoButtons();
        RebuildMosaics();
        Editor.InvalidateVisual();
    }

    /// <summary>画布适应内容: the canvas becomes the box around every element (plus a margin); one undo step.</summary>
    public void FitCanvasToContent(int margin = 0)
    {
        if (App.Config.EditorFitMargin != margin)
        {
            App.Config.EditorFitMargin = margin; // remembered for the next time (written with the other settings)
        }

        var all = Editor.Items.Where(item => item is not (WatermarkAnnotation or CutoutAnnotation) && !item.Hidden)
            .Aggregate(Rect.Empty, (union, item) =>
            {
                var b = AnnotationEditor.RotatedBounds(item);
                if (item is ImageAnnotation picture)
                {
                    b.Inflate(picture.StyleReach, picture.StyleReach); // its shadow
                }
                else
                {
                    b.Inflate(item.Thickness / 2 + 1, item.Thickness / 2 + 1);
                }

                union.Union(b);
                return union;
            });
        if (all.IsEmpty)
        {
            Notice("画布上没有内容");
            return;
        }

        var left = (int)Math.Floor(all.Left) - margin;
        var top = (int)Math.Floor(all.Top) - margin;
        var width = Math.Clamp((int)Math.Ceiling(all.Right) + margin - left, 1, 30000);
        var height = Math.Clamp((int)Math.Ceiling(all.Bottom) + margin - top, 1, 30000);
        if (left == 0 && top == 0 && width == _baseImage.PixelWidth && height == _baseImage.PixelHeight)
        {
            Notice("画布已经正好包住内容");
            return;
        }

        ChangeCanvas(EditGroup.Size, width, height, new Point(left, top));
    }

    /// <summary>What is selected now (a 多选, the one element, or nothing).</summary>
    private protected override IReadOnlyList<Annotation> ElementSelection => SelectedElements;

    public IReadOnlyList<Annotation> SelectedElements => (_group.Count > 0 ? (IEnumerable<Annotation>)_group : _selected != null ? new[] { _selected } : Array.Empty<Annotation>()).Where(CanModifyElement).ToList();

    private static bool Selectable(Annotation item) => item is not (CutoutAnnotation or WatermarkAnnotation) && !item.Hidden && !item.Protected;

    /// <summary>Selects these (one: the plain selection with its handles; several: a 多选).</summary>
    public void SelectElements(IEnumerable<Annotation> items)
    {
        ApplyOriginalProtection();
        var list = items.Where(Selectable).Distinct().ToList();
        ClearGroup();
        if (list.Count == 1)
        {
            SelectAnnotation(list[0]);
        }
        else
        {
            ClearSelection();
            if (list.Count > 1)
            {
                _group.AddRange(Editor.Items.Where(list.Contains)); // in layer order
                Editor.Group = _group;
            }
        }

        Editor.InvalidateVisual();
        UpdateStylePanel();
        UpdateHint();
    }

    private void ClearGroup()
    {
        if (_group.Count == 0)
        {
            return;
        }

        _group.Clear();
        Editor.Group = null;
        Editor.TurningGroupFrame = null;
        _stage.Cursor = null;
        Editor.InvalidateVisual();
    }

    private FrameHit GroupFrameAt(Point pixel) => _group.Count > 1
        ? AnnotationEditor.HitBoxFrame(GroupBounds(), 0, pixel, 1 / _zoom)
        : FrameHit.None;

    /// <summary>框选 done: what the rectangle touches replaces (0), joins (1, Shift) or leaves (2, Ctrl) the selection.</summary>
    public void MarqueeSelect(Rect area, int mode)
    {
        var touched = Editor.Items.Where(item => Selectable(item) && AnnotationEditor.RotatedBounds(item).IntersectsWith(area)).ToList();
        var current = SelectedElements.ToList();
        SelectElements(mode switch
        {
            1 => current.Concat(touched),
            2 => current.Where(item => !touched.Contains(item)),
            _ => touched
        });
    }

    private void Stage_SelectDown(object sender, MouseButtonEventArgs e)
    {
        if (_pickingKey && e.ClickCount == 1)
        {
            var spot = e.GetPosition(ImageHost);
            PickKeyAt(new Point(spot.X / _zoom, spot.Y / _zoom));
            e.Handled = true;
            return;
        }

        if (!_hasImage || _overlay != null || e.ClickCount != 1 || _textEditor.IsActive || _polyline != null ||
            _tool is not (AnnotationTool.None or AnnotationTool.Select))
        {
            return;
        }

        var at = e.GetPosition(ImageHost);
        var point = new Point(at.X / _zoom, at.Y / _zoom);
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        if (!shift && !ctrl && _selected != null)
        {
            // The handles / rotation of the one selected element: the canvas handles them.
            var frame = AnnotationEditor.HitFrame(_selected, point, 1 / _zoom);
            if (frame.IsHandle || frame.Rotate || (frame.Inside && _selected is TextAnnotation))
            {
                return;
            }
        }

        var hit = HitAnnotation(point);
        if (shift || ctrl)
        {
            _textEditor.Commit();
            if (hit != null)
            {
                var list = SelectedElements.ToList();
                if (shift && !list.Contains(hit))
                {
                    list.Add(hit);
                }
                else if (ctrl)
                {
                    list.Remove(hit);
                }

                SelectElements(list);
            }
            else
            {
                BeginMarquee(point, shift ? 1 : 2);
            }

            e.Handled = true;
            return;
        }

        if (GroupFrameAt(point) is { Any: true } groupHit)
        {
            BeginGroupAdjustment(point, groupHit, (Keyboard.Modifiers & ModifierKeys.Alt) != 0);
            e.Handled = true;
            return;
        }

        ClearGroup();
        if (hit != null)
        {
            return; // one element: selected and moved as before
        }

        _textEditor.Commit();
        ClearSelection();
        BeginMarquee(point, 0);
        e.Handled = true;
    }

    private void BeginMarquee(Point point, int mode)
    {
        _marqueeOn = true;
        _marqueeMode = mode;
        _marqueeStart = point;
        Editor.Marquee = new Rect(point, point);
        _stage.CaptureMouse();
        Editor.InvalidateVisual();
    }

    private void BeginGroupMove(Point point, bool copy, bool captureMouse = true)
    {
        ResetGroupAdjustment();
        BeforeElementMutation();
        _groupDragSelection = _group.Select(item => Editor.Items.IndexOf(item)).ToArray();
        _groupMoving = true;
        _groupCopyDrag = copy;
        _groupMoved = false;
        _groupLast = point;
        _history.Arm(Editor.Items);
        if (captureMouse) _stage.CaptureMouse();
    }

    private void CommitGroupDuplicateDrag()
    {
        if (!_groupCopyDrag) return;
        _groupCopyDrag = false;
        var copies = _group.Where(CanModifyElement).Select(AnnotationClipboard.CloneForDuplication).ToList();
        Editor.Items.AddRange(copies);
        SelectElements(copies);
    }

    private void Stage_SelectMove(object sender, MouseEventArgs e)
    {
        var at = e.GetPosition(ImageHost);
        var point = new Point(at.X / _zoom, at.Y / _zoom);
        if (!_marqueeOn && !_groupMoving)
        {
            if (_overlay == null && !_textEditor.IsActive && _tool is (AnnotationTool.None or AnnotationTool.Select) &&
                GroupFrameAt(point) is { Any: true } hit)
            {
                SetGroupFrameCursor(hit);
                e.Handled = true;
            }
            else if (_stage.Cursor != null)
            {
                _stage.Cursor = null;
                UpdateCursor(point);
            }
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndSelectDrag(point);
            return;
        }

        if (_marqueeOn)
        {
            Editor.Marquee = new Rect(_marqueeStart, point);
        }
        else
        {
            UpdateGroupGesture(point, Keyboard.Modifiers);
        }

        Editor.InvalidateVisual();
        e.Handled = true;
    }

    private void Stage_SelectUp(object sender, MouseButtonEventArgs e)
    {
        if (!_marqueeOn && !_groupMoving)
        {
            return;
        }

        var at = e.GetPosition(ImageHost);
        EndSelectDrag(new Point(at.X / _zoom, at.Y / _zoom));
        e.Handled = true;
    }

    private void EndSelectDrag(Point point)
    {
        if (_groupMoving && point != _groupLast) UpdateGroupGesture(point, Keyboard.Modifiers);

        if (_marqueeOn)
        {
            _marqueeOn = false;
            var area = new Rect(_marqueeStart, point);
            Editor.Marquee = null;
            if (area.Width * _zoom >= 3 || area.Height * _zoom >= 3)
            {
                MarqueeSelect(area, _marqueeMode);
            }

            Editor.InvalidateVisual();
        }

        _groupMoving = false;
        _groupCopyDrag = false;
        _groupMoved = false;
        _groupDragSelection = Array.Empty<int>();
        _history.Disarm();
        ResetGroupAdjustment();
        Editor.Guides = null;
        if (_stage.IsMouseCaptured) _stage.ReleaseMouseCapture();
        Editor.InvalidateVisual();
    }

    private void DeleteGroup()
    {
        if (_group.Count == 0)
        {
            return;
        }

        _history.Checkpoint(Editor.Items);
        Editor.Items.RemoveAll(item => _group.Contains(item));
        ClearGroup();
        UpdateUndoButtons();
        RefreshPanel();
        RebuildMosaics();
        Editor.InvalidateVisual();
    }

    /// <summary>A 多选 to the top / bottom of the stack (their order among themselves stays).</summary>
    private void MoveGroupLayer(bool top)
    {
        var ordered = Editor.Items.Where(_group.Contains).ToList();
        _history.Checkpoint(Editor.Items);
        Editor.Items.RemoveAll(item => _group.Contains(item));
        if (top)
        {
            Editor.Items.AddRange(ordered);
        }
        else
        {
            Editor.Items.InsertRange(0, ordered);
        }

        UpdateUndoButtons();
        Editor.InvalidateVisual();
    }

    /// <summary>A pasted group is selected together: it moves and transforms as one.</summary>
    private protected override void PasteGroupSelection(IReadOnlyList<Annotation> pasted) => SelectElements(pasted);

    private bool CanCopyGroup => _group.Count > 1 && _group.All(AnnotationClipboard.CanCopyGroupMember);

    /// <summary>Ctrl+C with a 多选: the elements are copied (the composed canvas picture is not).</summary>
    private protected override bool CopySelectionOrCanvas()
    {
        if (!CanCopyGroup)
        {
            return false;
        }

        AnnotationClipboard.CopyGroup(_group);
        return true;
    }

    /// <summary>Pasted (Ctrl+V / 粘贴图片): it stays selected to be placed; Esc takes it back, Enter or a click elsewhere keeps it.</summary>
    private protected override void OnPasted(Annotation element, int depth)
    {
        _pendingPaste = element;
        _pasteDepth = depth;
        UpdateHint();
    }

    public bool PastePending => _pendingPaste != null;

    /// <summary>Enter (or a click on the empty space) while placing a paste: it stays where it is.</summary>
    public void FinishPaste()
    {
        if (_pendingPaste == null)
        {
            return;
        }

        _pendingPaste = null;
        ClearSelection();
        UpdateHint();
    }

    /// <summary>Esc while placing a paste: gone, no undo step left behind.</summary>
    public void CancelPaste()
    {
        if (_pendingPaste is not { } pasted)
        {
            return;
        }

        _pendingPaste = null;
        ClearSelection();
        Editor.Items.Remove(pasted);
        _history.TrimTo(_pasteDepth);
        UpdateUndoButtons();
        RebuildMosaics();
        RefreshPanel();
        Editor.InvalidateVisual();
        Notice("已取消粘贴");
    }

    /// <summary>A line in the status bar for a moment.</summary>
    private void Notice(string text)
    {
        _noticeUntil = Environment.TickCount64 + 2500;
        _statusHint.Text = text;
        _statusHint.ToolTip = text;
    }

    /// <summary>
    /// One undoable change of the canvas or a picture: pending colours and angle are finished first.
    /// A selected picture stays selected (the elements stay elements).
    /// </summary>
    private void GeometryStep(EditGroup group, Action change)
    {
        if (!_hasImage)
        {
            return;
        }

        CancelKeyPreview(); // another change: the colour preview ends unapplied

        if (_anglePicture != null)
        {
            ApplyAngle();
        }

        var keep = _selected as ImageAnnotation;
        _textEditor.Commit();
        ClearSelection();
        BakeAdjust();
        if (_lastGroup != group)
        {
            // Another kind of change: the earlier groups cannot be put back on their own any more.
            _beforeGroup.Clear();
        }

        if (!_beforeGroup.ContainsKey(group))
        {
            _beforeGroup[group] = (CurrentState(), Editor.Items.Select(item => item.Clone()).ToList());
        }

        _lastGroup = group;
        _history.Checkpoint(Editor.Items);
        change();
        RebuildMosaics();
        Editor.InvalidateVisual();
        UpdateUndoButtons();
        if (keep != null && Editor.Items.Contains(keep))
        {
            SelectQuietly(keep);
        }

        RefreshPanel();
    }

    /// <summary>重置 of a group: the picture as it was before that group's changes (one undo step).</summary>
    private void ResetGroup(EditGroup group)
    {
        if (!_beforeGroup.TryGetValue(group, out var before))
        {
            return;
        }

        _textEditor.Commit();
        ClearSelection();
        _history.Checkpoint(Editor.Items);
        _beforeGroup.Clear();
        _lastGroup = null;
        ClearGroup();
        _adjustTimer.Stop();
        _adjustPending = false;
        _adjustTarget = null;
        Editor.Items.Clear();
        Editor.Items.AddRange(before.Items.Select(item => item.Clone()));
        SetBitmap(before.State.Base);
        Editor.InvalidateVisual();
        UpdateUndoButtons();
        RefreshPanel();
        Fit();
    }

    /// <summary>A group's 重置 works while that group was the last to change the picture.</summary>
    public bool CanReset(string group) => Enum.TryParse<EditGroup>(group, out var parsed) && _beforeGroup.ContainsKey(parsed);

    public void Reset(string group)
    {
        if (Enum.TryParse<EditGroup>(group, out var parsed))
        {
            ResetGroup(parsed);
        }
    }

    private void UpdateResetButtons()
    {
        foreach (var (group, button) in _resetButtons)
        {
            button.IsEnabled = _beforeGroup.ContainsKey(group);
        }

        // Nothing changed there: its 重置 rests (grey).
        if (_adjustReset != null)
        {
            _adjustReset.IsEnabled = _hasImage && !_adjust.IsNeutral;
        }

        if (_resetAllButton != null)
        {
            _resetAllButton.IsEnabled = _hasImage && _history.CanUndo;
        }
    }

    private Button? _adjustReset;
    private Button? _resetAllButton;

    /// <summary>A section changes its rows: it eases from its old height to the new one instead of jumping.</summary>
    private static void AnimateSectionHeight(FrameworkElement section, Action change)
    {
        var before = section.ActualHeight;
        var rows = section.Tag is Panel body ? body.Children.Cast<UIElement>().ToList() : new List<UIElement>();
        var shownBefore = rows.Select(row => row.Visibility).ToList();
        change();
        if (rows.Select(row => row.Visibility).SequenceEqual(shownBefore))
        {
            return; // nothing came or went: a running slide goes on (it was cut short by a second call)
        }

        if (before <= 0 || !section.IsLoaded)
        {
            return;
        }

        // Rows that appear fade in while the section opens.
        for (var i = 0; i < rows.Count; i++)
        {
            if (shownBefore[i] != Visibility.Visible && rows[i].Visibility == Visibility.Visible && rows[i] is FrameworkElement appeared)
            {
                appeared.Opacity = 0;
                appeared.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, Motion.Fast));
            }
        }

        section.BeginAnimation(HeightProperty, null);
        section.Height = double.NaN;
        // Its new height (a layout pass now; nothing is drawn before the slide starts from the old height).
        section.UpdateLayout();
        var after = section.ActualHeight;
        if (Math.Abs(after - before) < 1)
        {
            return;
        }

        var grow = new System.Windows.Media.Animation.DoubleAnimation(before, after, Motion.Fast) { EasingFunction = Motion.Ease };
        grow.Completed += (_, _) =>
        {
            section.BeginAnimation(HeightProperty, null);
            section.Height = double.NaN; // back to its own height
        };
        section.BeginAnimation(HeightProperty, grow);
    }

    private protected override BitmapSource ComposeEditedImage()
    {
        CancelKeyPreview(); // saved / copied during a preview: the picture as it is
        if (_sessionPicture is { Hidden: true })
        {
            CancelSession(); // saved or copied with a box open: the picture as it is
        }

        BakeAdjust();
        return base.ComposeEditedImage();
    }

    private void ApplyTypedSize()
    {
        if (int.TryParse(_widthBox.Text.Trim(), out var width) && int.TryParse(_heightBox.Text.Trim(), out var height) &&
            width is >= 1 and <= 30000 && height is >= 1 and <= 30000)
        {
            CanvasTo(width, height);
        }

        RefreshPanel();
        ReclaimKeyboard();
    }

    private void KeepRatio(TextBox changed)
    {
        if (_syncingControls || _keepRatio.IsChecked != true || !changed.IsKeyboardFocused || !int.TryParse(changed.Text.Trim(), out var value) || value < 1)
        {
            return;
        }

        _syncingControls = true;
        if (ReferenceEquals(changed, _widthBox))
        {
            _heightBox.Text = Math.Max(1, (int)Math.Round(value * (double)_baseImage.PixelHeight / _baseImage.PixelWidth)).ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            _widthBox.Text = Math.Max(1, (int)Math.Round(value * (double)_baseImage.PixelWidth / _baseImage.PixelHeight)).ToString(CultureInfo.InvariantCulture);
        }

        _syncingControls = false;
    }

    public void Flip(bool horizontal)
    {
        if (_lockOriginalImage && Editor.Items.OfType<ImageAnnotation>().Any(p => p.IsInitialImage))
        {
            FlipSelectedElements(horizontal); // protected base stays; selected new layers can still be flipped
            return;
        }
        var op = horizontal ? 'H' : 'V';
        Orient(() => ApplyOrientation(op, record: false));
    }

    /// <summary>The whole canvas turns (pictures and annotations follow, all stay elements).</summary>
    public void Turn(bool clockwise)
    {
        if (_lockOriginalImage && Editor.Items.OfType<ImageAnnotation>().Any(p => p.IsInitialImage))
        {
            var subjects = SelectedElements.Where(CanModifyElement).ToList();
            if (subjects.Count > 0) GeometryStep(EditGroup.Turn, () =>
            {
                foreach (var item in subjects) item.Rotation = Math.IEEERemainder(item.Rotation + (clockwise ? 90 : -90), 360);
            });
            return;
        }
        Orient(() =>
        {
            if (!clockwise)
            {
                ApplyOrientation('R', record: false);
                return;
            }

            // Three turns the other way (annotations follow each); the picture swings once.
            for (var i = 0; i < 3; i++)
            {
                var width = _baseImage.PixelWidth;
                ApplyPinImageTransform(new RotateTransform(-90), p => new Point(p.Y, width - p.X), _baseImage.PixelHeight, width, 'R');
            }

            AnimateOrientation('R', clockwise: true);
        });
    }

    /// <summary>A flip / quarter turn: annotations follow and stay editable.</summary>
    private void Orient(Action turn)
    {
        GeometryStep(EditGroup.Turn, () =>
        {
            turn();
            SetBitmap(ImageOps.Normalize(_baseImage));
        });
    }

    /// <summary>The slider turns the target picture live; 应用角度 makes it an undo step.</summary>
    private void PreviewAngle()
    {
        _angleValue.Text = $"{_angle.Value:0.#}°";
        if (_syncingControls || Target is not { } picture)
        {
            return;
        }

        if (_anglePicture == null)
        {
            _anglePicture = picture;
            _angleBase = picture.Rotation;
        }

        _anglePicture.Rotation = Math.IEEERemainder(_angleBase + _angle.Value, 360);
        Editor.InvalidateVisual();
    }

    private void ApplyAngle()
    {
        if (_anglePicture is { } picture)
        {
            var angle = Math.Round(_angle.Value, 1);
            picture.Rotation = _angleBase;
            _anglePicture = null;
            if (Math.Abs(angle) >= 0.05)
            {
                GeometryStep(EditGroup.Turn, () => picture.Rotation = Math.IEEERemainder(picture.Rotation + angle, 360));
            }
        }

        RefreshPanel();
    }

    /// <summary>任意角度: the picture element turns; the canvas keeps its size, what leaves it is only out of view.</summary>
    public void RotateBy(double degrees)
    {
        if (Target is { } picture)
        {
            GeometryStep(EditGroup.Turn, () => picture.Rotation = Math.IEEERemainder(picture.Rotation + degrees, 360));
        }
    }

    /// <summary>画布尺寸: the background grows / shrinks around its content (centred, nothing scaled or cut for good; all stay elements).</summary>
    public void CanvasTo(int width, int height)
    {
        if (width < 1 || height < 1 || (width == _baseImage.PixelWidth && height == _baseImage.PixelHeight))
        {
            return;
        }

        var offset = new Point(Math.Round((width - _baseImage.PixelWidth) / 2.0), Math.Round((height - _baseImage.PixelHeight) / 2.0));
        ChangeCanvas(EditGroup.Size, width, height, new Point(-offset.X, -offset.Y));
    }

    /// <summary>矩形裁切: the canvas becomes that part of itself; pictures and annotations keep their place and stay elements.</summary>
    public void CropTo(Int32Rect rect) => ChangeCanvas(EditGroup.Cut, rect.Width, rect.Height, new Point(rect.X, rect.Y));

    private void ChangeCanvas(EditGroup group, int width, int height, Point origin)
    {
        GeometryStep(group, () =>
        {
            // In place: the elements stay the same objects (a selected picture stays selected).
            foreach (var item in Editor.Items)
            {
                item.Translate(-origin.X, -origin.Y);
                if (item is WatermarkAnnotation watermark)
                {
                    watermark.Rect = new Rect(0, 0, width, height);
                }
            }

            SetBitmap(CanvasFill(width, height)); // the background colour stays; the mosaics are rebuilt on it
        });
        Fit();
    }

    /// <summary>A canvas point in the picture's own pixels.</summary>
    private static Point ToLocal(ImageAnnotation picture, Point point)
    {
        var r = picture.Rect;
        var turned = AnnotationEditor.RotatePoint(point, new Point(r.X + r.Width / 2, r.Y + r.Height / 2), -picture.Rotation);
        return new Point((turned.X - r.X) * picture.Image!.PixelWidth / r.Width, (turned.Y - r.Y) * picture.Image.PixelHeight / r.Height);
    }

    private static Point FromLocal(ImageAnnotation picture, Point local)
    {
        var r = picture.Rect;
        var flat = new Point(r.X + local.X * r.Width / picture.Image!.PixelWidth, r.Y + local.Y * r.Height / picture.Image.PixelHeight);
        return AnnotationEditor.RotatePoint(flat, new Point(r.X + r.Width / 2, r.Y + r.Height / 2), picture.Rotation);
    }

    /// <summary>The picture's pixels replaced by what lies at <paramref name="local"/> of the old ones (at the same scale and angle).</summary>
    private static void PlaceLocal(ImageAnnotation picture, Rect local, BitmapSource result)
    {
        if (picture.Protected) return;
        var r = picture.Rect;
        var scaleX = r.Width / picture.Image!.PixelWidth;
        var scaleY = r.Height / picture.Image.PixelHeight;
        var inner = new Rect(r.X + local.X * scaleX, r.Y + local.Y * scaleY, local.Width * scaleX, local.Height * scaleY);
        var centre = AnnotationEditor.RotatePoint(new Point(inner.X + inner.Width / 2, inner.Y + inner.Height / 2), new Point(r.X + r.Width / 2, r.Y + r.Height / 2), picture.Rotation);
        picture.Rect = new Rect(centre.X - inner.Width / 2, centre.Y - inner.Height / 2, inner.Width, inner.Height);
        picture.Image = result;
        picture.Origin = null; // what comes out is the new starting point: colours back to neutral
        picture.Adjust = null;
    }

    /// <summary>路径裁切: the target picture, along a path on the canvas; the canvas stays.</summary>
    public void PathCropTo(IReadOnlyList<Point> path)
    {
        if (Target is not { Image: not null } picture)
        {
            return;
        }

        GeometryStep(EditGroup.Cut, () =>
        {
            Realize(picture);
            var result = ImageOps.PathCrop(picture.Image!, path.Select(point => ToLocal(picture, point)).ToList(), out var origin);
            PlaceLocal(picture, new Rect(origin.X, origin.Y, result.PixelWidth, result.PixelHeight), result);
        });
    }

    /// <summary>梯形校正: the target picture; the straightened result stays where the corners were.</summary>
    public void KeystoneTo(IReadOnlyList<Point> quad)
    {
        if (Target is not { Image: not null } picture)
        {
            return;
        }

        GeometryStep(EditGroup.Cut, () =>
        {
            Realize(picture);
            var corners = quad.Select(point => ToLocal(picture, point)).ToList();
            var result = ImageOps.Keystone(picture.Image!, corners);
            var x = (corners.Min(p => p.X) + corners.Max(p => p.X)) / 2;
            var y = (corners.Min(p => p.Y) + corners.Max(p => p.Y)) / 2;
            PlaceLocal(picture, new Rect(x - result.PixelWidth / 2.0, y - result.PixelHeight / 2.0, result.PixelWidth, result.PixelHeight), result);
        });
    }

    /// <summary>Several elements (an annotation) drawn into one picture element, at the canvas' scale; not inserted yet.</summary>
    private ImageAnnotation Merge(IReadOnlyList<Annotation> items)
    {
        var bounds = Rect.Empty;
        foreach (var item in items)
        {
            var b = AnnotationEditor.RotatedBounds(item);
            if (item is not ImageAnnotation)
            {
                b.Inflate(item.Thickness * 2 + 4, item.Thickness * 2 + 4); // strokes, outlines
            }

            bounds.Union(b);
        }

        var x = Math.Floor(bounds.X);
        var y = Math.Floor(bounds.Y);
        var width = Math.Clamp((int)Math.Ceiling(bounds.Right - x), 1, 30000);
        var height = Math.Clamp((int)Math.Ceiling(bounds.Bottom - y), 1, 30000);
        var ordered = Editor.Items.Where(items.Contains).ToList(); // in their layer order
        var image = ImageOps.Render(width, height, dc =>
        {
            dc.PushTransform(new TranslateTransform(-x, -y));
            foreach (var item in ordered)
            {
                AnnotationEditor.DrawItem(dc, item);
            }

            dc.Pop();
        });
        return new ImageAnnotation { Image = image, Rect = new Rect(x, y, width, height) };
    }

    /// <summary>A merged picture of the session takes the place of what it was made of (at the topmost one's layer).</summary>
    private void Realize(ImageAnnotation picture)
    {
        if (!CanModifyElement(picture)) return;
        if (!ReferenceEquals(picture, _sessionMerged) || _sessionItems == null || Editor.Items.Contains(picture))
        {
            return;
        }

        var at = _sessionItems.Max(item => Editor.Items.IndexOf(item));
        Editor.Items.Insert(at + 1, picture);
        Editor.Items.RemoveAll(item => _sessionItems.Contains(item));
    }

    /// <summary>矩形裁切 of a selection: the picture keeps what lies in <paramref name="area"/> (canvas pixels), cut straight.</summary>
    public void CropPicture(ImageAnnotation picture, Rect area)
    {
        if (!CanModifyElement(picture)) return;
        if (picture.Image == null || Rect.Intersect(AnnotationEditor.RotatedBounds(picture), area) is var inside && inside.IsEmpty || inside.Width < 1 || inside.Height < 1)
        {
            Notice("裁切区域没有碰到选中的元素");
            return;
        }

        GeometryStep(EditGroup.Cut, () =>
        {
            Realize(picture);
            if (Math.Abs(picture.Rotation) < 0.01)
            {
                // Straight picture: cut in its own pixels (no resampling).
                var r = picture.Rect;
                var sx = picture.Image!.PixelWidth / r.Width;
                var sy = picture.Image.PixelHeight / r.Height;
                var left = Math.Clamp((int)Math.Round((inside.X - r.X) * sx), 0, picture.Image.PixelWidth - 1);
                var top = Math.Clamp((int)Math.Round((inside.Y - r.Y) * sy), 0, picture.Image.PixelHeight - 1);
                var right = Math.Clamp((int)Math.Round((inside.Right - r.X) * sx), left + 1, picture.Image.PixelWidth);
                var bottom = Math.Clamp((int)Math.Round((inside.Bottom - r.Y) * sy), top + 1, picture.Image.PixelHeight);
                var cut = new Int32Rect(left, top, right - left, bottom - top);
                PlaceLocal(picture, new Rect(cut.X, cut.Y, cut.Width, cut.Height), ImageOps.Crop(picture.Image, cut));
                return;
            }

            // Turned: what it shows, cut straight (the angle goes into the pixels).
            var (shown, place) = RenderedPicture(picture);
            var x = Math.Clamp((int)Math.Round(inside.X - place.X), 0, shown.PixelWidth - 1);
            var y = Math.Clamp((int)Math.Round(inside.Y - place.Y), 0, shown.PixelHeight - 1);
            var w = Math.Clamp((int)Math.Round(inside.Width), 1, shown.PixelWidth - x);
            var h = Math.Clamp((int)Math.Round(inside.Height), 1, shown.PixelHeight - y);
            picture.Image = ImageOps.Crop(shown, new Int32Rect(x, y, w, h));
            picture.Origin = null;
            picture.Adjust = null;
            picture.Rotation = 0;
            picture.Rect = new Rect(place.X + x, place.Y + y, w, h);
        });
    }

    /// <summary>调节框 of a selection: each element moves, scales and turns with the box (they stay editable).</summary>
    public void TransformItems(IReadOnlyList<Annotation> items, Rect from, Rect to, double angle, bool mirrorX = false, bool mirrorY = false)
    {
        if (!items.Any(CanModifyElement)) return;
        if (from.Width < 0.5 || from.Height < 0.5)
        {
            return;
        }

        var sx = to.Width / from.Width;
        var sy = to.Height / from.Height;
        var pivot = new Point(to.X + to.Width / 2, to.Y + to.Height / 2);
        GeometryStep(Math.Abs(angle) > 0.05 ? EditGroup.Turn : EditGroup.Cut, () =>
        {
            foreach (var item in items)
            {
                if (!CanModifyElement(item)) continue;
                var b = item.Bounds;
                var centre = new Point(b.X + b.Width / 2, b.Y + b.Height / 2);
                // Turned over: each element mirrored, and its place within the box too.
                if (mirrorX)
                {
                    AnnotationOps.Mirror(item, horizontal: true);
                    centre.X = from.X + from.Right - centre.X;
                    item.Rotation = -item.Rotation;
                }

                if (mirrorY)
                {
                    AnnotationOps.Mirror(item, horizontal: false);
                    centre.Y = from.Y + from.Bottom - centre.Y;
                    item.Rotation = -item.Rotation;
                }

                var placed = AnnotationEditor.RotatePoint(new Point(to.X + (centre.X - from.X) * sx, to.Y + (centre.Y - from.Y) * sy), pivot, angle);
                if (Math.Abs(sx - 1) > 0.001 || Math.Abs(sy - 1) > 0.001)
                {
                    AnnotationOps.Resize(item, new Rect(placed.X - b.Width * sx / 2, placed.Y - b.Height * sy / 2, Math.Max(1, b.Width * sx), Math.Max(1, b.Height * sy)), 4);
                }

                var now = item.Bounds;
                item.Translate(placed.X - (now.X + now.Width / 2), placed.Y - (now.Y + now.Height / 2));
                if (Math.Abs(angle) > 0.05)
                {
                    item.Rotation = Math.IEEERemainder(item.Rotation + angle, 360);
                }
            }
        });
    }

    /// <summary>The picture as it lies on the canvas (turned and scaled), for the warp, and where that is.</summary>
    private static (BitmapSource Image, Rect Place) RenderedPicture(ImageAnnotation picture)
    {
        var r = picture.Rect;
        if (Math.Abs(picture.Rotation) < 0.01 && Math.Abs(r.Width - picture.Image!.PixelWidth) < 0.5 && Math.Abs(r.Height - picture.Image.PixelHeight) < 0.5)
        {
            return (picture.Image!, r);
        }

        var bounds = AnnotationEditor.RotatedBounds(picture);
        var width = Math.Max(1, (int)Math.Ceiling(bounds.Width));
        var height = Math.Max(1, (int)Math.Ceiling(bounds.Height));
        var image = ImageOps.Render(width, height, dc =>
        {
            dc.PushTransform(new TranslateTransform(-bounds.X, -bounds.Y));
            dc.PushTransform(new RotateTransform(picture.Rotation, r.X + r.Width / 2, r.Y + r.Height / 2));
            dc.DrawImage(picture.Image, r);
            dc.Pop();
            dc.Pop();
        });
        return (image, new Rect(bounds.X, bounds.Y, width, height));
    }

    /// <summary>网格形变 of the target picture (a warp in canvas coordinates); it may reach past the canvas.</summary>
    public void WarpTo(WarpMesh mesh)
    {
        if (Target is not { Image: not null } picture)
        {
            return;
        }

        GeometryStep(EditGroup.Cut, () =>
        {
            Realize(picture);
            var (source, place) = RenderedPicture(picture);
            var image = ImageOps.Warp(source, mesh.Translated(-place.X, -place.Y), out var origin);
            picture.Image = image;
            picture.Origin = null;
            picture.Adjust = null;
            picture.Rotation = 0;
            picture.Rect = new Rect(place.X + origin.X, place.Y + origin.Y, image.PixelWidth, image.PixelHeight);
        });
    }

    /// <summary>曲线: the curve window; the picture follows while points are dragged, 取消 puts it back.</summary>
    private void OpenCurves()
    {
        if (!_hasImage)
        {
            return;
        }

        if (Target is not { } picture)
        {
            return;
        }

        var window = new CurvesWindow(_adjust.Curve, Proxy((picture.Origin ?? picture.Image)!)) { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        window.CurveChanged += curve => SetAdjust(_adjust with { Curve = ToneCurve.IsStraight(curve) ? null : curve });
        window.ShowDialog();
        RefreshPanel();
    }

    // ------------------------------------------------------------------ colour

    private ImageAdjust AdjustFromControls() => new(
        Math.Round(_sliders["Brightness"].Slider.Value),
        Math.Round(_sliders["Contrast"].Slider.Value),
        Math.Round(_sliders["Saturation"].Slider.Value),
        Math.Round(_sliders["Opacity"].Slider.Value),
        false,
        _invert.IsChecked == true,
        Math.Round(_sliders["Hue"].Slider.Value),
        _adjust.Curve,
        Math.Round(_sliders["Temperature"].Slider.Value),
        Math.Round(_sliders["Sharpen"].Slider.Value),
        Math.Round(_sliders["Blur"].Slider.Value));

    private void AdjustChanged()
    {
        if (_syncingControls || !_hasImage)
        {
            return;
        }

        SetAdjust(AdjustFromControls());
    }

    /// <summary>
    /// Colour settings, always worked out from the image as it was before them (moving a slider back
    /// really restores it). The screen follows at once on a smaller copy; the real pixels come
    /// when the controls rest.
    /// </summary>
    public void SetAdjust(ImageAdjust adjust)
    {
        if (Target is not { Image: not null } picture || adjust.SameAs(picture.Adjust ?? new ImageAdjust()))
        {
            return;
        }

        if (_adjustPending && !ReferenceEquals(_adjustTarget, picture))
        {
            BakeAdjust();
        }

        if (!_adjustPending)
        {
            _history.Checkpoint(Editor.Items);
            UpdateUndoButtons();
        }

        picture.Origin ??= picture.Image;
        picture.Adjust = adjust;
        _adjustTarget = picture;
        _adjustPending = true;
        picture.Image = ImageOps.Adjust(Proxy(picture.Origin), adjust);
        Editor.InvalidateVisual();
        _adjustTimer.Stop();
        _adjustTimer.Start();
    }

    private BitmapSource Proxy(BitmapSource origin)
    {
        if (_proxy != null && ReferenceEquals(_proxyOf, origin))
        {
            return _proxy;
        }

        var side = Math.Max(origin.PixelWidth, origin.PixelHeight);
        _proxyOf = origin;
        _proxy = side <= PreviewSide
            ? origin
            : ImageOps.Resize(origin, Math.Max(1, origin.PixelWidth * PreviewSide / side), Math.Max(1, origin.PixelHeight * PreviewSide / side));
        return _proxy;
    }

    private void BakeAdjust()
    {
        _adjustTimer.Stop();
        if (!_adjustPending)
        {
            return;
        }

        _adjustPending = false;
        if (_adjustTarget is { Origin: not null, Adjust: not null } picture)
        {
            picture.Image = picture.Adjust.IsNeutral ? picture.Origin : ImageOps.Adjust(picture.Origin, picture.Adjust);
        }

        _adjustTarget = null;
        RebuildMosaics();
        Editor.InvalidateVisual();
    }

    private void ResetAdjust() => SetAdjustAndControls(new ImageAdjust());

    private void SetAdjustAndControls(ImageAdjust adjust)
    {
        SetAdjust(adjust);
        RefreshPanel();
    }

    // ------------------------------------------------------------------ crop / path / keystone sessions

    private void StartSession(EditorOverlayMode mode)
    {
        ApplyOriginalProtection();
        if (!_hasImage)
        {
            return;
        }

        CancelSession();
        // A previewed angle is applied first: the tool works on the turned picture (it used to be dropped).
        if (_anglePicture != null)
        {
            ApplyAngle();
        }

        // On the selection: one picture as it is; several elements / an annotation merged into a picture
        // for it (the 调节框 moves and scales them each, they stay what they are). Nothing selected: the
        // canvas (矩形裁切) or the first picture.
        _sessionItems = null;
        _sessionMerged = null;
        var subject = _group.Count > 1 ? _group.Where(CanModifyElement).ToList() : _selected is { } one and not WatermarkAnnotation && CanModifyElement(one) ? new List<Annotation> { one } : null;
        ImageAnnotation? picture;
        if (subject is [ImageAnnotation single])
        {
            picture = single;
        }
        else if (subject != null)
        {
            _sessionItems = subject;
            picture = _sessionMerged = Merge(subject);
        }
        else if (mode is EditorOverlayMode.Keystone or EditorOverlayMode.Mesh)
        {
            Notice(mode == EditorOverlayMode.Keystone ? "梯形校正：请先选中要校正的元素" : "网格形变：请先选中要变形的元素");
            return;
        }
        else
        {
            picture = mode == EditorOverlayMode.Crop ? null : Target;
        }

        if (mode != EditorOverlayMode.Crop && picture?.Image == null)
        {
            Notice("画布上没有图片");
            return;
        }

        BakeAdjust();
        _textEditor.Commit();
        ClearSelection();
        var keepGroup = _sessionItems;
        SetTool(AnnotationTool.None);
        Toolbar.SetTool(AnnotationTool.None);
        _group.Clear();
        Editor.Group = null;
        _sessionItems = keepGroup;
        _sessionPicture = picture;
        _overlay = new EditorOverlay(mode, _baseImage.PixelWidth, _baseImage.PixelHeight, _zoom);
        _overlay.Changed += UpdateSessionBar;
        _overlay.Changed += UpdateHint;
        _overlay.Changed += PlaceCropSize;
        _overlay.CommitRequested += () => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_overlay?.Ready == true)
            {
                ApplySession();
            }
            else
            {
                CancelSession();
            }
        }));
        _overlay.ShowSizeLabel = false;
        if (mode == EditorOverlayMode.Transform)
        {
            var whole = picture!.Image!;
            var side = Math.Max(whole.PixelWidth, whole.PixelHeight);
            _overlay.TransformPreview = side <= 1400 ? whole
                : ImageOps.Resize(whole, Math.Max(1, whole.PixelWidth * 1400 / side), Math.Max(1, whole.PixelHeight * 1400 / side));
            _overlay.TransformRect = _overlay.TransformStart = picture.Rect;
            _overlay.TransformAngle = _overlay.TransformStartAngle = picture.Rotation;
            // The box draws the picture now; the element is hidden so the uncovered parts show the
            // checkerboard, as they will be transparent. The canvas itself never changes here.
            if (_sessionItems == null)
            {
                picture.Hidden = true;
            }

            Editor.InvalidateVisual();
        }

        if (mode == EditorOverlayMode.Crop && picture != null)
        {
            // The crop starts on the selection (it cuts the selected elements, not the canvas).
            var around = Rect.Intersect(AnnotationEditor.RotatedBounds(picture), new Rect(0, 0, _baseImage.PixelWidth, _baseImage.PixelHeight));
            if (!around.IsEmpty)
            {
                _overlay.Crop = around;
            }
        }

        if (_sessionItems != null && mode is EditorOverlayMode.Transform or EditorOverlayMode.Mesh)
        {
            foreach (var item in _sessionItems)
            {
                item.Hidden = true; // the overlay shows them meanwhile
            }

            Editor.InvalidateVisual();
        }

        if (mode == EditorOverlayMode.Keystone)
        {
            // The corners start a little inside the picture, wherever it lies on the canvas.
            var w = (double)picture!.Image!.PixelWidth;
            var h = (double)picture.Image.PixelHeight;
            var inset = Math.Min(w, h) * 0.08;
            _overlay.Quad[0] = FromLocal(picture, new Point(inset, inset));
            _overlay.Quad[1] = FromLocal(picture, new Point(w - inset, inset));
            _overlay.Quad[2] = FromLocal(picture, new Point(w - inset, h - inset));
            _overlay.Quad[3] = FromLocal(picture, new Point(inset, h - inset));
        }

        if (mode == EditorOverlayMode.Mesh)
        {
            // The warp is edited where the picture lies, previewed on a small copy of it.
            var (whole, place) = RenderedPicture(picture!);
            _overlay.Warp = new WarpMesh(place.Width, place.Height).Translated(place.X, place.Y);
            var side = Math.Max(whole.PixelWidth, whole.PixelHeight);
            var small = side <= 700 ? whole : ImageOps.Resize(whole, Math.Max(1, whole.PixelWidth * 700 / side), Math.Max(1, whole.PixelHeight * 700 / side));
            var scale = small.PixelWidth / (double)whole.PixelWidth;
            _overlay.WarpPreview = mesh =>
            {
                var image = ImageOps.Warp(small, mesh.Translated(-place.X, -place.Y).Scaled(scale), out var origin, 32);
                return (image, new Rect(place.X + origin.X / scale, place.Y + origin.Y / scale, image.PixelWidth / scale, image.PixelHeight / scale));
            };
            if (_sessionItems == null)
            {
                picture!.Hidden = true; // (a merged picture is not on the canvas yet: its parts are hidden instead)
            }

            Editor.InvalidateVisual();
        }

        ImageHost.Children.Add(_overlay);
        _sessionText.Text = mode switch
        {
            EditorOverlayMode.Crop => picture != null ? "拖出选中元素要保留的区域，拖边角调整。Enter 应用，Esc 取消" : "拖出画布要保留的区域，拖边角调整；向外拉会扩大画布。Enter 应用，Esc 取消",
            EditorOverlayMode.Path => "按住鼠标沿要保留的部分画一圈（按住 Shift 走直线）。Enter 应用，Esc 取消",
            EditorOverlayMode.Mesh => "先单击图片交叉拆分一次，然后拖动交点、边角和蓝色手柄弯曲图片。Enter 应用，Esc 取消",
            EditorOverlayMode.Transform => "拖四角等比缩放（Shift 自由），框边外拖动旋转（Shift 15°）。Enter 或点击远处应用，Esc 取消",
            _ => "拖动四个角对准图中倾斜的矩形。Enter 应用，Esc 取消"
        };
        _sessionBar.Visibility = Visibility.Visible;
        UpdateSessionBar();
        UpdateHint();
        PlaceCropSize(force: true);
        Dispatcher.BeginInvoke(new Action(() =>
        {
            Activate();
            Keyboard.Focus(this);
        }), DispatcherPriority.Input);
    }

    private void UpdateSessionBar() => _sessionApply.IsEnabled = _overlay?.Ready == true;

    private void ApplySession()
    {
        if (_overlay is not { Ready: true } overlay)
        {
            return;
        }

        var picture = _sessionPicture;
        var items = _sessionItems;
        var merged = _sessionMerged;
        CancelSession();
        _sessionPicture = picture; // the panel's Target while it is applied
        _sessionItems = items;
        _sessionMerged = merged;
        if (items != null && overlay.Mode == EditorOverlayMode.Transform)
        {
            TransformItems(items, overlay.TransformStart, overlay.TransformRect, overlay.TransformAngle, overlay.TransformMirrorX, overlay.TransformMirrorY);
            _sessionPicture = null;
            _sessionItems = null;
            _sessionMerged = null;
            SelectElements(items);
            return;
        }

        switch (overlay.Mode)
        {
            case EditorOverlayMode.Crop when picture != null:
                CropPicture(picture, overlay.Crop);
                break;
            case EditorOverlayMode.Crop:
            {
                // 矩形裁切 pulled past the picture: the canvas grows to hold it (the picture itself is not scaled or moved).
                var r = overlay.Crop;
                var left = (int)Math.Floor(r.Left);
                var top = (int)Math.Floor(r.Top);
                var right = (int)Math.Ceiling(r.Right);
                var bottom = (int)Math.Ceiling(r.Bottom);
                var width = _baseImage.PixelWidth;
                var height = _baseImage.PixelHeight;
                var shiftX = 0;
                var shiftY = 0;
                if (left < 0)
                {
                    shiftX = -left;
                    width += shiftX;
                    left = 0;
                    right += shiftX;
                }

                if (top < 0)
                {
                    shiftY = -top;
                    height += shiftY;
                    top = 0;
                    bottom += shiftY;
                }

                width = Math.Max(width, right);
                height = Math.Max(height, bottom);
                if (shiftX != 0 || shiftY != 0 || width != _baseImage.PixelWidth || height != _baseImage.PixelHeight)
                {
                    // One undo step: the canvas grows to what was dragged out, then the crop is cut from it.
                    GeometryStep(EditGroup.Cut, () =>
                    {
                        foreach (var item in Editor.Items)
                        {
                            item.Translate(shiftX, shiftY);
                        }

                        SetBitmap(CanvasFill(width, height));
                    });
                }

                CropTo(new Int32Rect(left, top,
                    Math.Clamp(right - left, 1, width - left),
                    Math.Clamp(bottom - top, 1, height - top)));
                break;
            }

            case EditorOverlayMode.Path:
                PathCropTo(overlay.PathPoints);
                break;
            case EditorOverlayMode.Mesh:
                WarpTo(overlay.Warp);
                break;
            case EditorOverlayMode.Transform:
                TransformTo(overlay.TransformRect, overlay.TransformAngle, overlay.TransformMirrorX, overlay.TransformMirrorY);
                break;
            default:
                KeystoneTo(overlay.Quad);
                break;
        }

        _sessionPicture = null;
        _sessionItems = null;
        _sessionMerged = null;
        if (merged != null && Editor.Items.Contains(merged))
        {
            SelectQuietly(merged); // the merged result stays selected
            RefreshPanel();
            return;
        }

        KeepWorkingOn(picture);
    }

    /// <summary>After a session on a picture other than the first: it stays the one the panel works on.</summary>
    private void KeepWorkingOn(ImageAnnotation? picture)
    {
        if (picture != null && Editor.Items.Contains(picture) && !ReferenceEquals(picture, Editor.Items.OfType<ImageAnnotation>().First()))
        {
            SelectQuietly(picture);
        }

        RefreshPanel();
    }

    private void CancelSession()
    {
        if (_overlay != null)
        {
            ImageHost.Children.Remove(_overlay);
            _overlay = null;
            _sessionBar.Visibility = Visibility.Collapsed;
            _cropSize.Visibility = Visibility.Collapsed;
            var picture = _sessionPicture;
            var items = _sessionItems;
            _sessionPicture = null;
            _sessionItems = null;
            _sessionMerged = null;
            if (picture != null)
            {
                picture.Hidden = false;
            }

            if (items != null)
            {
                foreach (var item in items)
                {
                    item.Hidden = false;
                }

                Editor.InvalidateVisual();
                SelectElements(items); // the selection comes back
            }
            else if (picture != null)
            {
                picture.Hidden = false;
                Editor.InvalidateVisual();
                KeepWorkingOn(picture);
            }

            UpdateHint();
        }
    }

    // ------------------------------------------------------------------ keys, menu

    private protected override bool EditorKey(Key key, bool control)
    {
        if (_groupMoving || _marqueeOn)
        {
            if (key == Key.Escape && !control) CancelGesture();
            return true; // don't change the selected layers while a frame is being dragged
        }

        if (_overlay != null)
        {
            switch (key)
            {
                case Key.Enter:
                    ApplySession();
                    return true;
                case Key.Escape:
                    CancelSession();
                    return true;
            }

            if (!control)
            {
                return true; // tool letters wait until the crop / path / keystone is finished
            }
        }

        if (!control && key == Key.Escape && _pickingKey)
        {
            SetPickingKey(false);
            return true;
        }

        if (!control && _keyPreview != null && key is Key.Escape or Key.Enter)
        {
            if (key == Key.Enter)
            {
                ApplyKeyPreview();
            }
            else
            {
                CancelKeyPreview();
            }

            return true;
        }

        if (!control && key == Key.Escape && _pendingPaste != null && ReferenceEquals(_selected, _pendingPaste))
        {
            CancelPaste();
            return true;
        }

        if (!control && key == Key.Enter && _pendingPaste != null && ReferenceEquals(_selected, _pendingPaste))
        {
            FinishPaste();
            return true;
        }

        if (_group.Count > 1)
        {
            switch (key)
            {
                case Key.Escape when !control:
                    ClearGroup();
                    UpdateHint();
                    return true;
                case Key.Delete or Key.Back when !control:
                    DeleteGroup();
                    return true;
                case Key.Left or Key.Right or Key.Up or Key.Down when !control:
                {
                    var step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 10 : 1;
                    _history.CheckpointCoalesced(Editor.Items, _group);
                    foreach (var member in _group)
                    {
                        member.Translate(key == Key.Left ? -step : key == Key.Right ? step : 0, key == Key.Up ? -step : key == Key.Down ? step : 0);
                    }

                    UpdateUndoButtons();
                    Editor.InvalidateVisual();
                    return true;
                }
            }
        }

        if (control && key == Key.A && _hasImage)
        {
            SelectElements(Editor.Items); // 全选
            return true;
        }

        if (!control)
        {
            if (key == Key.F && Keyboard.Modifiers == ModifierKeys.None)
            {
                FitAnimated(); // F: back in the middle, fitted (a short glide)
                return true;
            }

            if (key != Key.Escape || _selected != null)
            {
                return false;
            }

            // Esc puts the tool down; it never closes the editor by accident.
            if (_tool is not (AnnotationTool.None or AnnotationTool.Select))
            {
                SetTool(AnnotationTool.None);
                Toolbar.SetTool(AnnotationTool.None);
            }

            return true;
        }

        switch (key)
        {
            case Key.O:
                OpenDialog();
                return true;
            case Key.N:
                NewCanvasDialogAsk();
                return true;
            case Key.S:
                Save();
                return true;
            case Key.T:
                PinToScreen();
                return true;
            case Key.D0 or Key.NumPad0:
                Fit();
                return true;
            case Key.D1 or Key.NumPad1:
                SetZoom(1);
                return true;
            case Key.OemPlus or Key.Add:
                ZoomStep(1.25);
                return true;
            case Key.OemMinus or Key.Subtract:
                ZoomStep(1 / 1.25);
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Right click: on the selected element(s) their menu (layers, align …); anywhere else it lets go of the selection.
    /// </summary>
    private protected override bool RightClickDeselects(MouseButtonEventArgs e)
    {
        if (_overlay != null || (_selected == null && _group.Count == 0))
        {
            return false;
        }

        var at = e.GetPosition(ImageHost);
        var pixel = new Point(at.X / _zoom, at.Y / _zoom);
        if (GroupFrameAt(pixel).Any || (_selected != null && AnnotationEditor.RotatedBounds(_selected).Contains(pixel)))
        {
            return false;
        }

        ClearGroup();
        if (!base.RightClickDeselects(e))
        {
            ClearSelection();
        }

        UpdateStylePanel();
        UpdateHint();
        return true;
    }

    private protected override void BuildContextMenu()
    {
        var menu = new ContextMenu();
        void Add(string header, Action action, string gesture)
        {
            var item = new MenuItem { Header = header, InputGestureText = gesture };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        // On an element (or with one selected, no tool in hand): its own menu first (layers, copy, delete).
        var pointer = Mouse.GetPosition(ImageHost);
        if (_hasImage && _overlay == null && _group.Count > 1)
        {
            var align = new MenuItem { Header = "对齐与分布" };
            void Align(string header, string how, bool enabled = true)
            {
                var item = new MenuItem { Header = header, IsEnabled = enabled };
                item.Click += (_, _) => AlignGroup(how);
                align.Items.Add(item);
            }

            Align("左对齐", "Left");
            Align("水平居中", "Center");
            Align("右对齐", "Right");
            align.Items.Add(new Separator());
            Align("顶对齐", "Top");
            Align("垂直居中", "Middle");
            Align("底对齐", "Bottom");
            align.Items.Add(new Separator());
            Align("横向等距分布", "SpreadX", _group.Count >= 3);
            Align("纵向等距分布", "SpreadY", _group.Count >= 3);
            menu.Items.Add(align);
            Add($"置于顶层（{_group.Count} 个）", () => MoveGroupLayer(true), "");
            Add($"置于底层（{_group.Count} 个）", () => MoveGroupLayer(false), "");
            Add("左右翻转选中元素", () => FlipSelectedElements(true), "");
            Add("上下翻转选中元素", () => FlipSelectedElements(false), "");
            if (CanCopyGroup) Add("复制选中的元素", () => CopySelectionOrCanvas(), "Ctrl+C");
            Add("删除选中的元素", DeleteGroup, "Delete");
            menu.Items.Add(new Separator());
        }

        if (_hasImage && _overlay == null && _group.Count <= 1 && _tool is AnnotationTool.None or AnnotationTool.Select &&
            (HitAnnotation(new Point(pointer.X / _zoom, pointer.Y / _zoom)) ?? _selected) is { } element)
        {
            SelectAnnotation(element);
            var index = Editor.Items.IndexOf(element);
            var top = Editor.Items.Count - 1;
            if (AnnotationClipboard.CanCopy(element))
            {
                Add("复制元素", () => AnnotationClipboard.Copy(element), "Ctrl+C");
            }

            Add("左右翻转", () => FlipSelectedElements(true), "");
            Add("上下翻转", () => FlipSelectedElements(false), "");
            Add("删除元素", () =>
            {
                _history.Checkpoint(Editor.Items);
                Editor.Items.Remove(element);
                ClearSelection();
                UpdateUndoButtons();
                RefreshPanel();
                Editor.InvalidateVisual();
            }, "Delete");
            menu.Items.Add(new Separator());
            void Layer(string header, int to, bool enabled)
            {
                var item = new MenuItem { Header = header, IsEnabled = enabled };
                item.Click += (_, _) => MoveLayer(element, to);
                menu.Items.Add(item);
            }

            Layer("上移一层", index + 1, index < top);
            Layer("下移一层", index - 1, index > 0);
            Layer("置于顶层", top, index < top);
            Layer("置于底层", 0, index > 0);
            menu.Items.Add(new Separator());
        }

        if (_hasImage && (ClipboardService.HasImage || AnnotationClipboard.HasContent))
        {
            Add("粘贴", PasteAnnotation, "Ctrl+V");
        }

        Add("打开图片…", OpenDialog, "Ctrl+O");
        Add("保存…", Save, "Ctrl+S");
        if (!CanCopyGroup) Add("复制", Copy, "Ctrl+C");
        Add("贴到屏幕", PinToScreen, "Ctrl+T");
        menu.Items.Add(new Separator());
        Add("适应窗口", Fit, "Ctrl+0");
        Add("实际大小", () => SetZoom(1), "Ctrl+1");
        ContextMenu = menu;
    }

    /// <summary>The bar's 粘贴图片 button: always the picture in the clipboard.</summary>
    public void PasteImage()
    {
        if (!PastePicture(force: true))
        {
            Notice("剪贴板里没有图片");
        }
    }

    /// <summary>Into an empty editor a pasted picture comes in like an opened one.</summary>
    private protected override bool AcceptPastedPicture(BitmapSource picture)
    {
        if (_hasImage)
        {
            return false;
        }

        LoadImage(picture, null);
        return true;
    }

    /// <summary>
    /// Dropped files: into an empty editor the first opens as the picture; on a canvas they come in as picture
    /// elements (where they were dropped, the next ones a little offset), selected together. One undo step.
    /// </summary>
    public void AddPictures(IReadOnlyList<string> files, Point? at = null)
    {
        var list = files.ToList();
        if (!_hasImage)
        {
            if (!OpenFile(list[0]))
            {
                return;
            }

            list.RemoveAt(0);
            if (list.Count == 0)
            {
                return;
            }
        }

        var loaded = new List<BitmapSource>();
        foreach (var file in list)
        {
            try
            {
                loaded.Add(ImageOps.Normalize(ImageFile.Load(file)));
            }
            catch (Exception ex)
            {
                Log.Info("拖入的图片打不开：" + file + "，" + ex.Message);
            }
        }

        if (loaded.Count == 0)
        {
            Notice("拖入的图片打不开");
            return;
        }

        CancelSession();
        _textEditor.Commit();
        _history.Checkpoint(Editor.Items);
        double cw = _baseImage.PixelWidth, ch = _baseImage.PixelHeight;
        var added = new List<Annotation>();
        for (var i = 0; i < loaded.Count; i++)
        {
            var image = loaded[i];
            var fit = Math.Min(1, Math.Min(cw * 0.8 / image.PixelWidth, ch * 0.8 / image.PixelHeight));
            var size = new Size(Math.Max(1, image.PixelWidth * fit), Math.Max(1, image.PixelHeight * fit));
            var centre = at ?? new Point(cw / 2, ch / 2);
            var offset = 24 * i;
            var element = new ImageAnnotation { Image = image, Rect = new Rect(centre.X - size.Width / 2 + offset, centre.Y - size.Height / 2 + offset, size.Width, size.Height) };
            Editor.Items.Add(element);
            added.Add(element);
        }

        UpdateUndoButtons();
        SetTool(AnnotationTool.None);
        SelectElements(added);
        RebuildMosaics();
        Editor.InvalidateVisual();
        Notice(added.Count == 1 ? "已加入 1 张图片（Ctrl+Z 撤销）" : $"已加入 {added.Count} 张图片（Ctrl+Z 撤销）");
    }

    /// <summary>A capture's undo steps know nothing of the picture element: each gets it (at the bottom).</summary>
    public override void AdoptHistory(AnnotationHistory history)
    {
        if (Editor.Items.OfType<ImageAnnotation>().FirstOrDefault(p => p.IsInitialImage) is { } picture)
        {
            var inferLegacyOriginal = _inferLegacyOriginal;
            var insertOriginal = _insertOriginalInHistory;
            history.ForEachStep(step =>
            {
                var images = step.OfType<ImageAnnotation>().ToList();
                if (images.Count == 0 || (insertOriginal && !images.Any(p => p.IsInitialImage)))
                {
                    step.Insert(0, picture.Clone());
                }
                else if (inferLegacyOriginal && !images.Any(p => p.IsInitialImage))
                {
                    images[0].IsInitialImage = true; // v1 editor scene: migrate its old image snapshots as well
                }
            });
        }

        base.AdoptHistory(history);
        // Imported steps remain lazy, but new editor snapshots carry canvas State.
        // A pin-only journal cannot encode that owner state; use the editor's bounded history for new steps.
        _history.StoreSnapshot = null;
        _history.StoreTransformedSteps = null;
    }

    // ------------------------------------------------------------------ open, drop, save, copy, pin

    private void OpenDialog()
    {
        var dialog = new OpenFileDialog { Title = "打开图片", Filter = ImageFile.OpenFilter };
        if (_path != null && Path.GetDirectoryName(_path) is { } directory && Directory.Exists(directory))
        {
            dialog.InitialDirectory = directory;
        }

        if (dialog.ShowDialog(this) == true)
        {
            OpenFile(dialog.FileName);
        }
    }

    /// <summary>新建画布: asks for the size and background, then starts over on an empty canvas.</summary>
    private void NewCanvasDialogAsk()
    {
        var (width, height) = _hasImage ? (_baseImage.PixelWidth, _baseImage.PixelHeight) : (1280, 720);
        if (NewCanvasDialog.Ask(this, width, height, _hasImage ? CanvasColor : Colors.White) is { } chosen)
        {
            NewCanvas(chosen.Width, chosen.Height, chosen.Background);
        }
    }

    /// <summary>An empty canvas of this size and colour (asks first when there are unsaved edits).</summary>
    public bool NewCanvas(int width, int height, Color background)
    {
        if (!ConfirmDiscard())
        {
            return false;
        }

        LoadImage(ImageOps.Blank(width, height), null);
        Editor.Items.Clear(); // no picture element: just the canvas
        SetBitmap(background.A == 0 ? ImageOps.Blank(width, height) : ImageOps.Solid(width, height, background));
        _initial = (CurrentState(), new List<Annotation>());
        UpdateUndoButtons();
        RefreshPanel();
        Fit();
        Notice($"已新建 {width} × {height} 画布：可以粘贴、拖入图片或直接画");
        return true;
    }

    /// <summary>Opens a file here (asks first when the current picture has unsaved edits).</summary>
    public bool OpenFile(string path)
    {
        if (!ConfirmDiscard())
        {
            return false;
        }

        try
        {
            LoadImage(ImageFile.Load(path), path);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("打开图片失败：" + path, ex);
            ThemedMessage.Show(this, "提示", "无法打开这个图片：" + ex.Message, "确定");
            return false;
        }
    }

    private static string? DroppedImage(IDataObject data) => DroppedImages(data).FirstOrDefault();

    private static List<string> DroppedImages(IDataObject data) =>
        data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files
            ? files.Where(ImageFile.IsImage).ToList()
            : new List<string>();

    private void OnDrag(object sender, DragEventArgs e)
    {
        var ok = DroppedImage(e.Data) != null;
        _dropText.Text = _hasImage ? "松开以加入图片（作为元素）" : "松开以打开图片";
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        _dropHint.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        _dropHint.Visibility = Visibility.Collapsed;
        var files = DroppedImages(e.Data);
        if (files.Count > 0)
        {
            var at = e.GetPosition(ImageHost);
            AddPictures(files, ImageHost.IsMouseOver || new Rect(0, 0, ImageHost.ActualWidth, ImageHost.ActualHeight).Contains(at)
                ? new Point(at.X / _zoom, at.Y / _zoom)
                : null);
        }

        e.Handled = true;
    }

    private void MarkKept()
    {
        _unsavedNew = false;
        _savedChange = _history.ChangeCount;
    }

    private protected override void Copy()
    {
        if (CopySelectionOrCanvas()) return; // elements, not the composed canvas picture

        if (_hasImage && ClipboardService.CopyImage(ComposeEditedImage()))
        {
            MarkKept();
        }
    }

    private protected override void Save()
    {
        if (!_hasImage)
        {
            return;
        }

        var name = _path != null && Path.GetExtension(_path).ToLowerInvariant() is not (".gif" or ".ico")
            ? Path.GetFileName(_path)
            : $"Markshot_{DateTime.Now:yyyyMMdd_HHmmss}.png";
        var picture = ComposeEditedImage();
        var path = SaveImageDialog.Ask(this, "保存图片", name, _path != null ? Path.GetDirectoryName(_path) : null, picture);
        if (path == null)
        {
            return;
        }

        try
        {
            ImageFile.Save(picture, path);
            _path = path;
            MarkKept();
            UpdateTitle();
            UpdateStatus();
            ((App)Application.Current).ShowSavedPrompt(path);
        }
        catch (Exception ex)
        {
            Log.Error("保存图片失败", ex);
            ThemedMessage.Show(this, "保存失败", ex.Message, "确定");
        }
    }

    /// <summary>贴到屏幕: the picture as a pin, its annotations still editable there; the editor stays open.</summary>
    private void PinToScreen()
    {
        if (!_hasImage)
        {
            return;
        }

        _textEditor.Commit();
        var composed = ComposeEditedImage();
        var center = PointToScreen(new Point(ActualWidth / 2, ActualHeight / 2));
        var work = Monitors.At((int)center.X, (int)center.Y).WorkArea;
        // Everything goes into the picture: the pin keeps no annotations or steps (less memory, nothing to store).
        var flat = composed;
        var annotations = new List<Annotation>();
        _sourcePin = PinAction != null
            ? PinAction(flat, annotations, composed)
            : ((App)Application.Current).PinFromEditor(flat, annotations, composed, _sourcePin, work);
        _waitingPin = null;
        MarkKept();
        CloseWithoutAsking(); // pinned: the editor's job is done
    }

    // ------------------------------------------------------------------ closing

    /// <summary>True when the current picture may go (saved, or the user said so).</summary>
    private bool ConfirmDiscard()
    {
        if (!IsDirty)
        {
            return true;
        }

        var answer = ThemedMessage.Show(this, "图片还没有保存", "关闭前要保存这张图片吗？", "保存", "不保存", "取消");
        if (answer is 2 or -1)
        {
            return false;
        }

        if (answer == 0)
        {
            Save();
            return !IsDirty;
        }

        return true;
    }

    private void OnClosingEditor(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_forceClose && !ConfirmDiscard())
        {
            e.Cancel = true;
        }
    }

    /// <summary>Closes now (the app is shutting down, tests).</summary>
    public void CloseWithoutAsking()
    {
        if (_closedWindow)
        {
            return;
        }

        _forceClose = true;
        Close();
    }

    private bool _closedWindow;

    /// <summary>Settings saved: the floating bar's order / visibility again.</summary>
    public void ApplyToolbarOrder() => Toolbar.ApplyToolOrderFromConfig();

    private static bool InsideTextBox(DependencyObject? element)
    {
        while (element != null)
        {
            if (element is TextBox)
            {
                return true;
            }

            element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        }

        return false;
    }

    protected override void OnClosed(EventArgs e)
    {
        _closedWindow = true;
        base.OnClosed(e);
    }

    // ------------------------------------------------------------------ 调节框, crop size, reset all, checkerboard

    /// <summary>调节框 applied: the picture element gets that place, size and angle (one undo step; the canvas stays as it is).</summary>
    public void TransformTo(Rect rect, double angle, bool mirrorX = false, bool mirrorY = false)
    {
        if (Target is not { } picture)
        {
            return;
        }

        var turned = Math.Abs(angle - picture.Rotation) > 0.05 || mirrorX || mirrorY;
        GeometryStep(turned ? EditGroup.Turn : EditGroup.Cut, () =>
        {
            picture.Rect = new Rect(rect.X, rect.Y, Math.Clamp(rect.Width, 1, 30000), Math.Clamp(rect.Height, 1, 30000));
            picture.Rotation = angle;
            if (mirrorX)
            {
                AnnotationOps.Mirror(picture, horizontal: true); // pulled through the box: turned over
            }

            if (mirrorY)
            {
                AnnotationOps.Mirror(picture, horizontal: false);
            }
        });
    }

    /// <summary>The target picture's size on the canvas (its top-left stays; the canvas does not change).</summary>
    public void ResizeTo(int width, int height)
    {
        if (Target is { } picture && width >= 1 && height >= 1)
        {
            TransformTo(new Rect(picture.Rect.X, picture.Rect.Y, width, height), picture.Rotation);
        }
    }

    /// <summary>重置所有修改: the picture and annotations as they were when opened (one undo step).</summary>
    public void ResetAll()
    {
        if (_initial is not { } initial || !_hasImage)
        {
            return;
        }

        CancelSession();
        _textEditor.Commit();
        ClearSelection();
        _history.Checkpoint(Editor.Items);
        _beforeGroup.Clear();
        _lastGroup = null;
        ClearGroup();
        Editor.Items.Clear();
        Editor.Items.AddRange(initial.Items.Select(item => item.Clone()));
        RestoreState(initial.State);
        Editor.InvalidateVisual();
        UpdateUndoButtons();
        RefreshPanel();
        Fit();
    }

    /// <summary>The checkerboard behind see-through parts, in the theme's colours.</summary>
    private static Brush CheckerBrush()
    {
        var (light, dark) = Theme.IsLight
            ? (Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0xE3, 0xE3, 0xE3))
            : (Color.FromRgb(0x2F, 0x2F, 0x2F), Color.FromRgb(0x3C, 0x3C, 0x3C));
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(new SolidColorBrush(light), null, new RectangleGeometry(new Rect(0, 0, 12, 12))));
        var squares = new GeometryGroup();
        squares.Children.Add(new RectangleGeometry(new Rect(0, 0, 6, 6)));
        squares.Children.Add(new RectangleGeometry(new Rect(6, 6, 6, 6)));
        group.Children.Add(new GeometryDrawing(new SolidColorBrush(dark), null, squares));
        var brush = new DrawingBrush(group) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 12, 12), ViewportUnits = BrushMappingMode.Absolute };
        brush.Freeze();
        return brush;
    }

    private void OnThemeChanged() => _checker.Fill = CheckerBrush();

    /// <summary>The crop's size label, typed into like the capture's: Enter (or clicking elsewhere) applies.</summary>
    private void BuildCropSize()
    {
        _cropSize.SetResourceReference(Border.BackgroundProperty, Theme.Key(0xCD141414));
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var box in new[] { _cropWidth, _cropHeight })
        {
            box.Style = (Style)Application.Current.FindResource("SizeLabelField");
            box.ToolTip = ReferenceEquals(box, _cropWidth) ? "宽（像素），可直接修改，Enter 应用" : "高（像素），可直接修改，Enter 应用";
            box.PreviewKeyDown += (_, e) =>
            {
                if (AnnotationOps.RealKey(e) == Key.Enter)
                {
                    ApplyCropSize();
                    Keyboard.Focus(this); // the next Enter applies the crop / 调节框
                    e.Handled = true;
                }
                else if (AnnotationOps.RealKey(e) == Key.Escape)
                {
                    PlaceCropSize(force: true);
                    ReclaimKeyboard();
                    e.Handled = true;
                }
            };
            box.LostKeyboardFocus += (_, _) => ApplyCropSize();
        }

        row.Children.Add(_cropWidth);
        row.Children.Add(new TextBlock { Text = "×", Foreground = Brushes.LightGray, FontSize = 12, Margin = new Thickness(1, 0, 1, 0), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(_cropHeight);
        _cropSize.Child = row;
        UiScale.Attach(_cropSize);
    }

    private void PlaceCropSize() => PlaceCropSize(force: false);

    private void PlaceCropSize(bool force)
    {
        if (_overlay is not { Mode: EditorOverlayMode.Crop or EditorOverlayMode.Transform } overlay)
        {
            _cropSize.Visibility = Visibility.Collapsed;
            return;
        }

        // Crop: its rectangle; 调节框: the size the picture gets, placed above the (turned) box.
        var transform = overlay.Mode == EditorOverlayMode.Transform;
        var crop = transform ? overlay.TransformRect : overlay.Crop;
        var place = transform ? overlay.TransformBounds : crop;
        if (force || !_cropWidth.IsKeyboardFocusWithin)
        {
            _cropWidth.Text = ((int)Math.Round(crop.Width)).ToString(CultureInfo.InvariantCulture);
        }

        if (force || !_cropHeight.IsKeyboardFocusWithin)
        {
            _cropHeight.Text = ((int)Math.Round(crop.Height)).ToString(CultureInfo.InvariantCulture);
        }

        _cropSize.Visibility = Visibility.Visible;
        _cropSize.UpdateLayout();
        var corner = ImageHost.TranslatePoint(new Point(place.X * _zoom, place.Y * _zoom), _toolbarLayer);
        var top = corner.Y - _cropSize.ActualHeight - 4;
        Canvas.SetLeft(_cropSize, Math.Round(corner.X));
        Canvas.SetTop(_cropSize, Math.Round(top < 2 ? corner.Y + 4 : top));
    }

    /// <summary>The typed crop size: from the crop's top-left corner, kept inside the picture.</summary>
    public void ApplyCropSize()
    {
        if (_overlay is not { Mode: EditorOverlayMode.Crop or EditorOverlayMode.Transform } overlay)
        {
            return;
        }

        if (overlay.Mode == EditorOverlayMode.Transform)
        {
            // 调节框: the typed size, around the box's centre.
            if (int.TryParse(_cropWidth.Text.Trim(), out var w) && int.TryParse(_cropHeight.Text.Trim(), out var h) && w >= 1 && h >= 1)
            {
                var r = overlay.TransformRect;
                w = Math.Min(w, 30000);
                h = Math.Min(h, 30000);
                overlay.TransformRect = new Rect(r.X + (r.Width - w) / 2, r.Y + (r.Height - h) / 2, w, h);
                overlay.InvalidateVisual();
                UpdateSessionBar();
            }

            PlaceCropSize(force: true);
            return;
        }

        var crop = overlay.Crop;
        if (int.TryParse(_cropWidth.Text.Trim(), out var width) && int.TryParse(_cropHeight.Text.Trim(), out var height))
        {
            // Typed sizes may exceed the canvas (the crop grows it when applied), but not move its corner.
            width = Math.Clamp(width, 2, 30000);
            height = Math.Clamp(height, 2, 30000);
            overlay.Crop = new Rect(crop.X, crop.Y, width, height);
            overlay.InvalidateVisual();
            UpdateSessionBar();
        }

        PlaceCropSize(force: true);
    }

    public void TypeCropSize(int width, int height)
    {
        _cropWidth.Text = width.ToString(CultureInfo.InvariantCulture);
        _cropHeight.Text = height.ToString(CultureInfo.InvariantCulture);
        ApplyCropSize();
    }

    /// <summary>Undo / redo for callers outside the annotation code (tests, menus).</summary>
    public void UndoStep() => Undo();

    public void RedoStep() => Redo();
}
