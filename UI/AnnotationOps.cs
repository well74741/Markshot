using Markshot.Annotations;

namespace Markshot.UI;

/// <summary>Annotation operations shared by the capture overlay and the pin window.</summary>
internal static class AnnotationOps
{
    /// <summary>
    /// The key actually pressed. With a Chinese IME active WPF reports letters and
    /// Space as <see cref="Key.ImeProcessed"/>, and Alt combinations as <see cref="Key.System"/>.
    /// </summary>
    public static Key RealKey(KeyEventArgs e) => e.Key switch
    {
        Key.ImeProcessed => e.ImeProcessedKey,
        Key.System => e.SystemKey,
        _ => e.Key
    };

    public static bool IsModifier(Key key) => key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
        or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin;

    /// <summary>Creates the element a drag with <paramref name="tool"/> starts, or null.</summary>
    public static Annotation? Create(AnnotationTool tool, Point point, AnnotationToolbar toolbar, int number, BitmapSource source)
    {
        var color = toolbar.Color;
        var thickness = toolbar.Thickness;
        Annotation? created = tool switch
        {
            AnnotationTool.Rectangle => new RectAnnotation
            {
                Rect = new Rect(point, point), Color = color, Thickness = thickness,
                Fill = toolbar.FillEnabled, CornerRadius = toolbar.CornerRadius
            },
            AnnotationTool.Ellipse => new EllipseAnnotation
            {
                Rect = new Rect(point, point), Color = color, Thickness = thickness, Fill = toolbar.FillEnabled
            },
            AnnotationTool.Arrow => new ArrowAnnotation { Start = point, End = point, Color = color, Thickness = thickness, Style = toolbar.ArrowStyle },
            AnnotationTool.Polyline => new PolylineAnnotation { Color = color, Thickness = thickness },
            AnnotationTool.Line => new LineAnnotation { Start = point, End = point, Color = color, Thickness = thickness },
            AnnotationTool.Pen => new PenAnnotation { Color = color, Thickness = thickness, Softness = toolbar.Softness },
            AnnotationTool.Highlighter => new PenAnnotation { Color = color, Thickness = thickness, Highlight = true, Softness = toolbar.Softness, HighlighterOpacity = toolbar.HighlighterOpacity },
            AnnotationTool.Mosaic => new MosaicAnnotation { Rect = new Rect(point, point), BlockSize = toolbar.MosaicLevel, Blur = toolbar.MosaicBlur, Gaussian = toolbar.MosaicGaussian, Feather = toolbar.MosaicFeather },
            AnnotationTool.Spotlight => new SpotlightAnnotation
            {
                Rect = new Rect(point, point), Ellipse = toolbar.SpotlightEllipse, Darkness = toolbar.SpotlightDarkness, Feather = toolbar.SpotlightFeather
            },
            AnnotationTool.MosaicBrush => new MosaicBrushAnnotation
            {
                Thickness = Math.Max(2, thickness), BlockSize = toolbar.MosaicLevel, Blur = toolbar.MosaicBlur, Gaussian = toolbar.MosaicGaussian, Feather = toolbar.MosaicFeather
            },
            AnnotationTool.Number => new NumberAnnotation
            {
                Center = point, Number = number, Color = color, Thickness = 1.5, Radius = Math.Max(10, thickness),
                Hollow = toolbar.NumberHollow, Outlined = toolbar.NumberOutlined
            },
            _ => null
        };

        if (created != null)
        {
            created.Opacity = toolbar.ElementOpacity;
        }

        switch (created)
        {
            case PenAnnotation pen:
                pen.Points.Add(point);
                break;
            case MosaicBrushAnnotation brush:
                brush.Points.Add(point);
                MosaicBuilder.Rebuild(brush, source);
                break;
            case MosaicAnnotation box:
                MosaicBuilder.Rebuild(box, source);
                break;
        }

        return created;
    }

