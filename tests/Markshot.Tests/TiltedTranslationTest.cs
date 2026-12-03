using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Markshot.Services;

static class TiltedTranslationTest
{
    const int Width = 370;
    const int Height = 260;
    const string First = "First source line";
    const string Second = "Second source line";
    const string Untouched = "Untouched label";

    public static void Run()
    {
        CheckTilt(20);
        CheckTilt(-20);
        Console.WriteLine("ALL PASS");
    }

    // Explicit smoke test for a build with the local OCR models installed. CI's test build does not bundle them.
    public static void RunLocalOcr()
    {
        const int width = 430, height = 220, angle = 18;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
            dc.PushTransform(new TranslateTransform(52, 32));
            dc.PushTransform(new RotateTransform(angle));
            dc.DrawText(new FormattedText("Project overview", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 32, Brushes.Navy, 1), new Point(0, 0));
            dc.DrawText(new FormattedText("The next update is ready.", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 22, Brushes.Black, 1), new Point(0, 52));
            dc.Pop();
            dc.Pop();
        }

        var image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        var blocks = OcrService.RecognizeBlocksAsync(image, "en").GetAwaiter().GetResult();
        var title = blocks.FirstOrDefault(block => block.Text.Contains("Project", StringComparison.OrdinalIgnoreCase));
        var quad = title?.Quad;
        var detected = quad is { } corners
            ? Math.Atan2(corners.TopRight.Y - corners.TopLeft.Y, corners.TopRight.X - corners.TopLeft.X) * 180 / Math.PI
            : double.NaN;
        Check(Math.Abs(detected - angle) <= 4, $"local OCR retains the tilted line's geometry (detected {detected:0.0}°)");

        // Use fixed example translations so the comparison never calls a translation service.
        var paragraphs = ImmersiveTranslator.Analyze(image, blocks);
        var translations = paragraphs.Select(p => p.Text.Contains("Project", StringComparison.OrdinalIgnoreCase) ? "项目概览" : "下次更新已准备就绪。").ToArray();
        var translated = (BitmapSource)Invoke("Render", image, Invoke("ReadPixels", image), paragraphs, translations);
        var pair = new DrawingVisual();
        using (var dc = pair.RenderOpen())
        {
            dc.DrawRectangle(Brushes.WhiteSmoke, null, new Rect(0, 0, width * 2 + 16, height + 36));
            dc.DrawImage(image, new Rect(0, 36, width, height));
            dc.DrawImage(translated, new Rect(width + 16, 36, width, height));
            dc.DrawText(new FormattedText("原文", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Microsoft YaHei UI"), 16, Brushes.DimGray, 1), new Point(14, 7));
            dc.DrawText(new FormattedText("原位译文示意", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Microsoft YaHei UI"), 16, Brushes.DimGray, 1), new Point(width + 30, 7));
        }
        var comparison = new RenderTargetBitmap(width * 2 + 16, height + 36, 96, 96, PixelFormats.Pbgra32);
        comparison.Render(pair);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(comparison));
        using var file = File.Create("tilted-translation-comparison.png");
        png.Save(file);
        Console.WriteLine("ALL PASS");
    }

    static void CheckTilt(int degrees)
    {
        var upper = new Rect(0, 0, 220, 20);
        var lower = new Rect(0, 25, 214, 20);
        var horizontal = new Int32Rect(195, 215, 110, 22);
        var radians = degrees * Math.PI / 180;
        var cos = Math.Cos(radians);
        var sin = Math.Sin(radians);
        var toImage = new Matrix(cos, sin, -sin, cos, 70, degrees > 0 ? 60 : 145);
        var toLocal = toImage;
        toLocal.Invert();

        // Inside the first line's axis-aligned bounds, but safely outside its tilted strip.
        var corner = toImage.Transform(new Point(degrees > 0 ? 178 : 28, -32));
        var marker = new Int32Rect((int)corner.X - 4, (int)corner.Y - 4, 9, 9);
        var sourceInk = new SolidColorBrush(Color.FromRgb(165, 28, 28));
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, Width, Height));
            dc.PushTransform(new MatrixTransform(toImage));
            DrawSourceLine(dc, upper, sourceInk);
            DrawSourceLine(dc, lower, sourceInk);
            dc.Pop();
            dc.DrawRectangle(Brushes.DodgerBlue, null, ToRect(marker));
            DrawSourceLine(dc, ToRect(horizontal), Brushes.DarkGreen);
        }
        var source = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
        source.Render(visual);

        // Feed OCR in reverse line order and include a block without a quad.
        var paragraphs = ImmersiveTranslator.Analyze(source, new[]
        {
            Block(Second, lower, toImage), new OcrTextBlock(Untouched, horizontal), Block(First, upper, toImage)
        });
        var tilted = paragraphs.SingleOrDefault(p => p.Text == First + " " + Second);
        var label = $"{degrees:+0;-0}°";
        Check(paragraphs.Count == 2 && tilted != null &&
            tilted.Lines.Select(l => l.Text).SequenceEqual(new[] { First, Second }) &&
            paragraphs.Any(p => p.Text == Untouched && p.Lines.Count == 1),
            $"{label}: two tilted lines group in reading order without the horizontal label");

