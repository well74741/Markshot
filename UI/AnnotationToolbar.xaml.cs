using Markshot.Annotations;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace Markshot.UI;

public enum AnnotationToolbarMode
{
    Capture,
    Pin,
    Editor
}

public partial class AnnotationToolbar : UserControl
{
    private static readonly Color[] Palette =
    {
        Color.FromRgb(0xFF, 0x1E, 0x1E),
        Color.FromRgb(0xE4, 0xC4, 0x5A),
        Color.FromRgb(0x68, 0xB6, 0x6B),
        Color.FromRgb(0x5C, 0x8F, 0xE6),
        Color.FromRgb(0x20, 0x20, 0x20),
        Colors.White
    };

    private enum ToolFamily
    {
        None,
        Select,
        Shape,
        Line,
        Pen,
        Mosaic,
        Watermark,
        Text,
        Number,
        Eraser
    }

    private readonly List<System.Windows.Shapes.Ellipse> _swatches = new();
    private bool _configuring;
    private AnnotationTool _tool = AnnotationTool.Select;
    private Annotation? _selection;
    private Color _color = Palette[0];
    private Color _customColor = Color.FromRgb(0xFF, 0x1E, 0x1E);
    private double _thickness = 3;
    private double _corner;
    private bool _fill;
    private Color _strokeColor = Colors.White;
    private double _strokeWidth;
    private bool _textBold;
    private bool _textItalic;
    private double _mosaicLevel = 12;
    private double _watermarkOpacity = 0.25;
    private double _watermarkAngle = -24;
    private double _eraserOpacity = 1;
    private double _highlighterOpacity = PenAnnotation.DefaultHighlighterOpacity;
    private double _opacity = 1;

    // Each tool remembers its own opacity too (Ctrl+wheel presets it).
    private readonly Dictionary<AnnotationTool, double> _toolOpacity = new();
    private bool _textBackground;
    private bool _dragging;
    private Point _dragStart;
    private double _dragLeft;
    private double _dragTop;
    private AnnotationToolbarMode _mode = AnnotationToolbarMode.Capture;

    // Each tool remembers its own size: a 3px pen must not turn new text into 8px text.
    private readonly Dictionary<AnnotationTool, double> _toolSizes = new()
    {
        [AnnotationTool.Rectangle] = 3,
        [AnnotationTool.Ellipse] = 3,
        [AnnotationTool.Line] = 3,
        [AnnotationTool.Arrow] = 4,
        [AnnotationTool.Polyline] = 3,
        [AnnotationTool.Pen] = 3,
        [AnnotationTool.Highlighter] = 4,
        [AnnotationTool.Text] = 20,
        [AnnotationTool.Number] = 14,
        [AnnotationTool.Mosaic] = 12,
        [AnnotationTool.MosaicBrush] = 24,
        [AnnotationTool.Watermark] = 24,
        [AnnotationTool.Eraser] = 16,
        [AnnotationTool.Cutout] = 16
    };

    // Variant last chosen per tool button: the button shows it and activates it.
    private readonly Dictionary<ToolFamily, AnnotationTool> _familyChoice = new()
    {
        [ToolFamily.Shape] = AnnotationTool.Rectangle,
        [ToolFamily.Pen] = AnnotationTool.Pen,
        [ToolFamily.Line] = AnnotationTool.Arrow,
        [ToolFamily.Text] = AnnotationTool.Text,
        [ToolFamily.Mosaic] = AnnotationTool.Mosaic,
        [ToolFamily.Eraser] = AnnotationTool.Eraser,
        [ToolFamily.Number] = AnnotationTool.Number
    };

    public event Action<AnnotationTool>? ToolChanged;

    /// <summary>The bar was moved by its grip (inside a canvas).</summary>
    public event Action? DragFinished;
    public event Action<AnnotationTool>? VariantChanged;
    public event Action? SettingsChanged;
    public event Action? UndoRequested;
    public event Action? RedoRequested;
    public event Action? CopyRequested;
    public event Action? SaveRequested;
    public event Action? PinRequested;
    public event Action? TranslateRequested;
    public event Action? OcrRequested;
    public event Action? CloseRequested;

    /// <summary>清空批注 (capture and pin bars).</summary>
    public event Action? ClearRequested;
    public event Action? ApplyRequested;
    public event Action? RecordRequested;
    public event Action? ScrollRequested;
    public event Action? EditRequested;
    public event Action? OpenRequested;

    public event Action? NewRequested;
    public event Action? PasteRequested;

    /// <summary>The watermark switch: true = show a watermark, false = remove it.</summary>
    public event Action<bool>? WatermarkToggled;
    public event Action<bool>? TranslateToggled;

    public AnnotationToolbar()
    {
        InitializeComponent();
        if (Content is FrameworkElement root)
        {
            UiScale.Attach(root); // the control's own size includes the scale: placement code keeps working
        }

        LoadToolSizes();
        // Theme switches are heard only while the bar is on screen: a bar never shown (a pin's, until it is edited)
        // never gets Unloaded, and a static event would hold it — and its pin with the pictures — for good.
        Unloaded += (_, _) => Theme.Changed -= UpdateSwatches;
        Loaded += (_, _) =>
        {
            Theme.Changed -= UpdateSwatches;
            Theme.Changed += UpdateSwatches;
            UpdateSwatches(); // a switch while it was away
        };
        // Presses on the bar's own background stay here (a pin window would take them as a click
        // on empty canvas and drop the selection, closing this row).
        MouseDown += (_, e) => e.Handled = true;
        SliderDragBehavior.Enable(WidthSlider);
        SliderDragBehavior.Enable(CornerSlider);
        SliderDragBehavior.Enable(SoftnessSlider);
        SliderDragBehavior.Enable(StrokeSlider);
        SliderDragBehavior.Enable(LevelSlider);
        SliderDragBehavior.Enable(OpacitySlider);
        SliderDragBehavior.Enable(AngleSlider);
        InitPalette();
        SetTool(AnnotationTool.Select, notify: false);
        SetMode(AnnotationToolbarMode.Capture);
        UpdateScrollIcon();
    }

    public AnnotationTool Tool => _tool;

    public Color Color => _color;

    public double Thickness => _thickness;

    public bool FillEnabled => _fill;

    public double CornerRadius => _corner;

    /// <summary>软边 of new pen strokes: how much of the width is feathered (0…1).</summary>
    public double Softness => _softness / 100;

    private double _softness;

    private void ShowSoftness(double percent)
    {
        _softness = Math.Clamp(percent, 0, 100);
        var configuring = _configuring;
        _configuring = true;
        SoftnessSlider.Value = _softness;
        _configuring = configuring;
        SoftnessValue.Text = ((int)Math.Round(_softness)).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>One wheel notch (Shift + wheel): 5 %, through the slider so a selected stroke follows.</summary>
    public void NudgeSoftness(int delta) =>
        SoftnessSlider.Value = Math.Clamp(Math.Round(_softness / 5) * 5 + Math.Sign(delta) * 5, 0, 100);

    private void Softness_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_configuring || SoftnessValue == null)
        {
            return;
        }

        _softness = e.NewValue;
        SoftnessValue.Text = ((int)Math.Round(e.NewValue)).ToString(CultureInfo.InvariantCulture);
        if (_softnessIsEraser && App.Config is { } eraserConfig)
        {
            eraserConfig.EraserSoftness = (int)Math.Round(e.NewValue);
        }
        else if (_selection == null && App.Config is { } config)
        {
            config.PenSoftness = (int)Math.Round(e.NewValue); // the next stroke, the next capture
        }