    /// <summary>True for an accidental click that produced no usable element.</summary>
    /// <summary>
    /// Plain wheel on a selected element: its thickness / size (a mosaic area has no stroke, so its strength).
    /// Returns the new size for the toolbar, or null when the toolbar size is unaffected.
    /// </summary>
    public static double? WheelSize(Annotation annotation, int delta, BitmapSource source)
    {
        var step = Math.Sign(delta);
        switch (annotation)
        {
            case TextAnnotation text:
                text.FontSize = Math.Clamp(text.FontSize + step * 2, 8, 120);
                return text.FontSize;
            case NumberAnnotation number:
                number.Radius = Math.Clamp(number.Radius + step * 2, 8, 80);
                return number.Radius;
            case WatermarkAnnotation watermark:
                watermark.FontSize = Math.Clamp(watermark.FontSize + step * 2, 10, 120);
                return watermark.FontSize;
            case ImageAnnotation:
                return null; // a picture has no stroke (Ctrl + wheel: its opacity)
            case MosaicAnnotation mosaic:
                mosaic.BlockSize = Math.Clamp(mosaic.BlockSize + step * 2, 4, 40);
                MosaicBuilder.Rebuild(mosaic, source);
                return null;
            case MosaicBrushAnnotation brush:
                brush.Thickness = Math.Clamp(brush.Thickness + step * 2, 4, 80);
                return brush.Thickness;
            case PenAnnotation pen when pen.GetType() == typeof(PenAnnotation):
                annotation.Thickness = Math.Clamp(Math.Round(annotation.Thickness) + step, 1, 100); // pen / highlighter: one notch = one size
                return annotation.Thickness;
            default:
                annotation.Thickness = Math.Clamp(Math.Round(annotation.Thickness) + step, 1, 24); // one notch = one size
                return annotation.Thickness;
        }
    }

    /// <summary>
    /// Whether a press inside the selection frame moves the element. With a freehand tool (or a
    /// drawing tool on a line-like element) only a press on the element itself does, so drawing
    /// over a freshly created (still selected) stroke keeps drawing.
    /// </summary>
    public static bool InsideMoves(Annotation selected, AnnotationTool tool, Point point, double tolerance)
    {
        var freehand = tool is AnnotationTool.Pen or AnnotationTool.Highlighter or AnnotationTool.MosaicBrush or AnnotationTool.Eraser or AnnotationTool.Cutout;
        var drawing = tool is not AnnotationTool.None and not AnnotationTool.Select;
        var open = selected is PenAnnotation or LineAnnotation or ArrowAnnotation or MosaicBrushAnnotation;
        return !(freehand || (drawing && open)) || selected.HitTest(point, tolerance);
    }

    /// <summary>
    /// Frame hit for the selection. An element that is selected only because it was just created
    /// (with a drawing tool still active) answers to its handle squares alone — the edges, the
    /// rotation band and the inside keep drawing — and not at all for click / freehand tools, so
    /// the next element can be drawn right next to it.
    /// </summary>
    public static FrameHit SelectionHit(Annotation selected, bool fresh, AnnotationTool tool, Point point, double unit)
    {
        if (AnnotationEditor.HitPointHandle(selected, point, unit) is var index and >= 0)
        {
            return new FrameHit(AnnotationEditor.PointHandleBase + index, false, false); // its points, with any tool
        }

        var drawing = tool is not AnnotationTool.None and not AnnotationTool.Select;
        if (!fresh || !drawing)
        {
            return AnnotationEditor.HitFrame(selected, point, unit);
        }

        if (tool is AnnotationTool.Number or AnnotationTool.Pen or AnnotationTool.Highlighter
            or AnnotationTool.MosaicBrush or AnnotationTool.Eraser or AnnotationTool.Cutout)
        {
            return FrameHit.None;
        }

        return AnnotationEditor.HitFrame(selected, point, unit, handlesOnly: true);
    }

    /// <summary>
    /// Offset from the pressed point to the grabbed handle of the element itself (the frame
    /// is drawn a few pixels outside the element). Adding it to the pointer keeps a click on a
    /// handle from making the element jump to the pointer.
    /// </summary>
    public static Vector ResizeGrab(Rect bounds, double rotation, int handle, Point press)
    {
        if (handle >= AnnotationEditor.PointHandleBase)
        {
            return default; // a point handle follows the pointer
        }

        var center = new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        var grabbed = AnnotationEditor.RotatePoint(AnnotationEditor.HandleCenters(bounds)[handle], center, rotation);
        return grabbed - press;
    }

    /// <summary>Tools that share one toolbar button (Tab / the button's menu switch between them).</summary>
    public static int VariantFamily(AnnotationTool tool) => tool switch
    {
        AnnotationTool.Rectangle or AnnotationTool.Ellipse => 1,
        AnnotationTool.Pen or AnnotationTool.Highlighter => 2,
        AnnotationTool.Arrow or AnnotationTool.Line or AnnotationTool.Polyline => 3,
        AnnotationTool.Mosaic or AnnotationTool.MosaicBrush => 4,
        AnnotationTool.Eraser or AnnotationTool.Cutout => 6,
        AnnotationTool.Text or AnnotationTool.Watermark => 5,
        AnnotationTool.Number or AnnotationTool.Spotlight => 7,
        _ => 0
    };

