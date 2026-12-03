using System.Windows.Media;

namespace Markshot.Services;

public static partial class ImmersiveTranslator
{
    internal readonly record struct LayoutFrame(Matrix ToImage, int Width, int Height);
    private const double MinimumSkew = 0.8;
    private const double SimilarAngle = 2.25;

    private static List<Paragraph> AnalyzeLayout(Pixels pixels, IReadOnlyList<OcrTextBlock> blocks)
    {
        var upright = new List<OcrTextBlock>();
        var tilted = new List<(OcrTextBlock Block, double Angle, double Weight)>();
        foreach (var block in blocks)
        {
            if (block.Box.Width <= 0 || block.Box.Height <= 0) continue;
            if (block.Quad is { } quad && Skew(quad) is { } skew && Math.Abs(skew.Angle) >= MinimumSkew)
                tilted.Add((block, skew.Angle, skew.Weight));
            else
                upright.Add(block);
        }

        var result = GroupParagraphs(upright.Select(block => Measure(pixels, block)).ToList());
        if (tilted.Count == 0) return result;

        // Use a local frame per orientation, not one angle for an entire screenshot that could contain
        // both a tilted page and ordinary UI. Longer lines provide the more stable direction estimates.
        var families = new List<(double Seed, List<(OcrTextBlock Block, double Angle, double Weight)> Lines)>();
        foreach (var line in tilted.OrderByDescending(line => line.Weight))
        {
            var family = families.FirstOrDefault(f => Math.Abs(f.Seed - line.Angle) <= SimilarAngle).Lines;
            if (family != null) family.Add(line);
            else families.Add((line.Angle, new() { line }));
        }

        foreach (var family in families)
        {
            var angle = family.Lines.Sum(line => line.Angle * line.Weight) / family.Lines.Sum(line => line.Weight);
            var frame = CreateFrame(pixels.SourceWidth, pixels.SourceHeight, angle, out var toLayout);
            var layout = pixels with { Frame = frame }; // shares the original pixel data, sampled in the local frame
            var measured = new List<Line>(family.Lines.Count);
            foreach (var (block, _, _) in family.Lines)
            {
                var box = BoundsInLayout(block.Quad!.Value, toLayout, frame);
                if (box.Width > 0 && box.Height > 0) measured.Add(Measure(layout, block with { Box = box }));
            }

            result.AddRange(GroupParagraphs(measured).Select(paragraph => paragraph with { Frame = frame }));
        }

        Point ImageStart(Paragraph p)
        {
            var first = new Point(p.Lines[0].Box.X, p.Lines[0].Box.Y);
            return p.Frame is { } frame ? frame.ToImage.Transform(first) : first;
        }
        return result.OrderBy(p => ImageStart(p).Y).ThenBy(p => ImageStart(p).X).ToList();
    }

    private static (double Angle, double Weight)? Skew(OcrQuad quad)
    {
        var top = quad.TopRight - quad.TopLeft;
        var bottom = quad.BottomRight - quad.BottomLeft;
        var axis = top + bottom;
        var width = (top.Length + bottom.Length) / 2;
        if (!double.IsFinite(width) || width < 4 || axis.Length < width) return null;
        // Detector corner order describes a line axis, not language reading direction.
        var angle = Math.IEEERemainder(Math.Atan2(axis.Y, axis.X) * 180 / Math.PI, 180);
        return double.IsFinite(angle) ? (angle, Math.Min(width, 400)) : null;
    }

    private static LayoutFrame CreateFrame(int width, int height, double angle, out Matrix toLayout)
    {
        toLayout = Matrix.Identity;
        toLayout.Rotate(-angle);
        var view = new MatrixTransform(toLayout).TransformBounds(new Rect(0, 0, width, height));
        var left = Math.Floor(view.Left);
        var top = Math.Floor(view.Top);
        toLayout.Translate(-left, -top);
        var toImage = toLayout;
        toImage.Invert();
        return new LayoutFrame(toImage, (int)(Math.Ceiling(view.Right) - left), (int)(Math.Ceiling(view.Bottom) - top));
    }

    private static Int32Rect BoundsInLayout(OcrQuad quad, Matrix toLayout, LayoutFrame frame)
    {
        // Transform the detector corners, not the already enlarged screen-aligned rectangle.
        var a = toLayout.Transform(quad.TopLeft);
        var b = toLayout.Transform(quad.TopRight);
        var c = toLayout.Transform(quad.BottomRight);
        var d = toLayout.Transform(quad.BottomLeft);
        var left = Math.Clamp((int)Math.Floor(Math.Min(Math.Min(a.X, b.X), Math.Min(c.X, d.X))), 0, frame.Width);
        var top = Math.Clamp((int)Math.Floor(Math.Min(Math.Min(a.Y, b.Y), Math.Min(c.Y, d.Y))), 0, frame.Height);
        var right = Math.Clamp((int)Math.Ceiling(Math.Max(Math.Max(a.X, b.X), Math.Max(c.X, d.X))), left, frame.Width);
        var bottom = Math.Clamp((int)Math.Ceiling(Math.Max(Math.Max(a.Y, b.Y), Math.Max(c.Y, d.Y))), top, frame.Height);
        return new Int32Rect(left, top, right - left, bottom - top);
    }
}
