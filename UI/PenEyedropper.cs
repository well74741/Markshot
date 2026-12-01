namespace Markshot.UI;

/// <summary>
/// 吸色 with the pen (capture, pin, image editor): while Alt is held with the pen / highlighter in hand a
/// cross follows the pointer with the colour under it; a click takes that colour for the pen. The
/// colour comes from what the window shows (picture and annotations), read by the owner.
/// </summary>
public sealed class PenEyedropper
{
    private readonly Annotations.AnnotationEditor _editor;
    private readonly Func<Point, Color?> _colorAt;

    /// <param name="editor">Draws the cross.</param>
    /// <param name="colorAt">The colour at a canvas point (null outside the picture).</param>
    internal PenEyedropper(Annotations.AnnotationEditor editor, Func<Point, Color?> colorAt)
    {
        _editor = editor;
        _colorAt = colorAt;
    }

    public bool Active => _editor.Eyedrop != null;

    public static bool IsPen(Annotations.AnnotationTool tool) =>
        tool is Annotations.AnnotationTool.Pen or Annotations.AnnotationTool.Highlighter;

    public static bool AltDown => (Keyboard.Modifiers & ModifierKeys.Alt) != 0;

    /// <summary>The pointer moved (or Alt changed): shows / moves / hides the cross. True while it is on.</summary>
    public bool Update(Annotations.AnnotationTool tool, Point canvasPoint, bool drawing)
    {
        if (!IsPen(tool) || !AltDown || drawing)
        {
            Hide();
            return false;
        }

        _editor.Eyedrop = (canvasPoint, _colorAt(canvasPoint));
        _editor.InvalidateVisual();
        return true;
    }

    /// <summary>A click while the cross is on: the colour there (null = nothing to take).</summary>
    public Color? Pick(Point canvasPoint)
    {
        var color = _colorAt(canvasPoint);
        Hide();
        return color is { } c ? Color.FromRgb(c.R, c.G, c.B) : null;
    }

    public void Hide()
    {
        if (_editor.Eyedrop == null)
        {
            return;
        }

        _editor.Eyedrop = null;
        _editor.InvalidateVisual();
    }

    /// <summary>Samples the current canvas content at native resolution, without rendering its UI or a full frame.</summary>
    public static Color? SampleCanvas(Annotations.AnnotationEditor editor, Point pixel, BitmapSource source,
        double sourceOpacity = 1, BitmapSource? overlay = null, Rect overlayArea = default)
    {
        if (!InImage(source, pixel) || editor.ContentArea(source) is not { } area)
        {
            return null;
        }

        var x = Math.Floor(pixel.X);
        var y = Math.Floor(pixel.Y);
        if (!area.Bounds.IntersectsWith(new Rect(x, y, 1, 1)))
        {
            return null;
        }

        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.NearestNeighbor);
        using (var dc = visual.RenderOpen())
        {
            // The target sees only the pixel containing the pointer; keep the canvas's pixel grid aligned.
            dc.PushTransform(new TranslateTransform(-x, -y));
            dc.PushClip(Annotations.Cutouts.Exclude(editor.Items, area));
            dc.PushOpacity(sourceOpacity);
            dc.DrawImage(source, new Rect(0, 0, source.PixelWidth, source.PixelHeight));
            dc.Pop();
            if (overlay != null)
            {
                dc.DrawImage(overlay, overlayArea);
            }

            dc.Pop();
            dc.PushClip(area);
            editor.DrawContentLayers(dc, showHover: false);
            dc.Pop();
            dc.Pop();
        }

        var target = new RenderTargetBitmap(1, 1, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        return Sample(target, new Point());
    }

    private static bool InImage(BitmapSource image, Point pixel) =>
        pixel.X >= 0 && pixel.Y >= 0 && pixel.X < image.PixelWidth && pixel.Y < image.PixelHeight;

    /// <summary>The colour of one pixel of a picture (null outside it or where it is see-through).</summary>
    public static Color? Sample(BitmapSource image, Point pixel)
    {
        if (!InImage(image, pixel))
        {
            return null;
        }

        var x = (int)Math.Floor(pixel.X);
        var y = (int)Math.Floor(pixel.Y);

        BitmapSource bgra = image.Format == PixelFormats.Bgra32 || image.Format == PixelFormats.Pbgra32
            ? image
            : new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var px = new byte[4];
        bgra.CopyPixels(new Int32Rect(x, y, 1, 1), px, 4, 0);
        if (px[3] == 0)
        {
            return null;
        }

        if (bgra.Format == PixelFormats.Pbgra32 && px[3] < 255)
        {
            // Premultiplied: recover straight RGB, rounding rather than truncating each channel.
            byte Straight(byte channel) => (byte)Math.Min(255, (channel * 255 + px[3] / 2) / px[3]);
            return Color.FromRgb(Straight(px[2]), Straight(px[1]), Straight(px[0]));
        }

        return Color.FromRgb(px[2], px[1], px[0]);
    }

    /// <summary>The tablet pen's pressure for this event (null with a mouse, or a pen that does not report it).</summary>
    public static float? Pressure(MouseEventArgs e, IInputElement relativeTo)
    {
        if (e.StylusDevice is not { } stylus)
        {
            return null;
        }

        var points = stylus.GetStylusPoints(relativeTo);
        if (points.Count == 0 || !points[^1].HasProperty(StylusPointProperties.NormalPressure))
        {
            return null;
        }

        return points[^1].PressureFactor;
    }
}