    public static bool SameVariantFamily(AnnotationTool a, AnnotationTool b) =>
        VariantFamily(a) != 0 && VariantFamily(a) == VariantFamily(b);

    /// <summary>Tab: the other tool of the same button (rectangle ↔ ellipse, pen ↔ highlighter …).</summary>
    public static AnnotationTool? NextVariant(AnnotationTool tool) => tool switch
    {
        AnnotationTool.Rectangle => AnnotationTool.Ellipse,
        AnnotationTool.Ellipse => AnnotationTool.Rectangle,
        AnnotationTool.Pen => AnnotationTool.Highlighter,
        AnnotationTool.Highlighter => AnnotationTool.Pen,
        AnnotationTool.Arrow => AnnotationTool.Line,
        AnnotationTool.Line => AnnotationTool.Arrow,
        AnnotationTool.Polyline => AnnotationTool.Arrow, // a style of the settings row; Tab switches the main kinds
        AnnotationTool.Eraser => AnnotationTool.Cutout,
        AnnotationTool.Cutout => AnnotationTool.Eraser,
        AnnotationTool.Mosaic => AnnotationTool.MosaicBrush,
        AnnotationTool.MosaicBrush => AnnotationTool.Mosaic,
        AnnotationTool.Text => AnnotationTool.Watermark,
        AnnotationTool.Watermark => AnnotationTool.Text,
        AnnotationTool.Number => AnnotationTool.Spotlight,
        AnnotationTool.Spotlight => AnnotationTool.Number,
        _ => null
    };

    /// <summary>The tool an element was drawn with.</summary>
    /// <summary>A pen / highlighter stroke (polylines and cut-outs are built on the pen but have no 软边).</summary>
    public static bool HasSoftEdge(Annotation annotation) => annotation is PenAnnotation and not PolylineAnnotation and not CutoutAnnotation;

    public static AnnotationTool ToolOf(Annotation annotation) => annotation switch
    {
        RectAnnotation => AnnotationTool.Rectangle,
        EllipseAnnotation => AnnotationTool.Ellipse,
        LineAnnotation => AnnotationTool.Line,
        ArrowAnnotation => AnnotationTool.Arrow,
        PolylineAnnotation => AnnotationTool.Polyline,
        PenAnnotation { Highlight: true } => AnnotationTool.Highlighter,
        PenAnnotation => AnnotationTool.Pen,
        MosaicAnnotation => AnnotationTool.Mosaic,
        MosaicBrushAnnotation => AnnotationTool.MosaicBrush,
        WatermarkAnnotation => AnnotationTool.Watermark,
        TextAnnotation => AnnotationTool.Text,
        NumberAnnotation => AnnotationTool.Number,
        SpotlightAnnotation => AnnotationTool.Spotlight,
        _ => AnnotationTool.None
    };

    /// <summary>Whether a selected element can be switched to another style of its button.</summary>
    public static bool CanConvert(Annotation annotation, AnnotationTool tool) => annotation switch
    {
        RectAnnotation or EllipseAnnotation => tool is AnnotationTool.Rectangle or AnnotationTool.Ellipse,
        LineAnnotation or ArrowAnnotation => tool is AnnotationTool.Line or AnnotationTool.Arrow,
        PolylineAnnotation => false,
        PenAnnotation => tool is AnnotationTool.Pen or AnnotationTool.Highlighter,
        _ => false
    } && ToolOf(annotation) != tool;

    /// <summary>Ctrl+wheel opacity step: 5 % per notch, never fully invisible.</summary>
    public static double WheelOpacity(double opacity, int delta) =>
        Math.Clamp(Math.Round(opacity + Math.Sign(delta) * 0.05, 2), 0.05, 1);

    public static bool IsTooSmall(Annotation annotation) => annotation switch
    {
        RectAnnotation rect => rect.Rect.Width < 2 && rect.Rect.Height < 2,
        EllipseAnnotation ellipse => ellipse.Rect.Width < 2 && ellipse.Rect.Height < 2,
        MosaicAnnotation box => box.Rect.Width < 2 || box.Rect.Height < 2,
        SpotlightAnnotation spot => spot.Rect.Width < 2 || spot.Rect.Height < 2,
        ArrowAnnotation arrow => (arrow.End - arrow.Start).Length < 2,
        LineAnnotation line => (line.End - line.Start).Length < 2,
        PolylineAnnotation polyline => polyline.Points.Count < 2,
        PenAnnotation pen => pen.Points.Count < 1,
        MosaicBrushAnnotation brush => brush.Points.Count < 1,
        _ => false
    };