        SettingsChanged?.Invoke();
    }

    public bool AutoTranslate => TranslateToggle.IsChecked == true;

    public bool StrokeEnabled => _strokeWidth > 0;

    public Color StrokeColor => _strokeColor;

    public double StrokeWidth => _strokeWidth;

    public bool TextBold => _textBold;

    public bool TextItalic => _textItalic;

    /// <summary>Mosaic block size (strength).</summary>
    public double MosaicLevel => _mosaicLevel;

    private double _mosaicBlur = 12;
    private double _mosaicFeather = 10;
    private bool _mosaicGaussian;

    /// <summary>高斯模糊 strength (pixels).</summary>
    public double MosaicBlur => _mosaicBlur;

    /// <summary>马赛克 type: 高斯模糊 (else 色块).</summary>
    public bool MosaicGaussian => _mosaicGaussian;

    /// <summary>The soft edge of a 高斯模糊 (pixels).</summary>
    public double MosaicFeather => _mosaicFeather;

    private void MosaicKind_Click(object sender, RoutedEventArgs e)
    {
        _mosaicGaussian = ReferenceEquals(sender, KindGaussianToggle);
        var was = _configuring;
        _configuring = true;
        ConfigureForTool(_tool, _selection); // 程度 (blocks) or 程度 + 柔边 (blur)
        _configuring = was;
        if (!_configuring)
        {
            SettingsChanged?.Invoke();
        }
    }

    private void MosaicFeather_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (MosaicFeatherValue == null)
        {
            return;
        }

        MosaicFeatherValue.Text = ((int)Math.Round(e.NewValue)).ToString(CultureInfo.InvariantCulture);
        if (_configuring)
        {
            return;
        }

        _mosaicFeather = Math.Round(e.NewValue);
        SettingsChanged?.Invoke();
    }

    private void Blur_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (BlurValue == null)
        {
            return;
        }

        BlurValue.Text = ((int)Math.Round(e.NewValue)).ToString(CultureInfo.InvariantCulture);
        if (_configuring)
        {
            return;
        }

        _mosaicBlur = Math.Round(e.NewValue);
        SettingsChanged?.Invoke();
    }

    private void ShowBlur()
    {
        var was = _configuring;
        _configuring = true;
        BlurSlider.Value = Math.Clamp(_mosaicBlur, BlurSlider.Minimum, BlurSlider.Maximum);
        BlurValue.Text = ((int)_mosaicBlur).ToString(CultureInfo.InvariantCulture);
        MosaicFeatherSlider.Value = _mosaicFeather;
        MosaicFeatherValue.Text = ((int)_mosaicFeather).ToString(CultureInfo.InvariantCulture);
        KindPixelToggle.IsChecked = !_mosaicGaussian;
        KindGaussianToggle.IsChecked = _mosaicGaussian;
        _configuring = was;
    }

    public double WatermarkOpacity => _watermarkOpacity;

    public double WatermarkAngle => _watermarkAngle;

    /// <summary>How strongly the eraser erases (its opacity), 0.05–1.</summary>
    public double EraserOpacity => _eraserOpacity;

    /// <summary>软边 of the eraser (0…1), kept apart from the pen's.</summary>
    public double EraserSoftness => Math.Clamp((App.Config?.EraserSoftness ?? 0) / 100.0, 0, 1);

    private bool _softnessIsEraser; // the 软边 slider shows the eraser's value

    /// <summary>Opacity of new / selected elements (0.05–1).</summary>
    public double ElementOpacity => _opacity;

    /// <summary>Opacity shared by all highlighter strokes (0.05–1, default 50 %).</summary>
    public double HighlighterOpacity => _highlighterOpacity;

    private bool HighlighterActive => _tool == AnnotationTool.Highlighter || _selection is PenAnnotation { Highlight: true } and not CutoutAnnotation and not PolylineAnnotation;

    private double ActiveOpacity => WatermarkActive ? _watermarkOpacity : HighlighterActive ? _highlighterOpacity : _opacity;

    /// <summary>The watermark keeps its own 透明度 slider.</summary>
    private bool WatermarkActive => _selection is WatermarkAnnotation || (_selection == null && _tool == AnnotationTool.Watermark);

    /// <summary>Ctrl+wheel with a tool active: presets the next element's opacity (5 % a notch).</summary>
    public void NudgeOpacity(int delta)
    {
        if (WatermarkActive)
        {
            OpacitySlider.Value = Math.Clamp(Math.Round(_watermarkOpacity * 100) + Math.Sign(delta) * 5, OpacitySlider.Minimum, OpacitySlider.Maximum);
            return;
        }

        if (HighlighterActive)
        {
            OpacitySlider.Value = Math.Clamp(Math.Round(_highlighterOpacity * 100) + Math.Sign(delta) * 5, OpacitySlider.Minimum, OpacitySlider.Maximum);
            return;
        }

        SetOpacity(_opacity + Math.Sign(delta) * 0.05);
    }

    /// <summary>Sets the opacity (Ctrl+wheel); remembered for the current tool or follows the selection.</summary>
    public void SetOpacity(double opacity, bool remember = true)
    {
        if (HighlighterActive)
        {
            _highlighterOpacity = Math.Clamp(Math.Round(opacity, 2), 0.05, 1);
            var configuring = _configuring;
            _configuring = true;
            OpacitySlider.Value = Math.Round(_highlighterOpacity * 100);
            OpacityValue.Text = $"{Math.Round(_highlighterOpacity * 100)}%";
            _configuring = configuring;
            UpdateSwatches();
            return;
        }

        _opacity = Math.Clamp(Math.Round(opacity, 2), 0.05, 1);
        if (remember && _selection == null && _tool is not AnnotationTool.None and not AnnotationTool.Select)
        {
            _toolOpacity[_tool] = _opacity;
        }

        UpdateSwatches();
    }

    public bool TextBackground => _textBackground;

    public void SetMode(AnnotationToolbarMode mode)
    {
        _mode = mode;
        CaptureActions.Visibility = mode == AnnotationToolbarMode.Capture ? Visibility.Visible : Visibility.Collapsed;
        PinActions.Visibility = mode == AnnotationToolbarMode.Pin ? Visibility.Visible : Visibility.Collapsed;
        EditorActions.Visibility = mode == AnnotationToolbarMode.Editor ? Visibility.Visible : Visibility.Collapsed;
        ToolSelect.Visibility = mode == AnnotationToolbarMode.Editor ? Visibility.Visible : Visibility.Collapsed;
        ToolSelect.IsChecked = mode == AnnotationToolbarMode.Editor && _tool is AnnotationTool.None or AnnotationTool.Select;
        DragHandle.Visibility = Visibility.Visible;
        ApplyToolOrderFromConfig();
    }

    public void ApplyToolOrderFromConfig()
    {
        var config = App.Config;
        ApplyToolOrder(
            _mode switch { AnnotationToolbarMode.Capture => config.CaptureToolOrder, AnnotationToolbarMode.Editor => config.EditorToolOrder, _ => config.PinToolOrder },
            _mode switch { AnnotationToolbarMode.Capture => config.CaptureToolHidden, AnnotationToolbarMode.Editor => config.EditorToolHidden, _ => config.PinToolHidden });
        ApplyChevrons(config.HideToolChevrons);
        ApplyActionOrder(EditorActions, config.EditorActionOrder, config.EditorActionHidden, ToolbarCatalog.EditorActions);
        ApplyActionOrder(CaptureActions, config.CaptureActionOrder, config.CaptureActionHidden, ToolbarCatalog.CaptureActions);
        ApplyActionOrder(PinActions, config.PinActionOrder, config.PinActionHidden, ToolbarCatalog.PinActions);
    }

    // Each tool button (+ its menu arrow) sits in its own panel so it moves as one when reordering.
    private readonly Dictionary<string, StackPanel> _groupPanels = new();
    private ReorderBehavior? _toolsReorder;
    private ReorderBehavior? _captureActionsReorder;
    private ReorderBehavior? _pinActionsReorder;

    public void ApplyToolOrder(string? order, string? hidden)
    {
        if (ToolItems == null)
        {
            return;
        }

        var groups = new Dictionary<string, FrameworkElement[]>
        {
            ["Shape"] = new FrameworkElement[] { ToolShape, ShapeChevron },
            ["Pen"] = new FrameworkElement[] { ToolPen, PenChevron },
            ["Arrow"] = new FrameworkElement[] { ToolArrow, ArrowChevron },
            ["Text"] = new FrameworkElement[] { ToolText, TextChevron },
            ["Number"] = new FrameworkElement[] { ToolNumber },
            ["Mosaic"] = new FrameworkElement[] { ToolMosaic, MosaicChevron },
            ["Eraser"] = new FrameworkElement[] { ToolEraser, EraserChevron }
        };
        var hiddenSet = ToolbarCatalog.Set(hidden);

        ToolItems.Children.Clear();
        foreach (var key in ToolbarCatalog.Order(order, ToolbarCatalog.Tools))
        {
            if (!_groupPanels.TryGetValue(key, out var panel))
            {
                panel = new StackPanel { Orientation = Orientation.Horizontal, Tag = key, Background = Brushes.Transparent };
                foreach (var element in groups[key])
                {
                    (element.Parent as Panel)?.Children.Remove(element);
                    element.Visibility = Visibility.Visible;
                    panel.Children.Add(element);
                }

                _groupPanels[key] = panel;
            }

            panel.Visibility = hiddenSet.Contains(key) ? Visibility.Collapsed : Visibility.Visible;
            ToolItems.Children.Add(panel);
        }

        if (_toolsReorder == null)
        {
            // Long-press a tool to pick it up, drag it sideways to move it.
            _toolsReorder = new ReorderBehavior(ToolItems);
            _toolsReorder.Reordered += keys => SaveOrder(keys, tools: true);
            _captureActionsReorder = new ReorderBehavior(CaptureActions);
            _captureActionsReorder.Reordered += keys => SaveOrder(keys, tools: false);
            _pinActionsReorder = new ReorderBehavior(PinActions);
            _pinActionsReorder.Reordered += keys => SaveOrder(keys, tools: false);
            var editorActionsReorder = new ReorderBehavior(EditorActions);
            editorActionsReorder.Reordered += keys => SaveOrder(keys, tools: false);
        }
    }

    /// <summary>Orders / hides the action buttons (by their Tag).</summary>
    private static void ApplyActionOrder(Panel panel, string? order, string? hidden, string[] defaults)
    {
        var hiddenSet = ToolbarCatalog.Set(hidden);
        var byKey = panel.Children.OfType<FrameworkElement>().ToDictionary(child => child.Tag as string ?? "", child => child);
        panel.Children.Clear();
        foreach (var key in ToolbarCatalog.Order(order, defaults))
        {
            if (byKey.TryGetValue(key, out var element))
            {
                element.Visibility = hiddenSet.Contains(key) ? Visibility.Collapsed : Visibility.Visible;
                panel.Children.Add(element);
            }
        }
    }

    private void SaveOrder(IReadOnlyList<string> keys, bool tools)
    {
        if (App.Config is not { } config)
        {
            return;
        }

        var text = string.Join(",", keys);
        switch (_mode, tools)
        {
            case (AnnotationToolbarMode.Capture, true): config.CaptureToolOrder = text; break;
            case (AnnotationToolbarMode.Capture, false): config.CaptureActionOrder = text; break;
            case (AnnotationToolbarMode.Editor, true): config.EditorToolOrder = text; break;
            case (AnnotationToolbarMode.Editor, false): config.EditorActionOrder = text; break;
            case (_, true): config.PinToolOrder = text; break;
            default: config.PinActionOrder = text; break;
        }

        config.Save();
    }

    public void SetTool(AnnotationTool tool, bool notify = false)
    {
        _configuring = true;
        _tool = tool;
        if (_selection != null && tool is not AnnotationTool.None and not AnnotationTool.Select && FamilyOf(tool) != FamilyOf(_selection))
        {
            // Another tool while an element is selected: the window drops the selection; the tool shows its own size
            // (it took the selected 序号's size, and the pen then drew — and remembered — that).
            _selection = null;
        }

        ShowChoice(tool);
        CheckMainButton(tool);
        ConfigureForTool(tool, _selection);
        _configuring = false;

        if (notify)
        {
            ToolChanged?.Invoke(tool);
        }
    }

    public void DeactivateTools()
    {
        _configuring = true;
        _tool = AnnotationTool.None;
        ToolShape.IsChecked = false;
        ToolPen.IsChecked = false;
        ToolArrow.IsChecked = false;
        ToolText.IsChecked = false;
        ToolNumber.IsChecked = false;
        ToolMosaic.IsChecked = false;
        ToolEraser.IsChecked = false;
        ToolSelect.IsChecked = IsEditorMode; // no tool in hand: the editor is in 选择
        SettingsHost.IsOpen = false;
        _configuring = false;
        ToolChanged?.Invoke(AnnotationTool.None);
    }

    public void SetSelection(Annotation? annotation)
    {
        _selection = annotation;
        _configuring = true;
        if (_tool is AnnotationTool.Select or AnnotationTool.None)
        {
            if (annotation == null)
            {
                SettingsHost.IsOpen = false;
            }
            else
            {
                ConfigureForTool(AnnotationTool.Select, annotation);
            }
        }

        _configuring = false;
    }

    /// <summary>吸色: the colour taken from the picture becomes the custom colour in use (SettingsChanged).</summary>
    public void PickColor(Color color)
    {
        _customColor = Color.FromRgb(color.R, color.G, color.B);
        _color = _customColor;
        UpdateSwatches();
        SettingsChanged?.Invoke();
    }

    public void SetColor(Color color)
    {
        _color = color;
        UpdateSwatches();
    }

    /// <summary>Shows an annotation's style (size, colour, bold…) without raising SettingsChanged.</summary>
    public void SyncFrom(Annotation annotation)
    {
        _configuring = true;
        SyncFromAnnotation(annotation);
        _configuring = false;
    }

    public void SetThickness(double thickness)
    {
        _configuring = true;
        _thickness = thickness;
        RememberSize();
        WidthSlider.Value = Math.Clamp(thickness, WidthSlider.Minimum, WidthSlider.Maximum);
        WidthValue.Text = ((int)Math.Round(_thickness)).ToString(CultureInfo.InvariantCulture);
        _configuring = false;
    }

    public void SetFill(bool fill)
    {
        _configuring = true;
        _fill = fill;
        FillToggle.IsChecked = fill;
        _configuring = false;
    }

    public void SetCorner(double corner)
    {
        _configuring = true;
        _corner = corner;
        CornerSlider.Value = Math.Clamp(corner, CornerSlider.Minimum, CornerSlider.Maximum);
        CornerValue.Text = ((int)Math.Round(_corner)).ToString(CultureInfo.InvariantCulture);
        _configuring = false;
    }

    public void SetStroke(bool enabled, Color color, double width)
    {
        _configuring = true;
        _strokeColor = color;
        _strokeWidth = enabled ? Math.Clamp(width, 0.5, 8) : 0;
        StrokeSlider.Value = _strokeWidth;
        StrokeValue.Text = ((int)Math.Round(_strokeWidth)).ToString(CultureInfo.InvariantCulture);
        StrokeColorCircle.Fill = new SolidColorBrush(_strokeColor);
        _configuring = false;
    }

    public void RefreshUndo(bool canUndo, bool canRedo)
    {
        UndoButton.IsEnabled = canUndo;
    }

    /// <summary>The inner shade is clipped to the bar's rounded outline.</summary>
    private void ClipBarShade()
    {
        BarShadeClip.Clip = new RectangleGeometry(new Rect(0, 0, BarShadeClip.ActualWidth, BarShadeClip.ActualHeight), 9, 9);
    }

    private void InitPalette()
    {
        BarShadeClip.SizeChanged += (_, _) => ClipBarShade();
        foreach (var color in Palette)
        {
            var swatch = new System.Windows.Shapes.Ellipse
            {
                Width = 20,
                Height = 20,
                Fill = new SolidColorBrush(color),
                StrokeThickness = 1,
                Margin = new Thickness(3, 0, 3, 0),
                Cursor = Cursors.Hand,
                SnapsToDevicePixels = false,
                UseLayoutRounding = false,
                ToolTip = $"#{color.R:X2}{color.G:X2}{color.B:X2}"
            };

            swatch.RenderTransformOrigin = new Point(0.5, 0.5);
            swatch.RenderTransform = new ScaleTransform(1, 1);
            swatch.MouseEnter += (_, _) => HoverScale(swatch, 1.15);
            swatch.MouseLeave += (_, _) => HoverScale(swatch, 1);
            swatch.MouseLeftButtonDown += (_, e) =>
            {
                _color = color;
                UpdateSwatches();
                SettingsChanged?.Invoke();
                e.Handled = true;
            };

            _swatches.Add(swatch);
            ColorPanel.Children.Add(swatch);
        }

        UpdateSwatches();
    }

    private static void HoverScale(FrameworkElement element, double to)
    {
        if (element.RenderTransform is not ScaleTransform scale)
        {
            return;
        }

        var animation = new System.Windows.Media.Animation.DoubleAnimation(to, Motion.Fast) { EasingFunction = Motion.Ease };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
    }

    private void UpdateSwatches()
    {
        for (var i = 0; i < _swatches.Count; i++)
        {
            var selected = Palette[i] == _color;
            _swatches[i].StrokeThickness = selected ? 2 : 1;
            _swatches[i].Stroke = Theme.Brush(selected ? 0xFFFFFFFF : 0x5AFFFFFF);
        }

        // The custom button always previews the current colour at the current opacity.
        var custom = !Palette.Contains(_color);
        var activeOpacity = ActiveOpacity;
        CustomColorInner.Fill = new SolidColorBrush(Color.FromArgb((byte)Math.Round(activeOpacity * 255), _color.R, _color.G, _color.B));
        var percent = (int)Math.Round(activeOpacity * 100);
        OpacityHint.Text = $"{percent}%";
        OpacityHint.Visibility = percent < 100 ? Visibility.Visible : Visibility.Collapsed;
        CustomColorButton.ToolTip = $"自定义颜色 #{_color.R:X2}{_color.G:X2}{_color.B:X2} · 透明度 {percent}%（Ctrl+滚轮）";
        CustomColorInner.Stroke = Theme.Brush(custom ? 0xFFFFFFFF : 0x5AFFFFFF);
        CustomColorInner.StrokeThickness = custom ? 2 : 1;
    }

    private void CheckMainButton(AnnotationTool tool)
    {
        var family = FamilyOf(tool);
        ToolSelect.IsChecked = IsEditorMode && tool is AnnotationTool.None or AnnotationTool.Select;
        ToolShape.IsChecked = family == ToolFamily.Shape;
        ToolPen.IsChecked = family == ToolFamily.Pen;
        ToolArrow.IsChecked = family == ToolFamily.Line;
        ToolText.IsChecked = family is ToolFamily.Text or ToolFamily.Watermark;
        ToolNumber.IsChecked = family == ToolFamily.Number;
        ToolMosaic.IsChecked = family == ToolFamily.Mosaic;
        ToolEraser.IsChecked = family == ToolFamily.Eraser;
    }

    private void ConfigureForTool(AnnotationTool tool, Annotation? annotation)
    {
        var family = FamilyOf(tool);
        if (family == ToolFamily.Select && annotation != null)
        {
            family = FamilyOf(annotation);
        }

        if (family is ToolFamily.None or ToolFamily.Select)
        {
            SettingsHost.IsOpen = false; // slides closed with its current content
            return;
        }

        HideVariants();
        SettingsHost.IsOpen = true;
        WidthGroup.Visibility = Visibility.Visible;
        ColorSection.Visibility = Visibility.Visible;
        StrokeGroup.Visibility = Visibility.Collapsed;
        TextStyleGroup.Visibility = Visibility.Collapsed;
        LevelGroup.Visibility = Visibility.Collapsed;
        BlurGroup.Visibility = Visibility.Collapsed;
        OpacityGroup.Visibility = Visibility.Collapsed;
        AngleGroup.Visibility = Visibility.Collapsed;
        FillToggle.Visibility = Visibility.Collapsed;
        CornerGroup.Visibility = Visibility.Collapsed;
        SoftnessGroup.Visibility = Visibility.Collapsed;
        NumberStyleGroup.Visibility = Visibility.Collapsed;
        _softnessIsEraser = false;
        WidthLabel.Text = "粗细";
        WidthSlider.Minimum = 1;
        WidthSlider.Maximum = 16;

        switch (family)
        {
            case ToolFamily.None:
            case ToolFamily.Select:
                SettingsHost.IsOpen = false;
                return;

            case ToolFamily.Eraser:
                // Eraser: 擦除 / 抠除, width and opacity (how strongly it erases).
                EraserModes.Visibility = Visibility.Visible;
                WidthSlider.Minimum = 4;
                WidthSlider.Maximum = 80;
                OpacityGroup.Visibility = Visibility.Visible;
                ColorSection.Visibility = Visibility.Collapsed;
                if (tool != AnnotationTool.Cutout)
                {
                    // 擦除 has a 软边 too (抠除 cuts a clean hole).
                    _softnessIsEraser = true;
                    SoftnessGroup.Visibility = Visibility.Visible;
                    ShowSoftness(App.Config?.EraserSoftness ?? 0);
                }

                break;

            case ToolFamily.Shape:
                RectVariants.Visibility = Visibility.Visible;
                FillToggle.Visibility = Visibility.Visible;
                CornerGroup.Visibility = Visibility.Visible;
                break;

            case ToolFamily.Line:
                if (annotation is not PolylineAnnotation)
                {
                    LineVariants.Visibility = Visibility.Visible;
                }

                if (tool == AnnotationTool.Arrow || annotation is ArrowAnnotation)
                {
                    ArrowStyleGroup.Visibility = Visibility.Visible;
                }

                break;

            case ToolFamily.Pen:
                PenVariants.Visibility = Visibility.Visible;
                WidthSlider.Maximum = 100;
                SoftnessGroup.Visibility = Visibility.Visible;
                if (tool == AnnotationTool.Highlighter || annotation is PenAnnotation { Highlight: true } and not CutoutAnnotation and not PolylineAnnotation)
                {
                    OpacityGroup.Visibility = Visibility.Visible;
                }

                ShowSoftness(tool is AnnotationTool.None or AnnotationTool.Select && annotation is PenAnnotation stroke
                    ? stroke.Softness * 100
                    : App.Config?.PenSoftness ?? 0);
                break;

            case ToolFamily.Text:
                if (annotation == null)
                {
                    TextVariants.Visibility = Visibility.Visible; // 文字 / 水印
                }

                WidthLabel.Text = "字号";
                WidthSlider.Minimum = 10;
                WidthSlider.Maximum = 96;
                TextStyleGroup.Visibility = Visibility.Visible;
                StrokeGroup.Visibility = Visibility.Visible;
                break;

            case ToolFamily.Watermark:
                // Watermark: 文字 / 水印, the on / off switch, size, tilt, opacity and colour.
                TextVariants.Visibility = Visibility.Visible;
                WatermarkGroup.Visibility = Visibility.Visible;
                WidthLabel.Text = "大小";
                WidthSlider.Minimum = 10;
                WidthSlider.Maximum = 120;
                AngleGroup.Visibility = Visibility.Visible;
                break; // (its opacity: Ctrl + wheel or the colour window; shown beside the colour below 100 %)

            case ToolFamily.Mosaic:
                MosaicVariants.Visibility = Visibility.Visible;
                if (tool == AnnotationTool.MosaicBrush || annotation is MosaicBrushAnnotation)
                {
                    WidthLabel.Text = "粗细";
                    WidthSlider.Minimum = 4;
                    WidthSlider.Maximum = 80;
                    ColorSection.Visibility = Visibility.Collapsed;
                }
                else
                {
                    WidthGroup.Visibility = Visibility.Collapsed;
                    ColorSection.Visibility = Visibility.Collapsed;
                }

                // 色块: their size; 高斯模糊: its strength and soft edge.
                _mosaicGaussian = annotation switch
                {
                    MosaicAnnotation shownBox => shownBox.Gaussian,
                    MosaicBrushAnnotation shownBrush => shownBrush.Gaussian,
                    _ => _mosaicGaussian
                };
                LevelGroup.Visibility = _mosaicGaussian ? Visibility.Collapsed : Visibility.Visible;
                BlurGroup.Visibility = _mosaicGaussian ? Visibility.Visible : Visibility.Collapsed;
                ShowBlur();
                break;

            case ToolFamily.Number:
                if (annotation == null)
                {
                    NumberVariants.Visibility = Visibility.Visible; // 序号 / 聚焦
                }

                if (tool == AnnotationTool.Spotlight || annotation is SpotlightAnnotation)
                {
                    // 聚焦: shape, darkness and soft edge; no size, no colour.
                    WidthGroup.Visibility = Visibility.Collapsed;
                    ColorSection.Visibility = Visibility.Collapsed;
                    SpotlightGroup.Visibility = Visibility.Visible;
                    var spot = annotation as SpotlightAnnotation;
                    _spotlightEllipse = spot?.Ellipse ?? _spotlightEllipse;
                    _spotlightDarkness = spot?.Darkness ?? _spotlightDarkness;
                    _spotlightFeather = spot?.Feather ?? _spotlightFeather;
                    ShowSpotlight();
                    break;
                }

                WidthLabel.Text = "大小";
                WidthSlider.Minimum = 8;
                WidthSlider.Maximum = 40;
                NumberStyleGroup.Visibility = Visibility.Visible;
                var shownNumber = annotation as NumberAnnotation;
                NumberHollowToggle.IsChecked = shownNumber?.Hollow ?? NumberHollow;
                NumberOutlineToggle.IsChecked = shownNumber?.Outlined ?? NumberOutlined;
                break;
        }

        if (annotation != null)
        {
            SyncFromAnnotation(annotation);
        }
        else
        {
            if (_toolSizes.TryGetValue(tool, out var remembered))
            {
                _thickness = remembered;
            }

            _opacity = _toolOpacity.TryGetValue(tool, out var opacity) ? opacity : 1;

            SyncVariant(tool);
            BoldToggle.IsChecked = _textBold;
            ItalicToggle.IsChecked = _textItalic;
            ShowFont(App.Config?.TextFont);
            BackgroundToggle.IsChecked = _textBackground;
            LevelSlider.Value = Math.Clamp(_mosaicLevel, LevelSlider.Minimum, LevelSlider.Maximum);
            LevelValue.Text = ((int)Math.Round(_mosaicLevel)).ToString(CultureInfo.InvariantCulture);
            ShowBlur();
            var shownOpacity = tool is AnnotationTool.Eraser or AnnotationTool.Cutout ? _eraserOpacity
                : tool == AnnotationTool.Highlighter ? _highlighterOpacity : _watermarkOpacity;
            OpacitySlider.Value = Math.Round(shownOpacity * 100);
            OpacityValue.Text = $"{Math.Round(shownOpacity * 100)}%";
            AngleSlider.Value = _watermarkAngle;
            AngleValue.Text = $"{Math.Round(_watermarkAngle)}°";
            WidthSlider.Value = Math.Clamp(_thickness, WidthSlider.Minimum, WidthSlider.Maximum);
            WidthValue.Text = ((int)Math.Round(WidthSlider.Value)).ToString(CultureInfo.InvariantCulture);
            if (App.Config is { } cornerConfig)
            {
                _corner = cornerConfig.RectCornerRadius; // the last 圆角 set (kept between captures and starts)
            }

            CornerSlider.Value = Math.Clamp(_corner, 0, 40);
            CornerValue.Text = ((int)Math.Round(CornerSlider.Value)).ToString(CultureInfo.InvariantCulture);
            FillToggle.IsChecked = _fill;
            UpdateSwatches();
        }
    }

    /// <summary>Shows whether the canvas has a watermark (the switch in the watermark settings).</summary>
    public void SetWatermarkOn(bool on)
    {
        _configuring = true;
        WatermarkToggle.IsChecked = on;
        WatermarkToggle.Content = on ? "开启" : "关闭";
        _configuring = false;
    }

    private void WatermarkToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_configuring)
        {
            return;
        }

        var on = WatermarkToggle.IsChecked == true;
        WatermarkToggle.Content = on ? "开启" : "关闭";
        WatermarkToggled?.Invoke(on);
    }

    private void HideVariants()
    {
        TextVariants.Visibility = Visibility.Collapsed;
        WatermarkGroup.Visibility = Visibility.Collapsed;
        RectVariants.Visibility = Visibility.Collapsed;
        LineVariants.Visibility = Visibility.Collapsed;
        ArrowStyleGroup.Visibility = Visibility.Collapsed;
        EraserModes.Visibility = Visibility.Collapsed;
        PenVariants.Visibility = Visibility.Collapsed;
        MosaicVariants.Visibility = Visibility.Collapsed;
        NumberVariants.Visibility = Visibility.Collapsed;
        SpotlightGroup.Visibility = Visibility.Collapsed;
    }

    private void SyncVariant(AnnotationTool tool)
    {
        // Called while configuring a tool too: it must not end that (the size set right after went to the selected element).
        var wasConfiguring = _configuring;
        _configuring = true;
        VariantRect.IsChecked = tool == AnnotationTool.Rectangle;
        VariantEllipse.IsChecked = tool == AnnotationTool.Ellipse;
        VariantLine.IsChecked = tool == AnnotationTool.Line;
        VariantArrow.IsChecked = tool == AnnotationTool.Arrow;
        VariantPolyline.IsChecked = tool == AnnotationTool.Polyline;
        SyncArrowStyle();
        VariantPen.IsChecked = tool == AnnotationTool.Pen;
        VariantHighlighter.IsChecked = tool == AnnotationTool.Highlighter;
        VariantMosaic.IsChecked = tool == AnnotationTool.Mosaic;
        VariantMosaicBrush.IsChecked = tool == AnnotationTool.MosaicBrush;
        EraserErase.IsChecked = tool == AnnotationTool.Eraser;
        EraserCut.IsChecked = tool == AnnotationTool.Cutout;
        VariantText.IsChecked = tool == AnnotationTool.Text;
        VariantWatermark.IsChecked = tool == AnnotationTool.Watermark;
        VariantNumber.IsChecked = tool == AnnotationTool.Number;
        VariantSpotlight.IsChecked = tool == AnnotationTool.Spotlight;
        _configuring = wasConfiguring;
    }

    private void SyncFromAnnotation(Annotation annotation)
    {
        _thickness = annotation switch
        {
            TextAnnotation text => text.FontSize,
            WatermarkAnnotation watermark => watermark.FontSize,
            NumberAnnotation number => number.Radius,
            _ => annotation.Thickness
        };
        _color = annotation.Color;
        _fill = annotation.Fill;
        _corner = annotation.CornerRadius;
        _strokeColor = annotation switch
        {
            TextAnnotation text => text.StrokeColor,
            _ => _strokeColor
        };
        _strokeWidth = annotation switch
        {
            TextAnnotation text => text.StrokeThickness,
            _ => _strokeWidth // only text has an outline; keep the setting
        };

        if (annotation is MosaicAnnotation box)
        {
            _mosaicLevel = box.BlockSize;
            _mosaicGaussian = box.Gaussian;
            _mosaicBlur = box.Gaussian ? box.Blur : _mosaicBlur;
            _mosaicFeather = box.Gaussian ? box.Feather : _mosaicFeather;
            ShowBlur();
        }
        else if (annotation is MosaicBrushAnnotation brush)
        {
            _mosaicLevel = brush.BlockSize;
            _mosaicGaussian = brush.Gaussian;
            _mosaicBlur = brush.Gaussian ? brush.Blur : _mosaicBlur;
            _mosaicFeather = brush.Gaussian ? brush.Feather : _mosaicFeather;
            ShowBlur();
        }
        else if (annotation is WatermarkAnnotation mark)
        {
            _watermarkOpacity = mark.Opacity;
            _watermarkAngle = mark.Angle;
        }

        if (annotation is not WatermarkAnnotation)
        {
            _opacity = annotation.Opacity;
        }

        if (PenAnnotation.IsHighlighter(annotation))
        {
            _highlighterOpacity = Math.Clamp(annotation.HighlighterOpacity, 0.05, 1);
        }

        AngleSlider.Value = _watermarkAngle;
        AngleValue.Text = $"{Math.Round(_watermarkAngle)}°";

        LevelSlider.Value = Math.Clamp(_mosaicLevel, LevelSlider.Minimum, LevelSlider.Maximum);
        LevelValue.Text = ((int)Math.Round(_mosaicLevel)).ToString(CultureInfo.InvariantCulture);
        var syncedOpacity = PenAnnotation.IsHighlighter(annotation) ? _highlighterOpacity : _watermarkOpacity;
        OpacitySlider.Value = Math.Round(syncedOpacity * 100);
        OpacityValue.Text = $"{Math.Round(syncedOpacity * 100)}%";

        if (annotation is TextAnnotation textAnnotation)
        {
            _textBold = textAnnotation.Bold;
            _textItalic = textAnnotation.Italic;
            _textBackground = textAnnotation.Fill;
            ShowFont(textAnnotation.FontName);
            ItalicToggle.IsChecked = textAnnotation.Italic;
            BoldToggle.IsChecked = textAnnotation.Bold;
            BackgroundToggle.IsChecked = textAnnotation.Fill;
        }

        switch (annotation)
        {
            case RectAnnotation:
                VariantRect.IsChecked = true;
                break;
            case EllipseAnnotation:
                VariantEllipse.IsChecked = true;
                break;
            case LineAnnotation:
                VariantLine.IsChecked = true;
                break;
            case ArrowAnnotation arrow:
                VariantArrow.IsChecked = true;
                _arrowStyle = arrow.Style;
                SyncArrowStyle();
                break;
            case PolylineAnnotation:
                VariantPolyline.IsChecked = true;
                break;
            case PenAnnotation pen:
                VariantPen.IsChecked = !pen.Highlight;
                VariantHighlighter.IsChecked = pen.Highlight;
                ShowSoftness(pen.Softness * 100);
                break;
            case MosaicAnnotation:
                VariantMosaic.IsChecked = true;
                break;
            case MosaicBrushAnnotation:
                VariantMosaicBrush.IsChecked = true;
                break;
        }

        WidthSlider.Value = Math.Clamp(_thickness, WidthSlider.Minimum, WidthSlider.Maximum);
        WidthValue.Text = ((int)Math.Round(WidthSlider.Value)).ToString(CultureInfo.InvariantCulture);
        CornerSlider.Value = Math.Clamp(_corner, 0, 40);
        CornerValue.Text = ((int)Math.Round(CornerSlider.Value)).ToString(CultureInfo.InvariantCulture);
        FillToggle.IsChecked = _fill;
        StrokeSlider.Value = Math.Clamp(_strokeWidth, 0, 8);
        StrokeValue.Text = ((int)Math.Round(StrokeSlider.Value)).ToString(CultureInfo.InvariantCulture);
        StrokeColorCircle.Fill = new SolidColorBrush(_strokeColor);
        UpdateSwatches();
    }

    private static ToolFamily FamilyOf(AnnotationTool tool) => tool switch
    {
        AnnotationTool.Select => ToolFamily.Select,
        AnnotationTool.Rectangle or AnnotationTool.Ellipse => ToolFamily.Shape,
        AnnotationTool.Line or AnnotationTool.Arrow or AnnotationTool.Polyline => ToolFamily.Line,
        AnnotationTool.Pen or AnnotationTool.Highlighter => ToolFamily.Pen,
        AnnotationTool.Mosaic or AnnotationTool.MosaicBrush => ToolFamily.Mosaic,
        AnnotationTool.Watermark => ToolFamily.Watermark,
        AnnotationTool.Text => ToolFamily.Text,
        AnnotationTool.Number or AnnotationTool.Spotlight => ToolFamily.Number,
        AnnotationTool.Eraser or AnnotationTool.Cutout => ToolFamily.Eraser,
        _ => ToolFamily.None
    };

    private static ToolFamily FamilyOf(Annotation annotation) => annotation switch
    {
        RectAnnotation or EllipseAnnotation => ToolFamily.Shape,
        LineAnnotation or ArrowAnnotation or PolylineAnnotation => ToolFamily.Line,
        PenAnnotation => ToolFamily.Pen,
        MosaicAnnotation or MosaicBrushAnnotation => ToolFamily.Mosaic,
        WatermarkAnnotation => ToolFamily.Watermark,
        TextAnnotation => ToolFamily.Text,
        NumberAnnotation or SpotlightAnnotation => ToolFamily.Number,
        _ => ToolFamily.None
    };

    private void Tool_Click(object sender, RoutedEventArgs e)
    {
        if (_configuring || sender is not RadioButton { Tag: string tag } ||
            !Enum.TryParse<AnnotationTool>(tag, out var tool))
        {
            return;
        }

        if (tool == AnnotationTool.Select)
        {
            // 选择 stays on when clicked again.
            DeactivateTools();
            return;
        }

        if (_tool == tool || (FamilyOf(_tool) == FamilyOf(tool) && FamilyOf(tool) != ToolFamily.None) ||
            (tool == AnnotationTool.Text && _tool == AnnotationTool.Watermark) || (tool == AnnotationTool.Watermark && _tool == AnnotationTool.Text))
        {
            DeactivateTools();
            return;
        }

        SetTool(tool, notify: true);
    }

    private void ShapeMenu_Click(object sender, RoutedEventArgs e) =>
        ShowVariantMenu((Button)sender, ("矩形", AnnotationTool.Rectangle), ("椭圆", AnnotationTool.Ellipse));

    private void PenMenu_Click(object sender, RoutedEventArgs e) =>
        ShowVariantMenu((Button)sender, ("画笔", AnnotationTool.Pen), ("荧光笔", AnnotationTool.Highlighter));

    private void ArrowMenu_Click(object sender, RoutedEventArgs e) =>
        ShowVariantMenu((Button)sender, ("箭头", AnnotationTool.Arrow), ("直线", AnnotationTool.Line));

    private ArrowStyle _arrowStyle;

    /// <summary>Head of new arrows (and of a selected one when changed).</summary>
    public ArrowStyle ArrowStyle => _arrowStyle;

    private void SyncArrowStyle()
    {
        var configuring = _configuring;
        _configuring = true;
        ArrowSharp.IsChecked = _arrowStyle == ArrowStyle.Sharp;
        ArrowOpen.IsChecked = _arrowStyle == ArrowStyle.Open;
        ArrowTriangle.IsChecked = _arrowStyle == ArrowStyle.Triangle;
        ArrowDouble.IsChecked = _arrowStyle == ArrowStyle.Double;
        _configuring = configuring;
    }

    private void ArrowStyle_Checked(object sender, RoutedEventArgs e)
    {
        if (_configuring || sender is not RadioButton { Tag: string tag } || !Enum.TryParse<ArrowStyle>(tag, out var style))
        {
            return;
        }

        _arrowStyle = style;
        SettingsChanged?.Invoke();
    }

    private void EraserMenu_Click(object sender, RoutedEventArgs e) =>
        ShowVariantMenu((Button)sender, ("擦除", AnnotationTool.Eraser), ("抠除", AnnotationTool.Cutout));

    private void NumberMenu_Click(object sender, RoutedEventArgs e) =>
        ShowVariantMenu((Button)sender, ("序号", AnnotationTool.Number), ("聚焦", AnnotationTool.Spotlight));

    private void MosaicMenu_Click(object sender, RoutedEventArgs e) =>
        ShowVariantMenu((Button)sender, ("区域马赛克", AnnotationTool.Mosaic), ("画笔马赛克", AnnotationTool.MosaicBrush));

    private void TextMenu_Click(object sender, RoutedEventArgs e) =>
        ShowVariantMenu((Button)sender, ("文字", AnnotationTool.Text), ("水印", AnnotationTool.Watermark));

    private ContextMenu? _openMenu;
    private Button? _menuClosedAnchor;
    private long _menuClosedAt;
    private bool _suppressMenuOpen;
    private readonly HashSet<Button> _menuAnchors = new();

    private void ShowAnchorMenu(Button anchor, IEnumerable<(string Label, bool Checked, Action Pick)> items)
    {
        // The arrow is an open / close switch. A press on it while its menu is open closes the menu;
        // the click that follows must not open it again. Which comes first (the menu's Closed or the
        // button's Click) varies, so the press itself is noted too.
        if (_menuAnchors.Add(anchor))
        {
            anchor.PreviewMouseLeftButtonDown += (_, _) =>
                _suppressMenuOpen = _openMenu != null ||
                                    (ReferenceEquals(_menuClosedAnchor, anchor) && Environment.TickCount64 - _menuClosedAt < 300);
        }

        if (_suppressMenuOpen || (ReferenceEquals(_menuClosedAnchor, anchor) && Environment.TickCount64 - _menuClosedAt < 300))
        {
            _suppressMenuOpen = false;
            _menuClosedAnchor = null;
            _openMenu?.SetCurrentValue(ContextMenu.IsOpenProperty, false);
            return;
        }

        var menu = new ContextMenu { PlacementTarget = anchor };
        foreach (var (label, isChecked, pick) in items)
        {
            var item = new MenuItem { Header = label, IsChecked = isChecked };
            item.Click += (_, _) => pick();
            menu.Items.Add(item);
        }

        // While a style menu is open the windows must not take the focus back (it would close it).
        IsMenuOpen = true;
        _openMenu = menu;
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_openMenu, menu))
            {
                _openMenu = null;
            }

            IsMenuOpen = _openMenu != null;
            _menuClosedAnchor = anchor;
            _menuClosedAt = Environment.TickCount64;
        };
        anchor.ContextMenu = menu;
        menu.IsOpen = true;
    }

    // ---- the ▾ hidden (setting): the styles open on the tool button itself when the pointer is on it

    private (ButtonBase Tool, Button Chevron, Func<(string Label, bool Checked, Action Pick)[]> Items)[]? _variantTools;
    private Popup? _hoverPopup;
    private ButtonBase? _hoverAnchor;
    private readonly DispatcherTimer _hoverLeave = new() { Interval = TimeSpan.FromMilliseconds(220) }; // crossing a plain button on the way keeps the plate
    private readonly DispatcherTimer _hoverIntent = new() { Interval = TimeSpan.FromMilliseconds(70) };
    private ButtonBase? _hoverPending; // the pointer came onto it: its list opens if it is still there a moment later
    private bool _hoverShown;
    private Border? _hoverCard;          // the plate: one fixed width, slides under the button the pointer is on
    private StackPanel? _hoverList;      // the list under that button (tests)
    private Canvas? _hoverLists;         // every tool's list, each under its button, seen only through the plate
    private readonly TranslateTransform _plateMove = new();
    private readonly Dictionary<ButtonBase, StackPanel> _listOf = new();
    private const double PlateWidth = 84;
    private Grid? _hoverInner;
    private readonly TranslateTransform _hoverShift = new();
    private const double PlateRoom = 8; // room for the shadow around the plate
    private double PlateSide => PlateWidth / 2 + PlateRoom; // room left and right of the bar: a plate under an end tool is not cut
    private double _plateTarget;
    private bool _plateGliding;
    private readonly System.Diagnostics.Stopwatch _plateClock = new();
    private bool _hoverWired;
    private ButtonBase? _hoverSuppressed; // clicked: no list again until the pointer has left it

    /// <summary>True while the styles of a tool are shown by hovering (no ▾).</summary>
    public bool IsHoverMenuOpen => _hoverShown;

    /// <summary>The ▾ buttons are hidden (the setting); hovering a tool shows its styles.</summary>
    public bool HideChevrons { get; private set; }

    // ---- 聚焦 ----------------------------------------------------------------------------------------------------
    private bool _spotlightEllipse;
    private double _spotlightDarkness = 0.55;
    private double _spotlightFeather = 12;

    public bool SpotlightEllipse => _spotlightEllipse;

    /// <summary>The darkness is one for the whole picture: the window darkens all its spotlights alike (selected or not).</summary>
    public event Action<double>? SpotlightDarknessChanged;

    /// <summary>The window's spotlights have this darkness (shown when the tool is picked).</summary>
    public void ShowSpotlightDarkness(double darkness)
    {
        _spotlightDarkness = Math.Clamp(darkness, 0.05, 1);
        ShowSpotlight();
    }

    public double SpotlightDarkness => _spotlightDarkness;

    public double SpotlightFeather => _spotlightFeather;

    private void ShowSpotlight()
    {
        var was = _configuring;
        _configuring = true;
        SpotlightRect.IsChecked = !_spotlightEllipse;
        SpotlightEllipseToggle.IsChecked = _spotlightEllipse;
        DarknessSlider.Value = Math.Round(_spotlightDarkness * 100);
        DarknessValue.Text = $"{Math.Round(_spotlightDarkness * 100)}%";
        FeatherSlider.Value = Math.Round(_spotlightFeather);
        FeatherValue.Text = $"{Math.Round(_spotlightFeather)}";
        _configuring = was;
    }

    private void SpotlightShape_Click(object sender, RoutedEventArgs e)
    {
        _spotlightEllipse = ReferenceEquals(sender, SpotlightEllipseToggle);
        if (!_configuring)
        {
            SettingsChanged?.Invoke();
        }
    }

    private void Darkness_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (DarknessValue == null)
        {
            return;
        }

        DarknessValue.Text = $"{Math.Round(e.NewValue)}%";
        if (_configuring)
        {
            return;
        }

        _spotlightDarkness = Math.Clamp(e.NewValue / 100, 0.05, 1);
        SpotlightDarknessChanged?.Invoke(_spotlightDarkness);
        SettingsChanged?.Invoke();
    }

    private void Feather_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (FeatherValue == null)
        {
            return;
        }

        FeatherValue.Text = $"{Math.Round(e.NewValue)}";
        if (_configuring)
        {
            return;
        }

        _spotlightFeather = Math.Max(0, Math.Round(e.NewValue));
        SettingsChanged?.Invoke();
    }

    private readonly Dictionary<ButtonBase, object> _listToolTips = new();

    private (string, bool, Action)[] Variants(params (string Label, AnnotationTool Tool)[] items) =>
        items.Select(i => (i.Label, _tool == i.Tool, (Action)(() => PickVariant(i.Tool)))).ToArray();

    private void ApplyChevrons(bool hidden)
    {
        _variantTools ??= new (ButtonBase, Button, Func<(string, bool, Action)[]>)[]
        {
            (ToolShape, ShapeChevron, () => Variants(("矩形", AnnotationTool.Rectangle), ("椭圆", AnnotationTool.Ellipse))),
            (ToolPen, PenChevron, () => Variants(("画笔", AnnotationTool.Pen), ("荧光笔", AnnotationTool.Highlighter))),
            (ToolArrow, ArrowChevron, () => Variants(("箭头", AnnotationTool.Arrow), ("直线", AnnotationTool.Line))),
            (ToolText, TextChevron, () => Variants(("文字", AnnotationTool.Text), ("水印", AnnotationTool.Watermark))),
            (ToolMosaic, MosaicChevron, () => Variants(("区域马赛克", AnnotationTool.Mosaic), ("画笔马赛克", AnnotationTool.MosaicBrush))),
            (ToolEraser, EraserChevron, () => Variants(("擦除", AnnotationTool.Eraser), ("抠除", AnnotationTool.Cutout))),
            (ToolNumber, NumberChevron, () => Variants(("序号", AnnotationTool.Number), ("聚焦", AnnotationTool.Spotlight))),
            (ScrollButton, ScrollChevron, () => new (string, bool, Action)[]
            {
                ("竖向长截图", !ScrollHorizontal, () => ScrollHorizontal = false),
                ("横向长截图", ScrollHorizontal, () => ScrollHorizontal = true)
            })
        };
        if (!_hoverWired)
        {
            _hoverWired = true;
            _hoverLeave.Tick += (_, _) =>
            {
                _hoverLeave.Stop();
                if (!PointerOnHoverMenu())
                {
                    CloseHoverMenu();
                }
            };
            _hoverIntent.Tick += (_, _) =>
            {
                _hoverIntent.Stop();
                if (_hoverPending is { IsMouseOver: true } pending)
                {
                    OpenHoverMenu(pending);
                }

                _hoverPending = null;
            };
            foreach (var (tool, _, _) in _variantTools)
            {
                tool.MouseEnter += (_, _) =>
                {
                    _hoverLeave.Stop();
                    if (!HideChevrons || (ReferenceEquals(_hoverAnchor, tool) && IsHoverMenuOpen) || ReferenceEquals(_hoverSuppressed, tool) ||
                        (tool is ToggleButton { IsChecked: true } && SettingsHost.IsOpen))
                    {
                        return;
                    }

                    if (IsHoverMenuOpen)
                    {
                        OpenHoverMenu(tool); // a list is showing: the next one takes its place at once (as in a menu bar)
                        return;
                    }

                    // Not at once: a pointer sweeping across the bar passes over several tools; only the one it rests
                    // on opens (no list flashing open and shut under each button).
                    _hoverPending = tool;
                    _hoverIntent.Stop();
                    _hoverIntent.Start();
                };
                tool.MouseLeave += (_, _) => LeftHoverMenu();
                tool.PreviewMouseLeftButtonDown += (_, _) =>
                {
                    CloseHoverMenu(); // clicked: the tool's settings open under it; the list must not cover them
                    _hoverSuppressed = tool;
                };
            }
        }

        HideChevrons = hidden;
        foreach (var (tool, chevron, _) in _variantTools)
        {
            chevron.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
            // The list opens under the button: its tooltip would only cover it. Buttons without a list keep theirs.
            if (tool.ToolTip != null)
            {
                _listToolTips[tool] = tool.ToolTip;
            }

            tool.ToolTip = hidden ? null : _listToolTips.GetValueOrDefault(tool);
        }

        if (!hidden)
        {
            CloseHoverMenu();
        }
    }

    private bool PointerOnHoverMenu() =>
        _hoverAnchor?.IsMouseOver == true || (_hoverPopup?.Child as FrameworkElement)?.IsMouseOver == true;

    /// <summary>Off the button / the list: it closes right away (a few ms to cross from the button into the list).</summary>
    private void LeftHoverMenu()
    {
        if (_hoverSuppressed is { IsMouseOver: false })
        {
            _hoverSuppressed = null;
        }

        if (_hoverPending is { IsMouseOver: false })
        {
            _hoverIntent.Stop();
            _hoverPending = null;
        }

        if (!IsHoverMenuOpen)
        {
            return;
        }

        _hoverLeave.Stop();
        _hoverLeave.Start();
    }

    /// <summary>
    /// The styles of the tools, as one plate under the bar: every tool's list is laid out under its own button but
    /// seen only through the plate, a fixed-width card that slides to the button the pointer is on — moving along the
    /// bar is one transform animated (no list made, no window made or resized), the words simply come into view.
    /// The popup stays open, see-through (clicks pass) while the plate is hidden.
    /// </summary>
    internal void OpenHoverMenu(ButtonBase tool)
    {
        _hoverLeave.Stop();
        _hoverIntent.Stop();
        _hoverPending = null;
        EnsureHoverPopup();
        LayOutHoverLists();
        if (!_listOf.TryGetValue(tool, out var list))
        {
            return;
        }

        // The ticked style as it is now.
        var entry = _variantTools!.First(t => ReferenceEquals(t.Tool, tool));
        var items = entry.Items();
        for (var i = 0; i < list.Children.Count && i < items.Length; i++)
        {
            var item = (Button)list.Children[i];
            item.Tag = items[i].Checked;
            ((TextBlock)item.Content).FontWeight = items[i].Checked ? FontWeights.SemiBold : FontWeights.Normal;
            if (items[i].Checked)
            {
                item.SetResourceReference(ForegroundProperty, "Accent");
            }
            else
            {
                item.ClearValue(ForegroundProperty);
            }
        }

        _hoverList = list;
        var target = Canvas.GetLeft(list) - 3; // the plate's left: the list sits 3 inside it
        var showing = _hoverShown && _hoverCard!.Opacity > 0.05;
        _hoverAnchor = tool;
        if (!_hoverPopup!.IsOpen)
        {
            _hoverPopup.IsOpen = true;
        }
        else if (!showing)
        {
            _hoverPopup.HorizontalOffset = Math.Abs(_hoverPopup.HorizontalOffset + PlateSide) < 0.001 ? -PlateSide + 0.01 : -PlateSide; // placed again (the bar may have moved)
        }

        _plateTarget = target;
        if (showing)
        {
            // From wherever the plate is (even mid-way): it glides on, the words beside it fading as it leaves them.
            if (!_plateGliding)
            {
                _plateGliding = true;
                _plateClock.Restart();
                CompositionTarget.Rendering += GlidePlate;
            }
        }
        else
        {
            _plateMove.X = target;
            ShadeLists();
        }

        _hoverShown = true;
        ((FrameworkElement)_hoverPopup.Child).IsHitTestVisible = true;
        RaiseHoverPopup(); // above the bar's other windows (the settings row opened after it was made)
        if (!showing)
        {
            AlignHoverHost();
        }
        if (!showing || _hoverCard!.Opacity < 0.99)
        {
            var fade = new System.Windows.Media.Animation.DoubleAnimation(1, new Duration(TimeSpan.FromMilliseconds(110))) { EasingFunction = Motion.Ease };
            _hoverCard!.BeginAnimation(OpacityProperty, fade);
            _hoverLists!.BeginAnimation(OpacityProperty, fade);
        }
    }

    /// <summary>
    /// Where the popup really is against where it should be (its left edge PlateSide left of the bar): the difference
    /// shifts the plate and lists back under their buttons.
    /// </summary>
    private void AlignHoverHost()
    {
        if (_hoverInner == null || _hoverPopup?.Child is not FrameworkElement host || !host.IsLoaded)
        {
            return;
        }

        try
        {
            host.UpdateLayout();
            _hoverShift.X = 0;
            var expected = MainRow.PointToScreen(new Point(-PlateSide, 0));
            var local = _hoverInner.PointFromScreen(expected);
            _hoverShift.X = Math.Abs(local.X) < 0.5 ? 0 : local.X;
        }
        catch (InvalidOperationException)
        {
            _hoverShift.X = 0; // not connected to a screen yet
        }
    }

    /// <summary>Tests: how far the plate's layer is shifted to stay under the buttons.</summary>
    internal double HoverShift => _hoverShift.X;

    /// <summary>One frame of the plate's glide: eased towards its button (about 140 ms to arrive).</summary>
    private void GlidePlate(object? sender, EventArgs e)
    {
        var dt = Math.Min(50, _plateClock.Elapsed.TotalMilliseconds);
        _plateClock.Restart();
        var x = _plateMove.X;
        x += (_plateTarget - x) * (1 - Math.Exp(-dt / 38.0));
        if (Math.Abs(_plateTarget - x) < 0.3 || !IsLoaded)
        {
            x = _plateTarget;
            CompositionTarget.Rendering -= GlidePlate;
            _plateGliding = false;
        }

        _plateMove.X = x;
        ShadeLists();
    }

    /// <summary>
    /// Only the list under the plate is seen; its neighbours fade out with their distance from the plate's middle
    /// (the buttons are close together: their lists would lie on top of each other under the plate).
    /// </summary>
    private void ShadeLists()
    {
        var middle = _plateMove.X + PlateWidth / 2;
        foreach (var list in _listOf.Values)
        {
            var distance = Math.Abs(Canvas.GetLeft(list) - 3 + PlateWidth / 2 - middle);
            var opacity = Math.Clamp(1 - distance / 22.0, 0, 1);
            list.Opacity = opacity;
            list.IsHitTestVisible = opacity > 0.6;
        }
    }

    /// <summary>Tests: the buttons of the list shown now.</summary>
    internal IReadOnlyList<Button> HoverItems() => _hoverList?.Children.OfType<Button>().ToList() ?? new List<Button>();

    /// <summary>Tests: where the plate is (its left, in the bar's units).</summary>
    internal double PlateX => _plateMove.X;

    /// <summary>The list window to the top (no activation): it is made once and kept, other windows came later.</summary>
    private void RaiseHoverPopup()
    {
        if (_hoverPopup?.Child is { } child && PresentationSource.FromVisual(child) is System.Windows.Interop.HwndSource source)
        {
            Native.SetWindowPos(source.Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, 0x0001 /* NOSIZE */ | 0x0002 /* NOMOVE */ | Native.SWP_NOACTIVATE);
        }
    }

    private void EnsureHoverPopup()
    {
        if (_hoverPopup != null)
        {
            return;
        }

        _hoverCard = new Border
        {
            Width = PlateWidth,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(PlateSide, 0, 0, PlateRoom),
            RenderTransform = _plateMove,
            Opacity = 0,
            IsHitTestVisible = true
        };
        _hoverCard.SetResourceReference(Border.BackgroundProperty, Theme.Key(0xFF1E1E1E));
        _hoverCard.SetResourceReference(Border.BorderBrushProperty, Theme.Key(0x33FFFFFF));
        _hoverCard.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Opacity = 0.35 };
        _hoverLists = new Canvas { Margin = new Thickness(PlateSide, 0, PlateSide, 0), Opacity = 0, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        // The plate and the lists in an inner layer that can be shifted: Windows keeps a popup on the screen, so near
        // the screen's edge the popup was moved and everything in it stood beside its buttons.
        _hoverInner = new Grid { Children = { _hoverCard, _hoverLists }, RenderTransform = _hoverShift, HorizontalAlignment = HorizontalAlignment.Left };
        var host = new Grid { Background = null, Children = { _hoverInner }, LayoutTransform = UiScale.Transform, ClipToBounds = false };
        host.MouseEnter += (_, _) => _hoverLeave.Stop();
        host.MouseLeave += (_, _) => LeftHoverMenu();
        _hoverPopup = new Popup
        {
            PlacementTarget = MainRow,
            Placement = PlacementMode.Bottom,
            VerticalOffset = 1,
            HorizontalOffset = -PlateSide, // the room left of the bar (see PlateSide)
            StaysOpen = true, // no mouse capture: the tool buttons stay clickable and the pointer may leave freely
            AllowsTransparency = true,
            Focusable = false,
            Child = host
        };
        // The bar goes away (its window closes or hides): the popup with it.
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is false)
            {
                ShutHoverPopup();
            }
        };
        Unloaded += (_, _) => ShutHoverPopup();
    }

    /// <summary>Every tool's list under its button (rebuilt only when the bar's tools changed), clipped to the plate.</summary>
    private void LayOutHoverLists()
    {
        var tools = _variantTools!.Where(t => t.Tool.IsVisible).ToList();
        if (tools.Count != _listOf.Count || tools.Any(t => !_listOf.ContainsKey(t.Tool)))
        {
            _listOf.Clear();
            _hoverLists!.Children.Clear();
            foreach (var (tool, _, itemsOf) in tools)
            {
                var list = new StackPanel { Width = PlateWidth - 6, Opacity = 0 };
                foreach (var (label, _, pick) in itemsOf())
                {
                    var item = new Button
                    {
                        Style = (Style)FindResource("ToolButton"),
                        Content = new TextBlock { Text = label, TextAlignment = TextAlignment.Center },
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Center,
                        Padding = new Thickness(4, 6, 4, 6)
                    };
                    var chosen = tool;
                    item.Click += (_, _) =>
                    {
                        CloseHoverMenu();
                        // the item's action, looked up again (its label stays, its state may have changed)
                        var now = _variantTools!.First(t => ReferenceEquals(t.Tool, chosen)).Items();
                        var index = ((StackPanel)item.Parent).Children.IndexOf(item);
                        if (index >= 0 && index < now.Length)
                        {
                            now[index].Pick();
                        }
                    };
                    list.Children.Add(item);
                }

                _listOf[tool] = list;
                _hoverLists.Children.Add(list);
            }
        }

        var height = 0.0;
        foreach (var (tool, list) in _listOf)
        {
            var centre = tool.TranslatePoint(new Point(tool.ActualWidth / 2, 0), MainRow).X;
            Canvas.SetLeft(list, centre - PlateWidth / 2 + 3);
            Canvas.SetTop(list, 3);
            list.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            height = Math.Max(height, list.DesiredSize.Height);
        }

        // The words are seen only through the plate (the clip moves with it).
        _hoverCard!.Height = height + 6;
        _hoverLists!.Width = MainRow.ActualWidth;
        // As wide as the bar with room on both sides, but never past the screen (else Windows moves the popup).
        var width = MainRow.ActualWidth + 2 * PlateSide;
        try
        {
            var left = MainRow.PointToScreen(new Point(-PlateSide, 0));
            var right = MainRow.PointToScreen(new Point(MainRow.ActualWidth + PlateSide, 0));
            var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)((left.X + right.X) / 2), (int)left.Y)).WorkingArea;
            if (right.X > screen.Right && right.X > left.X)
            {
                width *= Math.Max(0.2, (screen.Right - left.X) / (right.X - left.X));
            }
        }
        catch (InvalidOperationException)
        {
            // not on the screen yet
        }

        ((FrameworkElement)_hoverPopup!.Child).Width = width;
        _hoverLists.Height = height + 6;
        _hoverLists.Clip = new RectangleGeometry(new Rect(3, 0, PlateWidth - 6, height + 6)) { Transform = _plateMove };
    }

    /// <summary>The plate fades (the popup stays, see-through, for the next time).</summary>
    public void CloseHoverMenu()
    {
        _hoverLeave.Stop();
        _hoverIntent.Stop();
        _hoverPending = null;
        _hoverAnchor = null;
        if (!_hoverShown)
        {
            return;
        }

        _hoverShown = false;
        if (_hoverPopup?.Child is FrameworkElement host)
        {
            host.IsHitTestVisible = false; // clicks go through to what is under it at once
        }

        var fade = new System.Windows.Media.Animation.DoubleAnimation(0, new Duration(TimeSpan.FromMilliseconds(100)));
        _hoverCard?.BeginAnimation(OpacityProperty, fade);
        _hoverLists?.BeginAnimation(OpacityProperty, fade);
    }

    private void ShutHoverPopup()
    {
        CloseHoverMenu();
        if (_hoverPopup is { IsOpen: true })
        {
            _hoverPopup.IsOpen = false;
        }

        foreach (var element in new UIElement?[] { _hoverCard, _hoverLists })
        {
            if (element != null)
            {
                element.BeginAnimation(OpacityProperty, null);
                element.Opacity = 0;
            }
        }
    }

    private void ShowVariantMenu(Button anchor, params (string Label, AnnotationTool Tool)[] items) =>
        ShowAnchorMenu(anchor, items.Select(i => (i.Label, _tool == i.Tool, (Action)(() => PickVariant(i.Tool)))));

    /// <summary>长截图 direction (the button's icon shows it; Tab switches during the capture too).</summary>
    public bool ScrollHorizontal
    {
        get => App.Config?.ScrollHorizontal == true;
        set
        {
            if (App.Config is { } config)
            {
                config.ScrollHorizontal = value;
                config.Save();
            }

            UpdateScrollIcon();
        }
    }

    private void UpdateScrollIcon()
    {
        if (ScrollIcon != null)
        {
            ScrollIcon.Style = (Style)FindResource(ScrollHorizontal ? "IconScrollHMask" : "IconScrollMask");
        }
    }

    private void ScrollMenu_Click(object sender, RoutedEventArgs e) =>
        ShowAnchorMenu((Button)sender, new (string, bool, Action)[]
        {
            ("竖向长截图", !ScrollHorizontal, () => ScrollHorizontal = false),
            ("横向长截图", ScrollHorizontal, () => ScrollHorizontal = true)
        });

    private void Variant_Checked(object sender, RoutedEventArgs e)
    {
        if (_configuring || sender is not RadioButton { Tag: string tag } ||
            !Enum.TryParse<AnnotationTool>(tag, out var tool))
        {
            return;
        }

        _tool = tool;
        if (_selection == null)
        {
            _configuring = true;
            ConfigureForTool(tool, null);
            _configuring = false;
        }

        ShowChoice(tool);
        VariantChanged?.Invoke(tool);
    }

    /// <summary>
    /// Switches to another style of a button (menu, Tab): the window converts a selected
    /// element of that button, or simply changes the tool.
    /// </summary>
    public bool IsMenuOpen { get; private set; }

    public void PickVariant(AnnotationTool tool)
    {
        SetTool(tool, notify: false);
        VariantChanged?.Invoke(tool);
    }

    /// <summary>The style last chosen for the button <paramref name="tool"/> belongs to (hotkeys use it).</summary>
    public AnnotationTool ChoiceFor(AnnotationTool tool)
    {
        var family = FamilyOf(tool);
        if (family == ToolFamily.Watermark)
        {
            family = ToolFamily.Text;
        }

        return _familyChoice.TryGetValue(family, out var choice) && AnnotationOps.SameVariantFamily(choice, tool) ? choice : tool;
    }

    /// <summary>The tool button of a family shows (and activates) the variant chosen last.</summary>
    private void ShowChoice(AnnotationTool tool)
    {
        var family = FamilyOf(tool);
        if (family == ToolFamily.Watermark)
        {
            family = ToolFamily.Text;
        }

        if (!_familyChoice.ContainsKey(family))
        {
            return;
        }

        _familyChoice[family] = tool;
        var (button, icon, style) = family switch
        {
            ToolFamily.Shape => (ToolShape, ToolShapeIcon, tool == AnnotationTool.Ellipse ? "IconEllipseMask" : "IconRectMask"),
            ToolFamily.Pen => (ToolPen, ToolPenIcon, tool == AnnotationTool.Highlighter ? "IconHighlighterMask" : "IconPenMask"),
            ToolFamily.Line => (ToolArrow, ToolArrowIcon, tool switch
            {
                AnnotationTool.Line => "IconLineMask",
                AnnotationTool.Polyline => "IconPolylineMask",
                _ => "IconArrowMask"
            }),
            ToolFamily.Text => (ToolText, ToolTextIcon, tool == AnnotationTool.Watermark ? "IconWatermarkMask" : "IconTextMask"),
            ToolFamily.Eraser => (ToolEraser, ToolEraserIcon, tool == AnnotationTool.Cutout ? "IconCutoutMask" : "IconEraserMask"),
            ToolFamily.Number => (ToolNumber, ToolNumberIcon, tool == AnnotationTool.Spotlight ? "IconSpotlightMask" : "IconNumberMask"),
            _ => (ToolMosaic, ToolMosaicIcon, tool == AnnotationTool.MosaicBrush ? "IconMosaicBrushMask" : "IconMosaicMask")
        };
        button.Tag = tool.ToString();
        icon.Style = (Style)FindResource(style);
    }

    private void Width_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_configuring || WidthValue == null)
        {
            return;
        }

        _thickness = e.NewValue;
        RememberSize();
        WidthValue.Text = ((int)Math.Round(e.NewValue)).ToString(CultureInfo.InvariantCulture);
        SettingsChanged?.Invoke();
    }

    private void RememberSize()
    {
        // Only the tool's own size: showing / changing a selected element's size leaves the tools as they were.
        if (_selection == null && _toolSizes.ContainsKey(_tool))
        {
            _toolSizes[_tool] = _thickness;
            if (App.Config is { } config)
            {
                config.ToolSizes[_tool.ToString()] = Math.Round(_thickness, 2); // kept for the next capture / start
            }
        }
    }

    /// <summary>The sizes the tools had last time (the settings), over the defaults.</summary>
    private void LoadToolSizes()
    {
        if (App.Config?.ToolSizes is not { Count: > 0 } saved)
        {
            return;
        }

        foreach (var tool in _toolSizes.Keys.ToList())
        {
            if (saved.TryGetValue(tool.ToString(), out var size) && size > 0 && size < 1000)
            {
                _toolSizes[tool] = size;
            }
        }
    }

    private static AnnotationTool ToolOf(Annotation annotation) => annotation switch
    {
        RectAnnotation => AnnotationTool.Rectangle,
        EllipseAnnotation => AnnotationTool.Ellipse,
        LineAnnotation => AnnotationTool.Line,
        ArrowAnnotation => AnnotationTool.Arrow,
        PolylineAnnotation => AnnotationTool.Polyline,
        PenAnnotation { Highlight: true } => AnnotationTool.Highlighter,
        PenAnnotation => AnnotationTool.Pen,
        TextAnnotation => AnnotationTool.Text,
        NumberAnnotation => AnnotationTool.Number,
        SpotlightAnnotation => AnnotationTool.Spotlight,
        MosaicAnnotation => AnnotationTool.Mosaic,
        MosaicBrushAnnotation => AnnotationTool.MosaicBrush,
        WatermarkAnnotation => AnnotationTool.Watermark,
        _ => AnnotationTool.None
    };

    /// <summary>序号: 空心 (a ring) for new / selected numbers.</summary>
    public bool NumberHollow => App.Config?.NumberHollow ?? false;

    /// <summary>序号: 描边 for new / selected numbers.</summary>
    public bool NumberOutlined => App.Config?.NumberOutlined ?? true;

    private void NumberStyle_Click(object sender, RoutedEventArgs e)
    {
        if (_configuring || App.Config is not { } config)
        {
            return;
        }

        config.NumberHollow = NumberHollowToggle.IsChecked == true;
        config.NumberOutlined = NumberOutlineToggle.IsChecked == true;
        SettingsChanged?.Invoke(); // the selected number follows; new ones and the cursor too
    }

    // ---- 字体

    private string _textFont = App.Config?.TextFont ?? "";

    /// <summary>The font of new / selected texts ("" = Microsoft YaHei UI).</summary>
    public string? TextFont => string.IsNullOrWhiteSpace(_textFont) ? null : _textFont;

    private void ShowFont(string? name)
    {
        _textFont = name ?? "";
        FontButtonText.Text = string.IsNullOrWhiteSpace(name) ? "微软雅黑" : FontLibrary.DisplayName(name);
        FontButtonText.FontFamily = TextAnnotation.FamilyOf(name);
    }

    private System.Windows.Controls.Primitives.Popup? _fontPopup;

    private void Font_Click(object sender, RoutedEventArgs e)
    {
        if (_fontPopup is { IsOpen: true })
        {
            _fontPopup.IsOpen = false;
            return;
        }

        var list = new ListBox
        {
            Style = (Style)FindResource("FontList"),
            ItemsSource = FontLibrary.All(),
            MaxHeight = 320,
            Width = 220
        };
        VirtualizingPanel.SetIsVirtualizing(list, true);
        list.SelectedItem = FontLibrary.All().FirstOrDefault(f => f.Name == (TextFont ?? TextAnnotation.FontFamilyName));
        list.Loaded += (_, _) =>
        {
            if (list.SelectedItem != null)
            {
                list.ScrollIntoView(list.SelectedItem);
            }
        };
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is FontLibrary.Entry chosen && _fontPopup is { IsOpen: true })
            {
                ShowFont(chosen.Name == TextAnnotation.FontFamilyName ? null : chosen.Name);
                if (App.Config is { } config)
                {
                    config.TextFont = _textFont;
                }

                _fontPopup.IsOpen = false;
                SettingsChanged?.Invoke();
            }
        };
        var card = new Border { Padding = new Thickness(4), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Child = list, Margin = new Thickness(8) };
        card.SetResourceReference(Border.BackgroundProperty, Theme.Key(0xFF1E1E1E));
        card.SetResourceReference(Border.BorderBrushProperty, Theme.Key(0x33FFFFFF));
        card.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 12, ShadowDepth = 2, Opacity = 0.4 };
        _fontPopup = new System.Windows.Controls.Primitives.Popup
        {
            PlacementTarget = FontButton,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            StaysOpen = false,
            AllowsTransparency = true,
            Child = new Grid { Children = { card }, LayoutTransform = UiScale.Transform }
        };
        IsMenuOpen = true; // the windows must not take the focus back while the list is open
        _fontPopup.Closed += (_, _) => IsMenuOpen = _openMenu != null;
        _fontPopup.IsOpen = true;
        Motion.PopIn(card, fromAbove: true);
    }

    private void TextStyle_Click(object sender, RoutedEventArgs e)
    {
        if (_configuring)
        {
            return;
        }

        _textBold = BoldToggle.IsChecked == true;
        _textItalic = ItalicToggle.IsChecked == true;
        _textBackground = BackgroundToggle.IsChecked == true;
        SettingsChanged?.Invoke();
    }

    /// <summary>Ctrl+I while typing or with a text selected.</summary>
    public void ToggleItalic()
    {
        ItalicToggle.IsChecked = ItalicToggle.IsChecked != true;
        TextStyle_Click(ItalicToggle, new RoutedEventArgs());
    }

    private void Level_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_configuring || LevelValue == null)
        {
            return;
        }

        _mosaicLevel = Math.Round(e.NewValue);
        LevelValue.Text = ((int)_mosaicLevel).ToString(CultureInfo.InvariantCulture);
        SettingsChanged?.Invoke();
    }

    private void Angle_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_configuring || AngleValue == null)
        {
            return;
        }

        _watermarkAngle = Math.Round(e.NewValue);
        AngleValue.Text = $"{_watermarkAngle}°";
        SettingsChanged?.Invoke();
    }

    private void Opacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_configuring || OpacityValue == null)
        {
            return;
        }

        if (_tool == AnnotationTool.Eraser && _selection == null)
        {
            _eraserOpacity = Math.Clamp(e.NewValue / 100, 0.05, 1);
        }
        else if (HighlighterActive)
        {
            _highlighterOpacity = Math.Clamp(e.NewValue / 100, 0.05, 1);
            UpdateSwatches(); // the value beside the colour
        }
        else
        {
            _watermarkOpacity = Math.Clamp(e.NewValue / 100, 0.05, 1);
            UpdateSwatches(); // the value beside the colour
        }

        OpacityValue.Text = $"{Math.Round(e.NewValue)}%";
        SettingsChanged?.Invoke();
    }

    /// <summary>Ctrl+B while typing or with a text selected.</summary>
    public void ToggleBold()
    {
        BoldToggle.IsChecked = BoldToggle.IsChecked != true;
        TextStyle_Click(BoldToggle, new RoutedEventArgs());
    }

    private void Corner_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_configuring || CornerValue == null)
        {
            return;
        }

        _corner = e.NewValue;
        CornerValue.Text = ((int)Math.Round(e.NewValue)).ToString(CultureInfo.InvariantCulture);
        if (_selection == null && App.Config is { } config)
        {
            config.RectCornerRadius = Math.Round(e.NewValue); // remembered for the next rectangle (saved with the capture)
        }

        SettingsChanged?.Invoke();
    }

    private void Fill_Click(object sender, RoutedEventArgs e)
    {
        if (_configuring)
        {
            return;
        }

        _fill = FillToggle.IsChecked == true;
        SettingsChanged?.Invoke();
    }

    private void Stroke_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_configuring || StrokeValue == null)
        {
            return;
        }

        _strokeWidth = e.NewValue < 0.25 ? 0 : e.NewValue; // 0 = no outline
        StrokeValue.Text = ((int)Math.Round(e.NewValue)).ToString(CultureInfo.InvariantCulture);
        SettingsChanged?.Invoke();
    }

    private void StrokeColor_Click(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        var picker = new ColorPickerWindow(_strokeColor);
        if (owner != null)
        {
            picker.Owner = owner;
        }

        picker.ShowDialog();
        if (picker.Accepted)
        {
            _strokeColor = picker.SelectedColor;
            StrokeColorCircle.Fill = new SolidColorBrush(_strokeColor);
            SettingsChanged?.Invoke();
        }
    }

    private void CustomColor_Click(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        // The picker's alpha channel is the element opacity.
        var alpha = ActiveOpacity;
        var picker = new ColorPickerWindow(Color.FromArgb((byte)Math.Round(alpha * 255), _color.R, _color.G, _color.B));
        if (owner != null)
        {
            picker.Owner = owner;
        }

        picker.ShowDialog();
        if (picker.Accepted)
        {
            var chosen = picker.SelectedColor;
            _customColor = Color.FromRgb(chosen.R, chosen.G, chosen.B);
            _color = _customColor;
            if (WatermarkActive || HighlighterActive)
            {
                OpacitySlider.Value = Math.Clamp(Math.Round(chosen.A / 2.55), OpacitySlider.Minimum, OpacitySlider.Maximum);
            }
            else
            {
                SetOpacity(chosen.A / 255.0);
            }

            UpdateSwatches();
            SettingsChanged?.Invoke();
        }
    }

    private void Undo_Click(object sender, RoutedEventArgs e) => UndoRequested?.Invoke();

    private void Redo_Click(object sender, RoutedEventArgs e) => RedoRequested?.Invoke();

    private void Copy_Click(object sender, RoutedEventArgs e) => CopyRequested?.Invoke();

    private void Save_Click(object sender, RoutedEventArgs e) => SaveRequested?.Invoke();

    private void Pin_Click(object sender, RoutedEventArgs e) => PinRequested?.Invoke();

    private void Record_Click(object sender, RoutedEventArgs e) => RecordRequested?.Invoke();

    private void Scroll_Click(object sender, RoutedEventArgs e) => ScrollRequested?.Invoke();

    private void Edit_Click(object sender, RoutedEventArgs e) => EditRequested?.Invoke();

    private void Open_Click(object sender, RoutedEventArgs e) => OpenRequested?.Invoke();

    private void New_Click(object sender, RoutedEventArgs e) => NewRequested?.Invoke();

    private void Paste_Click(object sender, RoutedEventArgs e) => PasteRequested?.Invoke();

    /// <summary>Bar actions added by the image editor (it has its own Pin handling).</summary>
    public bool IsEditorMode => _mode == AnnotationToolbarMode.Editor;

    private void Translate_Click(object sender, RoutedEventArgs e) => TranslateRequested?.Invoke();

    private void Ocr_Click(object sender, RoutedEventArgs e) => OcrRequested?.Invoke();

    /// <summary>Sets the translate toggle without raising <see cref="TranslateToggled"/>.</summary>
    public void SetTranslateEnabled(bool enabled)
    {
        TranslateToggle.IsChecked = enabled;
    }

    private void TranslateToggle_Click(object sender, RoutedEventArgs e)
    {
        var enabled = TranslateToggle.IsChecked == true;
        TranslateToggled?.Invoke(enabled);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();

    private void Clear_Click(object sender, RoutedEventArgs e) => ClearRequested?.Invoke();

    /// <summary>清空批注 is only usable with something to clear.</summary>
    public void SetCanClear(bool canClear)
    {
        ClearCaptureButton.IsEnabled = canClear;
        ClearPinButton.IsEnabled = canClear;
        ClearEditorButton.IsEnabled = canClear;
    }

    /// <summary>The eraser button's 抠除 style is in hand.</summary>
    public bool EraserCutout => _tool == AnnotationTool.Cutout;

    private void Apply_Click(object sender, RoutedEventArgs e) => ApplyRequested?.Invoke();

    private void DragHandle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (Parent is not Canvas parent)
        {
            Window.GetWindow(this)?.DragMove();
            e.Handled = true;
            return;
        }

        _dragging = true;
        _dragStart = e.GetPosition(parent);
        _dragLeft = Canvas.GetLeft(this);
        _dragTop = Canvas.GetTop(this);
        if (double.IsNaN(_dragLeft)) _dragLeft = 0;
        if (double.IsNaN(_dragTop)) _dragTop = 0;
        DragHandle.CaptureMouse();
        e.Handled = true;
    }

    private void DragHandle_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging || Parent is not Canvas parent)
        {
            return;
        }

        var point = e.GetPosition(parent);
        Canvas.SetLeft(this, _dragLeft + point.X - _dragStart.X);
        Canvas.SetTop(this, _dragTop + point.Y - _dragStart.Y);
    }

    private void DragHandle_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging)
        {
            return;
        }

        _dragging = false;
        DragHandle.ReleaseMouseCapture();
        DragFinished?.Invoke();
        e.Handled = true;
    }
}
