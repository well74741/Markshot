using Markshot.Annotations;

namespace Markshot.UI;

public sealed partial class ImageEditorWindow
{
    private static readonly ImageAdjust NeutralColour = new();
    private readonly HashSet<ImageAnnotation> _pendingColourPictures = new();

    private bool Colourable(Annotation item) => !item.Hidden && item switch
    {
        ImageAnnotation { Image: not null } picture => CanModifyElement(picture) || (picture.IsInitialImage && _unlockForColour?.IsChecked == true),
        RectAnnotation or EllipseAnnotation or ArrowAnnotation or LineAnnotation or TextAnnotation or NumberAnnotation
            or PenAnnotation and not CutoutAnnotation => CanModifyElement(item),
        _ => false // cutouts, mosaics and spotlights are effects on other layers, not colours to grade
    };

    private Annotation[] ColourTargets()
    {
        if (!_hasImage) return Array.Empty<Annotation>();
        if (_group.Count != 0) return _group.Where(Colourable).ToArray();
        if (_selected != null) return Colourable(_selected) ? new[] { _selected } : Array.Empty<Annotation>();

        // Without an explicit selection, adjust the original. Do not silently fall through to
        // another layer if the original is locked and the colour-only permission is off.
        var pictures = Editor.Items.OfType<ImageAnnotation>();
        var original = pictures.FirstOrDefault(item => item.IsInitialImage) ?? pictures.FirstOrDefault(Colourable);
        return original != null && Colourable(original) ? new Annotation[] { original } : Array.Empty<Annotation>();
    }

    private static ImageAdjust AdjustmentOf(Annotation item) =>
        (item is ImageAnnotation picture ? picture.Adjust : item.ElementAdjustment) ?? NeutralColour;

    private void RefreshColourSelection()
    {
        if (_colourBody == null) return;
        var targets = ColourTargets();
        if (_panelColourTargets.SequenceEqual(targets) && _colourBody.IsEnabled == (targets.Length > 0)) return;
        BakeAdjust();
        RefreshColourControls(targets);
        UpdateResetButtons();
    }

    private void RefreshColourControls(Annotation[] targets)
    {
        _panelColourTargets = targets;
        var representative = targets.FirstOrDefault();
        var adjust = representative != null ? AdjustmentOf(representative) : NeutralColour;
        var raster = targets.OfType<ImageAnnotation>().FirstOrDefault();
        var spatial = raster?.Adjust ?? NeutralColour;
        var syncing = _syncingControls;
        _syncingControls = true;
        try
        {
            _sliders["Brightness"].Slider.Value = adjust.Brightness;
            _sliders["Contrast"].Slider.Value = adjust.Contrast;
            _sliders["Saturation"].Slider.Value = adjust.Saturation;
            _sliders["Hue"].Slider.Value = adjust.Hue;
            _sliders["Temperature"].Slider.Value = adjust.Temperature;
            _sliders["Opacity"].Slider.Value = adjust.Opacity;
            _sliders["Sharpen"].Slider.Value = spatial.Sharpen;
            _sliders["Blur"].Slider.Value = spatial.Blur;
            _invert.IsChecked = adjust.Invert;
            if (_colourBody != null) _colourBody.IsEnabled = representative != null;
            _sliders["Sharpen"].Slider.IsEnabled = _sliders["Blur"].Slider.IsEnabled = raster != null;
            if (_autoEnhance != null) _autoEnhance.IsEnabled = raster != null;
        }
        finally { _syncingControls = syncing; }
    }

    private void AdjustChanged(string control, double value)
    {
        if (_syncingControls || !_hasImage) return;
        // In a group, touching one slider must not copy all the first layer's other settings to the rest.
        EditColours(ColourTargets(), (_, current) => control switch
        {
            "Brightness" => current with { Brightness = value },
            "Contrast" => current with { Contrast = value },
            "Saturation" => current with { Saturation = value },
            "Hue" => current with { Hue = value },
            "Temperature" => current with { Temperature = value },
            "Opacity" => current with { Opacity = value },
            "Sharpen" => current with { Sharpen = value },
            "Blur" => current with { Blur = value },
            "Invert" => current with { Invert = value != 0 },
            _ => current
        });
    }

    /// <summary>Set the current selection's colour adjustment without flattening editable elements.</summary>
    public void SetAdjust(ImageAdjust adjust)
    {
        var targets = ColourTargets();
        if (EditColours(targets, (_, _) => adjust))
        {
            RefreshColourControls(targets);
            UpdateResetButtons();
        }
    }