    /// <summary>
    /// Binds a finished eraser stroke to every element it touches (SketchPlayer
    /// notes §4.2). Returns false when it touched nothing, so no undo step is needed.
    /// </summary>
    public static bool BindEraser(IReadOnlyList<Annotation> items, IReadOnlyList<Point> points, double width, double strength = 1, double softness = 0)
    {
        if (points.Count == 0)
        {
            return false;
        }

        var stroke = EraseStroke.Widen(points, width);
        var reach = stroke.Bounds;
        var touched = false;
        foreach (var item in items)
        {
            if (item.Protected || !item.Erasable)
            {
                continue;
            }

            var area = AnnotationEditor.RotatedBounds(item);
            area.Inflate(item.Thickness * 2 + 2, item.Thickness * 2 + 2);
            if (!area.IntersectsWith(reach))
            {
                continue;
            }

            item.AddEraseStroke(points, width, strength, softness);
            touched = true;
        }

        return touched;
    }

    /// <summary>
    /// Topmost element under the point. Freehand strokes and the watermark are
    /// not selectable this way; erased parts of an element do not hit.
    /// </summary>
    /// <param name="byContent">选择: by what is really at the point (see <see cref="Annotation.HitContent"/>), not the element's whole box.</param>
    public static Annotation? HitTest(IReadOnlyList<Annotation> items, Point point, double tolerance, bool byContent = false) =>
        HitTestCore(items, point, tolerance, byContent, outlineShapes: false);

    // A shape's fill is a valid starting area for another shape, not a grab target. Use this for both hover and press.
    public static Annotation? HitDrawingAnnotation(IReadOnlyList<Annotation> items, Point point, double tolerance, AnnotationTool tool) =>
        HitTestCore(items, point, tolerance, byContent: false, outlineShapes: tool is AnnotationTool.Rectangle or AnnotationTool.Ellipse);

    private static Annotation? HitTestCore(IReadOnlyList<Annotation> items, Point point, double tolerance, bool byContent, bool outlineShapes)
    {
        for (var i = items.Count - 1; i >= 0; i--)
        {
            var annotation = items[i];
            if (annotation.Protected) continue;
            if (annotation is PenAnnotation and not PolylineAnnotation or MosaicBrushAnnotation or WatermarkAnnotation)
            {
                continue;
            }

            var testPoint = point;
            if (Math.Abs(annotation.Rotation) > 0.01)
            {
                var bounds = annotation.Bounds;
                var center = new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
                testPoint = AnnotationEditor.RotatePoint(point, center, -annotation.Rotation);
            }

            var frame = annotation.Bounds;
            if (annotation.FlipX) testPoint.X = frame.Left + frame.Right - testPoint.X;
            if (annotation.FlipY) testPoint.Y = frame.Top + frame.Bottom - testPoint.Y;
            if (outlineShapes && (annotation is RectAnnotation or EllipseAnnotation))
            {
                var outline = annotation is RectAnnotation rect ? rect.HitOutline(testPoint, tolerance)
                    : ((EllipseAnnotation)annotation).HitOutline(testPoint, tolerance);
                if ((outline || (annotation.Fill && annotation.HitContent(testPoint, 0))) && !annotation.IsErasedAt(point))
                {
                    // An outline hidden behind a fill should not grab the pointer either.
                    return outline ? annotation : null;
                }
                continue;
            }

            if ((byContent ? annotation.HitContent(testPoint, tolerance) : annotation.HitTest(testPoint, tolerance)) && !annotation.IsErasedAt(point))
            {
                return annotation;
            }
        }

        return null;
    }

    /// <summary>聚焦's darkness for every spotlight of the canvas, at once (one undo step while the slider moves).</summary>
    public static void SetSpotlightDarkness(AnnotationEditor editor, AnnotationHistory history, double darkness, Action updateUndo)
    {
        var spots = editor.Items.OfType<SpotlightAnnotation>().ToList();
        if (spots.Count == 0 || spots.All(spot => Math.Abs(spot.Darkness - darkness) < 0.001))
        {
            return;
        }

        history.CheckpointCoalesced(editor.Items, "spotlight-darkness");
        foreach (var spot in spots)
        {
            spot.Darkness = darkness;
        }

        updateUndo();
        editor.InvalidateVisual();
    }

    public static WatermarkAnnotation? FindWatermark(IReadOnlyList<Annotation> items) =>
        items.OfType<WatermarkAnnotation>().FirstOrDefault();

