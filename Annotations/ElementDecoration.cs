namespace Markshot.Annotations;

/// <summary>Paints vector styles around the actual ink rather than the element's bounding box.
/// The content stays a vector drawing, including at export resolution.</summary>
internal static class ElementDecoration
{
    internal static void Draw(DrawingContext dc, Annotation item)
    {
        if (item is ImageAnnotation || !item.SupportsDecoration || (item.ShadowSize <= 0.5 && item.BorderWidth <= 0.25))
        {
            item.Draw(dc); // Images already draw their own style; unstyled items pay no geometry cost.
            return;
        }

        var content = new DrawingGroup();
        using (var draw = content.Open()) item.Draw(draw);
        if (Ink(content) is { } silhouette)
        {
            if (item.ShadowSize > 0.5)
            {
                // Soft, downward shadow using translucent vector rings, as on an opaque picture.
                var size = Math.Min(60, item.ShadowSize);
                var count = Math.Clamp((int)Math.Ceiling(size / 2), 3, 14);
                var fill = new SolidColorBrush(Color.FromArgb((byte)Math.Max(4, 105 / count), 0, 0, 0));
                dc.PushTransform(new TranslateTransform(0, size * 0.35));
                for (var k = count; k > 0; k--)
                {
                    var pen = new Pen(fill, 2 * size * k / count) { LineJoin = PenLineJoin.Round };
                    dc.DrawGeometry(fill, pen, silhouette);
                }
                dc.Pop();
            }

            if (item.BorderWidth > 0.25 && item.BorderColor.A > 0)
            {
                var pen = new Pen(Brushes.Black, Math.Min(24, item.BorderWidth) * 2) { LineJoin = PenLineJoin.Round };
                var edge = silhouette.GetWidenedPathGeometry(pen);
                // Only the part outside the ink. The outline must not fill a hollow shape or tint its paint.
                dc.DrawGeometry(new SolidColorBrush(item.BorderColor), null,
                    Geometry.Combine(edge, silhouette, GeometryCombineMode.Exclude, null));
            }
        }
        dc.DrawDrawing(content);
    }

    private static bool Visible(Brush? brush) => brush is { Opacity: > 0 } && brush is not SolidColorBrush { Color.A: <= 1 };

    private static Geometry? Ink(Drawing drawing)
    {
        switch (drawing)
        {
            case GeometryDrawing { Geometry: { } geometry } styled:
                return Union(Visible(styled.Brush) ? geometry : null,
                    styled.Pen is { Thickness: > 0 } pen && Visible(pen.Brush) ? geometry.GetWidenedPathGeometry(pen) : null);
            case GlyphRunDrawing { GlyphRun: { } glyphs } text when Visible(text.ForegroundBrush):
                return glyphs.BuildGeometry();
            case DrawingGroup { Opacity: > 0 } group:
                Geometry? region = null;
                foreach (var child in group.Children) region = Union(region, Ink(child));
                if (region == null) return null;
                if (group.ClipGeometry is { } clip) region = Geometry.Combine(region, clip, GeometryCombineMode.Intersect, null);
                return group.Transform is { Value.IsIdentity: false } transform
                    ? new GeometryGroup { Transform = transform, Children = { region } } : region;
            default:
                return null;
        }
    }

    private static Geometry? Union(Geometry? first, Geometry? next) => first == null ? next : next == null ? first
        : Geometry.Combine(first, next, GeometryCombineMode.Union, null);
}