        // A shorter single line exposes both original lines' right-hand ends for erase checks.
        var translations = paragraphs.Select(p => p == tilted ? "HHHHHHHH" : null).ToArray();
        var rendered = (BitmapSource)Invoke("Render", source, Invoke("ReadPixels", source), paragraphs, translations);
        Check(rendered.PixelWidth == Width && rendered.PixelHeight == Height, $"{label}: image dimensions are preserved");
        var before = CopyPixels(source);
        var after = CopyPixels(rendered);
        var sourceEnds = new int[2];
        var clearedEnds = new int[2];
        var replacement = new List<Point>();
        var newInk = 0;
        for (var y = 0; y < Height; y++)
        for (var x = 0; x < Width; x++)
        {
            var i = (y * Width + x) * 4;
            var wasRed = IsRed(before, i);
            var point = new Point(x + 0.5, y + 0.5);
            if (wasRed)
            {
                var local = toLocal.Transform(point);
                var line = upper.Contains(local) ? 0 : lower.Contains(local) ? 1 : -1;
                if (line >= 0 && local.X >= 145)
                {
                    sourceEnds[line]++;
                    if (after[i] >= 248 && after[i + 1] >= 248 && after[i + 2] >= 248)
                        clearedEnds[line]++;
                }
            }
            if (IsRed(after, i))
            {
                replacement.Add(point);
                if (!wasRed) newInk++;
            }
        }
        Check(Enumerable.Range(0, 2).All(i => sourceEnds[i] > 100 && clearedEnds[i] >= sourceEnds[i] * 0.98),
            $"{label}: source ink in both original lines is covered with background");
        Check(newInk > 100 && replacement.Max(p => p.X) - replacement.Min(p => p.X) > 55,
            $"{label}: the replacement contains a substantial line of newly rendered matching-color ink");

        // Fit all rendered ink in screenshot coordinates; identical glyphs make the fit insensitive to font metrics.
        var center = new Point(replacement.Average(p => p.X), replacement.Average(p => p.Y));
        var slope = replacement.Sum(p => (p.X - center.X) * (p.Y - center.Y)) /
                    replacement.Sum(p => (p.X - center.X) * (p.X - center.X));
        var localCenter = toLocal.Transform(center);
        Check(Math.Abs(slope - Math.Tan(radians)) < 0.10 && localCenter.Y >= -5 && localCenter.Y <= 25,
            $"{label}: replacement follows the source baseline in place (observed slope {slope:F2})");
        Check(Unchanged(before, after, marker) && Unchanged(before, after, horizontal),
            $"{label}: marker outside the tilted strip and untranslated horizontal ink are unchanged");
    }

    static OcrTextBlock Block(string text, Rect local, Matrix toImage)
    {
        var quad = new OcrQuad(toImage.Transform(local.TopLeft), toImage.Transform(local.TopRight),
            toImage.Transform(local.BottomRight), toImage.Transform(local.BottomLeft));
        var corners = new[] { quad.TopLeft, quad.TopRight, quad.BottomRight, quad.BottomLeft };
        var left = (int)Math.Floor(corners.Min(p => p.X));
        var top = (int)Math.Floor(corners.Min(p => p.Y));
        var right = (int)Math.Ceiling(corners.Max(p => p.X));
        var bottom = (int)Math.Ceiling(corners.Max(p => p.Y));
        return new OcrTextBlock(text, new Int32Rect(left, top, right - left, bottom - top)) { Quad = quad };
    }

    // Integer local rectangles avoid depending on a particular font for the source measurements.
    static void DrawSourceLine(DrawingContext dc, Rect box, Brush ink)
    {
        for (var x = box.X + 4; x + 10 < box.Right; x += 13)
        {
            dc.DrawRectangle(ink, null, new Rect(x, box.Y + 4, 3, 12));
            dc.DrawRectangle(ink, null, new Rect(x + 6, box.Y + 4, 3, 12));
            dc.DrawRectangle(ink, null, new Rect(x + 3, box.Y + 9, 3, 2));
        }
    }

    static object Invoke(string name, params object[] args) =>
        typeof(ImmersiveTranslator).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, args);

    static Rect ToRect(Int32Rect r) => new(r.X, r.Y, r.Width, r.Height);

    static byte[] CopyPixels(BitmapSource source)
    {
        var pixels = new byte[Width * Height * 4];
        new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, Width * 4, 0);
        return pixels;
    }

    static bool IsRed(byte[] pixels, int i) => pixels[i + 2] > pixels[i] + 45 && pixels[i + 2] > pixels[i + 1] + 45;

    static bool Unchanged(byte[] before, byte[] after, Int32Rect area)
    {
        for (var y = area.Y; y < area.Y + area.Height; y++)
        {
            var i = (y * Width + area.X) * 4;
            if (!before.AsSpan(i, area.Width * 4).SequenceEqual(after.AsSpan(i, area.Width * 4))) return false;
        }
        return true;
    }

    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine("PASS " + message);
    }
}