    /// <summary>The canvas has one watermark at the very bottom; creates it on first use.</summary>
    public static WatermarkAnnotation EnsureWatermark(List<Annotation> items, Rect canvas, AnnotationToolbar toolbar, AnnotationHistory history)
    {
        if (FindWatermark(items) is { } existing)
        {
            existing.Rect = canvas;
            return existing;
        }

        history.Checkpoint(items);
        var watermark = new WatermarkAnnotation
        {
            Rect = canvas,
            Color = toolbar.Color,
            FontSize = Math.Max(10, toolbar.Thickness),
            Opacity = toolbar.WatermarkOpacity,
            Angle = toolbar.WatermarkAngle
        };
        items.Insert(0, watermark);
        return watermark;
    }

    /// <summary>Fits an element into <paramref name="target"/> (its unrotated box).</summary>
    public static void Resize(Annotation annotation, Rect target, int handle)
    {
        var source = annotation.Bounds;
        switch (annotation)
        {
            case RectAnnotation rect:
                rect.Rect = target;
                break;
            case EllipseAnnotation ellipse:
                ellipse.Rect = target;
                break;
            case MosaicAnnotation mosaic:
                mosaic.Rect = target; // the pattern is canvas-wide, nothing to rebuild
                break;
            case SpotlightAnnotation spotlight:
                spotlight.Rect = target;
                break;
            case LineAnnotation line:
                line.Start = MapShapePoint(line.Start, source, target);
                line.End = MapShapePoint(line.End, source, target);
                break;
            case ArrowAnnotation arrow:
                arrow.Start = MapShapePoint(arrow.Start, source, target);
                arrow.End = MapShapePoint(arrow.End, source, target);
                break;
            case TextAnnotation text:
            {
                // Text scales uniformly: edges use their own axis, corners the smaller ratio.
                var sx = target.Width / Math.Max(1, source.Width);
                var sy = target.Height / Math.Max(1, source.Height);
                var factor = handle is 3 or 7 ? sx : handle is 1 or 5 ? sy : Math.Min(sx, sy);
                text.FontSize = Math.Clamp(text.FontSize * factor, 6, 400);
                var size = text.Bounds.Size;
                // Keep the side opposite the handle in place.
                var x = handle is 0 or 6 or 7 ? target.Right - size.Width : target.X;
                var y = handle is 0 or 1 or 2 ? target.Bottom - size.Height : target.Y;
                text.Position = new Point(x + text.Padding, y + text.Padding);
                break;
            }
            case NumberAnnotation number:
                // A number badge grows / shrinks around its own centre. The size follows the dragged
                // handle's own direction (comparing with the changing current size made it flip back and forth).
                var badge = handle switch
                {
                    1 or 5 => target.Height,
                    3 or 7 => target.Width,
                    _ => Math.Max(target.Width, target.Height)
                };
                number.Radius = Math.Clamp(badge / 2, 8, 80);
                break;
            case ImageAnnotation picture:
                picture.Rect = target;
                break;
            case PenAnnotation pen:
                ScalePoints(pen.Points, source, target);
                break;
            case MosaicBrushAnnotation brush:
                ScalePoints(brush.Points, source, target);
                break;
        }
    }

    private static void ScalePoints(List<Point> points, Rect source, Rect target)
    {
        var sx = source.Width > 1 ? target.Width / source.Width : 1;
        var sy = source.Height > 1 ? target.Height / source.Height : 1;
        for (var i = 0; i < points.Count; i++)
        {
            points[i] = new Point(target.X + (points[i].X - source.X) * sx, target.Y + (points[i].Y - source.Y) * sy);
        }
    }

    private static Point MapShapePoint(Point point, Rect source, Rect target)
    {
        var sourceCenter = new Point(source.X + source.Width / 2, source.Y + source.Height / 2);
        var targetCenter = new Point(target.X + target.Width / 2, target.Y + target.Height / 2);
        var sx = source.Width > 1 ? target.Width / source.Width : 1;
        var sy = source.Height > 1 ? target.Height / source.Height : 1;
        return new Point(
            targetCenter.X + (point.X - sourceCenter.X) * sx,
            targetCenter.Y + (point.Y - sourceCenter.Y) * sy);
    }