    private bool EditColours(Annotation[] targets, Func<Annotation, ImageAdjust, ImageAdjust> change, bool checkpoint = true)
    {
        if (_adjustPending && !_adjustTargets.SequenceEqual(targets)) BakeAdjust();
        var updates = new List<(Annotation Item, ImageAdjust Grade)>();
        foreach (var item in targets)
        {
            var current = AdjustmentOf(item);
            var next = change(item, current);
            if (item is not ImageAnnotation) next = next with { Sharpen = 0, Blur = 0 };
            if (!next.SameAs(current)) updates.Add((item, next));
        }
        if (updates.Count == 0) return false;
        if (checkpoint && !_adjustPending) _history.Checkpoint(Editor.Items);

        foreach (var (item, grade) in updates)
        {
            if (item is ImageAnnotation picture && picture.Image != null)
            {
                picture.Origin ??= picture.Image;
                picture.Adjust = grade;
                picture.Image = grade.IsNeutral ? picture.Origin : ImageOps.Adjust(ColourProxy(picture.Origin), grade);
                _pendingColourPictures.Add(picture);
            }
            else
            {
                item.ElementAdjustment = grade.IsNeutral ? null : grade;
            }
        }
        _adjustTargets = targets;
        _adjustPending = true;
        Editor.InvalidateVisual();
        UpdateUndoButtons();
        UpdateResetButtons();
        _adjustTimer.Stop();
        _adjustTimer.Start();
        return true;
    }

    private BitmapSource ColourProxy(BitmapSource origin)
    {
        var side = Math.Max(origin.PixelWidth, origin.PixelHeight);
        if (side <= PreviewSide) return origin;
        if (_colourProxies.TryGetValue(origin, out var proxy)) return proxy;
        proxy = ImageOps.Resize(origin, Math.Max(1, origin.PixelWidth * PreviewSide / side), Math.Max(1, origin.PixelHeight * PreviewSide / side));
        if (_colourProxies.Count < 4) _colourProxies.Add(origin, proxy);
        return proxy;
    }

    private void DiscardColourPreview()
    {
        _adjustTimer.Stop();
        _adjustPending = false;
        _adjustTargets = Array.Empty<Annotation>();
        _pendingColourPictures.Clear();
        _colourProxies.Clear();
    }

    private void BakeAdjust()
    {
        var hadPictures = _pendingColourPictures.Count != 0;
        foreach (var picture in _pendingColourPictures)
        {
            if (picture is { Origin: { } origin, Adjust: { } grade })
                picture.Image = grade.IsNeutral ? origin : ImageOps.Adjust(origin, grade);
        }
        DiscardColourPreview();
        if (hadPictures)
        {
            RebuildMosaics();
            Editor.InvalidateVisual();
        }
    }

    private void ResetAdjust()
    {
        BakeAdjust();
        var targets = ColourTargets();
        EditColours(targets, (_, _) => NeutralColour);
        RefreshColourControls(targets);
        UpdateResetButtons();
    }

    /// <summary>Stretch each selected photograph's own tonal range.</summary>
    public void AutoEnhance()
    {
        var targets = ColourTargets();
        if (!targets.OfType<ImageAnnotation>().Any()) return;
        BakeAdjust();
        var changed = EditColours(targets, (item, current) => item is ImageAnnotation picture &&
            ImageOps.AutoLevels((picture.Origin ?? picture.Image)!) is { } curve
                ? current with { Curve = curve, Saturation = current.Saturation == 0 ? 10 : current.Saturation }
                : current);
        RefreshColourControls(targets);
        Notice(changed ? "已自动增强（可在曲线里微调，Ctrl+Z 撤销）" : "所选图片的明暗不需要增强");
    }

    private void OpenCurves()
    {
        var targets = ColourTargets();
        if (targets.Length == 0) return;
        BakeAdjust();
        var saved = targets.ToDictionary(item => item, AdjustmentOf);
        var first = targets[0];
        // A vector element has a palette, not a bitmap histogram.
        var histogram = first is ImageAnnotation picture ? ColourProxy((picture.Origin ?? picture.Image)!) : ImageOps.Solid(16, 16, first.Color);
        var window = new CurvesWindow(saved[first].Curve, histogram) { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        _history.Arm(Editor.Items);
        window.CurveChanged += curve => EditColours(targets, (_, current) => current with { Curve = ToneCurve.IsStraight(curve) ? null : curve }, checkpoint: false);
        try { window.ShowDialog(); }
        finally
        {
            if (!window.Accepted) EditColours(targets, (item, _) => saved[item], checkpoint: false);
            BakeAdjust();
            if (window.Accepted && targets.Any(item => !AdjustmentOf(item).SameAs(saved[item]))) _history.CommitArmed();
            else _history.Disarm();
            RefreshColourControls(targets);
            UpdateUndoButtons();
            UpdateResetButtons();
        }
    }
}