    /// <summary>
    /// Resizes from a handle in the element's own (rotated) frame: the opposite
    /// side/corner stays fixed on screen even when the element is rotated.
    /// Shift on a corner keeps the aspect ratio.
    /// </summary>
    public static Rect ResizeFromHandle(Rect start, double rotation, int handle, Point pointer, bool keepAspect)
    {
        var c0 = new Point(start.X + start.Width / 2, start.Y + start.Height / 2);
        var local = AnnotationEditor.RotatePoint(pointer, c0, -rotation);

        double left = start.Left, top = start.Top, right = start.Right, bottom = start.Bottom;
        switch (handle)
        {
            case 0: left = local.X; top = local.Y; break;
            case 1: top = local.Y; break;
            case 2: right = local.X; top = local.Y; break;
            case 3: right = local.X; break;
            case 4: right = local.X; bottom = local.Y; break;
            case 5: bottom = local.Y; break;
            case 6: left = local.X; bottom = local.Y; break;
            case 7: left = local.X; break;
        }

        var width = Math.Max(4, Math.Abs(right - left));
        var height = Math.Max(4, Math.Abs(bottom - top));
        if (keepAspect && handle is 0 or 2 or 4 or 6 && start.Width > 0 && start.Height > 0)
        {
            var k = Math.Max(width / start.Width, height / start.Height);
            width = start.Width * k;
            height = start.Height * k;
            // Re-anchor at the fixed corner, on whichever side of it the pointer is (past it = mirrored).
            var fixedX = handle is 0 or 6 ? start.Right : start.Left;
            var fixedY = handle is 0 or 2 ? start.Bottom : start.Top;
            var towardX = local.X >= fixedX ? 1 : -1;
            var towardY = local.Y >= fixedY ? 1 : -1;
            left = fixedX;
            right = fixedX + towardX * width;
            top = fixedY;
            bottom = fixedY + towardY * height;
        }

        var localBox = new Rect(Math.Min(left, right), Math.Min(top, bottom), width, height);
        // The box centre in local space → screen space; the unrotated box sits around it.
        var localCenter = new Point(localBox.X + localBox.Width / 2, localBox.Y + localBox.Height / 2);
        var center = AnnotationEditor.RotatePoint(localCenter, c0, rotation);
        return new Rect(center.X - width / 2, center.Y - height / 2, width, height);
    }

    /// <summary>
    /// A side dragged across the opposite one: (left-right, top-bottom) mirrored from how the drag started.
    /// </summary>
    public static (bool X, bool Y) CrossedSides(Rect start, double rotation, int handle, Point pointer)
    {
        var c0 = new Point(start.X + start.Width / 2, start.Y + start.Height / 2);
        var local = AnnotationEditor.RotatePoint(pointer, c0, -rotation);
        var x = handle switch
        {
            0 or 6 or 7 => local.X > start.Right,
            2 or 3 or 4 => local.X < start.Left,
            _ => false
        };
        var y = handle switch
        {
            0 or 1 or 2 => local.Y > start.Bottom,
            4 or 5 or 6 => local.Y < start.Top,
            _ => false
        };
        return (x, y);
    }

    /// <summary>
    /// Resizes from a handle; dragged past the opposite side the element turns over (mirrored), as if pulled through.
    /// <paramref name="flipped"/> is what has been mirrored so far in this drag.
    /// </summary>
    public static void ResizeThrough(Annotation annotation, Rect start, int handle, Point pointer, bool keepAspect, ref (bool X, bool Y) flipped)
    {
        var target = ResizeFromHandle(start, annotation.Rotation, handle, pointer, keepAspect);
        Resize(annotation, target, handle);
        var crossed = CrossedSides(start, annotation.Rotation, handle, pointer);
        if (crossed.X != flipped.X)
        {
            Mirror(annotation, horizontal: true);
        }

        if (crossed.Y != flipped.Y)
        {
            Mirror(annotation, horizontal: false);
        }

        flipped = crossed;
    }

    /// <summary>Turns an element over within its own box (text stays readable; symmetric shapes need nothing).</summary>
    public static void Mirror(Annotation annotation, bool horizontal)
    {
        if (annotation.Protected) return;
        var box = annotation.Bounds;
        var cx = box.X + box.Width / 2;
        var cy = box.Y + box.Height / 2;
        Point Map(Point p) => horizontal ? new Point(2 * cx - p.X, p.Y) : new Point(p.X, 2 * cy - p.Y);
        if (annotation is not TextAnnotation)
        {
            ReorientMasks(annotation, horizontal ? 'H' : 'V');
        }

        switch (annotation)
        {
            case LineAnnotation line:
                line.Start = Map(line.Start);
                line.End = Map(line.End);
                line.Bend = horizontal ? new Vector(-line.Bend.X, line.Bend.Y) : new Vector(line.Bend.X, -line.Bend.Y);
                break;
            case ArrowAnnotation arrow:
                arrow.Start = Map(arrow.Start);
                arrow.End = Map(arrow.End);
                arrow.Bend = horizontal ? new Vector(-arrow.Bend.X, arrow.Bend.Y) : new Vector(arrow.Bend.X, -arrow.Bend.Y);
                break;
            case PolylineAnnotation polyline:
                for (var i = 0; i < polyline.Points.Count; i++)
                {
                    polyline.Points[i] = Map(polyline.Points[i]);
                }

                foreach (var key in polyline.Bends.Keys.ToList())
                {
                    var b = polyline.Bends[key];
                    polyline.Bends[key] = horizontal ? new Vector(-b.X, b.Y) : new Vector(b.X, -b.Y);
                }

                break;
            case PenAnnotation pen:
                for (var i = 0; i < pen.Points.Count; i++)
                {
                    pen.Points[i] = Map(pen.Points[i]);
                }

                break;
            case MosaicBrushAnnotation brush:
                for (var i = 0; i < brush.Points.Count; i++)
                {
                    brush.Points[i] = Map(brush.Points[i]);
                }

                break;
            case NumberAnnotation number:
                number.Center = Map(number.Center);
                if (number.Tail is { } tail) number.Tail = Map(tail);
                break;
            case ImageAnnotation picture:
            {
                var turn = new ScaleTransform(horizontal ? -1 : 1, horizontal ? 1 : -1);
                picture.Image = picture.Image == null ? null : ImageOps.Normalize(new TransformedBitmap(picture.Image, turn));
                picture.Origin = picture.Origin == null ? null : ImageOps.Normalize(new TransformedBitmap(picture.Origin, turn));
                break;
            }
        }
    }

    /// <summary>Flip selected elements in their combined frame; text remains editable (glyph mirror, not rasterisation).</summary>
    public static void FlipElements(IReadOnlyList<Annotation> selection, bool horizontal)
    {
        var items = selection.Where(a => !a.Protected).ToList();
        var frame = Rect.Empty;
        foreach (var item in items) frame.Union(AnnotationEditor.RotatedBounds(item));
        if (frame.IsEmpty) return;
        foreach (var item in items)
        {
            var box = item.Bounds;
            if (item is TextAnnotation)
            {
                if (horizontal) item.FlipX = !item.FlipX; else item.FlipY = !item.FlipY;
            }
            else Mirror(item, horizontal);
            // Reflection in canvas axes also reverses the local rotation.
            item.Rotation = -item.Rotation;
            item.Translate(horizontal ? frame.Left + frame.Right - box.Left - box.Right : 0,
                horizontal ? 0 : frame.Top + frame.Bottom - box.Top - box.Bottom);
        }
    }

    /// <summary>Keeps bound eraser holes in place when the pin image is flipped ('H', 'V') or turned ('R').</summary>
    public static void ReorientMasks(Annotation annotation, char op)
    {
        if (annotation.EraseMasks is not { Count: > 0 } masks || annotation is TextAnnotation)
        {
            return;
        }

        for (var i = 0; i < masks.Count; i++)
        {
            var m = masks[i];
            var w = m.RecordedSize.Width;
            var h = m.RecordedSize.Height;
            masks[i] = op switch
            {
                'H' => new EraseStroke(m.Points.Select(p => new Point(w - p.X, p.Y)).ToList(), m.Width, m.RecordedSize, m.Strength, m.Softness),
                'V' => new EraseStroke(m.Points.Select(p => new Point(p.X, h - p.Y)).ToList(), m.Width, m.RecordedSize, m.Strength, m.Softness),
                _ => new EraseStroke(m.Points.Select(p => new Point(p.Y, w - p.X)).ToList(), m.Width, new Size(h, w), m.Strength, m.Softness)
            };
        }

        annotation.MaskCache = null;
        annotation.ClipCache = null;
    }

    public static Rect ScaleAround(Rect rect, Point center, double factor)
    {
        var width = Math.Max(4, rect.Width * factor);
        var height = Math.Max(4, rect.Height * factor);
        return new Rect(center.X - width / 2, center.Y - height / 2, width, height);
    }

    /// <summary>
    /// Copies a capture's annotations into pin coordinates (origin at the
    /// selection's top-left) so they stay editable in the pin.
    /// </summary>
    public static List<Annotation> ToPinSpace(IEnumerable<Annotation> items, Point origin, BitmapSource pinBase)
    {
        var result = new List<Annotation>();
        foreach (var item in items)
        {
            var copy = item.Clone();
            copy.Protected = false; // editor lock is not a normal pin edit restriction
            copy.Translate(-origin.X, -origin.Y);
            switch (copy)
            {
                case WatermarkAnnotation watermark:
                    watermark.Rect = new Rect(0, 0, pinBase.PixelWidth, pinBase.PixelHeight);
                    break;
                case MosaicAnnotation or MosaicBrushAnnotation:
                    MosaicBuilder.Rebuild(copy, pinBase);
                    break;
            }

            result.Add(copy);
        }

        return result;
    }
}

/// <summary>
/// Copy / paste of annotation elements (Ctrl+C / Ctrl+V with an element selected), shared by
/// the capture and pin windows. Freehand strokes and the watermark are not copied.
/// </summary>
internal static class AnnotationClipboard
{
    private static Annotation? _item;
    private static List<Annotation>? _group; // a 多选 copied together (Ctrl+C with several selected)
    private static int _pastes;

    public static bool HasContent => _item != null || _group is { Count: > 0 };

    public static bool CanCopy(Annotation annotation) =>
        annotation is PolylineAnnotation || annotation is not (PenAnnotation or MosaicBrushAnnotation or WatermarkAnnotation);

    public static bool CanCopyGroupMember(Annotation annotation) =>
        annotation is not (CutoutAnnotation or WatermarkAnnotation) && !annotation.Hidden && !annotation.Protected;

    public static Annotation CloneForDuplication(Annotation source)
    {
        var copy = source.Clone();
        copy.Protected = false;
        if (copy is ImageAnnotation image) image.IsInitialImage = false;
        return copy;
    }

    public static void Copy(Annotation annotation)
    {
        _item = annotation.Clone();
        _group = null;
        _pastes = 0;
        _copiedAt = GetClipboardSequenceNumber();
    }

    /// <summary>Ctrl+C with several elements selected: the group is copied as elements (never the composed canvas picture).</summary>
    public static void CopyGroup(IReadOnlyList<Annotation> selection)
    {
        var items = selection.Where(CanCopyGroupMember).Select(CloneForDuplication).ToList();
        if (items.Count == 0) return;
        if (items.Count == 1)
        {
            Copy(items[0]);
            return;
        }

        _group = items;
        _item = null;
        _pastes = 0;
    }

    /// <summary>True when the last copy was a group: pasting gives the elements back, not a picture.</summary>
    public static bool HasGroup => _group is { Count: > 1 };

    private static uint _copiedAt;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    /// <summary>Something (a picture …) was copied in Windows after the element was copied here.</summary>
    public static bool SystemClipboardIsNewer => _item == null || GetClipboardSequenceNumber() != _copiedAt;

    /// <summary>A copy offset a little further for each paste, kept inside <paramref name="canvas"/>.</summary>
    public static Annotation? Paste(Rect canvas)
    {
        if (_item == null)
        {
            return null;
        }

        _pastes++;
        var copy = CloneForDuplication(_item);
        var offset = 16 * _pastes;
        copy.Translate(offset, offset);
        var bounds = copy.Bounds;
        if (!canvas.IsEmpty && !canvas.Contains(new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2)))
        {
            // Pasted into another canvas (capture -> pin …): put it in the middle.
            copy.Translate(canvas.X + canvas.Width / 2 - (bounds.X + bounds.Width / 2) + offset - 16,
                canvas.Y + canvas.Height / 2 - (bounds.Y + bounds.Height / 2) + offset - 16);
        }

        return copy;
    }

    /// <summary>A group paste keeps its elements' places among themselves; a single element comes back as one.</summary>
    public static List<Annotation> PasteGroup(Rect canvas)
    {
        var result = new List<Annotation>();
        if (_group is { Count: > 1 } items)
        {
            _pastes++;
            var offset = new Vector(16 * _pastes, 16 * _pastes);
            var frame = AnnotationEditor.BoundsOfGroup(items);
            if (!canvas.IsEmpty && !frame.IsEmpty && !canvas.Contains(Rect.Offset(frame, offset)))
            {
                // Compute one displacement for all members. Moving only those outside the destination would
                // split the group apart when pasting at the edge or onto a smaller canvas.
                offset = new Vector(canvas.X + canvas.Width / 2 - (frame.X + frame.Width / 2),
                    canvas.Y + canvas.Height / 2 - (frame.Y + frame.Height / 2));
            }

            foreach (var source in items)
            {
                var copy = CloneForDuplication(source);
                copy.Translate(offset.X, offset.Y);
                result.Add(copy);
            }

            return result;
        }

        if (Paste(canvas) is { } single)
        {
            result.Add(single);
        }

        return result;
    }
}

