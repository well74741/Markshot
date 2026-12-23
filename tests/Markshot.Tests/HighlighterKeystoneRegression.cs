using System;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Markshot.Annotations;
using Markshot.Core;
using Markshot.UI;

static class HighlighterKeystoneRegression
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    public static void Run()
    {
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var a = Highlighter(20, 50, 160, 50, Colors.Red);
        var b = Highlighter(20, 50, 160, 50, Colors.Red);
        var single = Render(dc => AnnotationEditor.DrawItem(dc, a));
        var overlap = Render(dc => AnnotationEditor.DrawLayers(dc, new[] { a, b }));
        var singleAlpha = At(single, 90, 50).A;
        var overlapAlpha = At(overlap, 90, 50).A;
        Check(singleAlpha is >= 124 and <= 130, $"default highlighter is 50% ({singleAlpha})");
        Check(overlapAlpha == singleAlpha, $"overlapping highlighters do not darken ({singleAlpha} vs {overlapAlpha})");
        var white = new RectAnnotation { Rect = new Rect(0, 0, 200, 100), Fill = true, Color = Colors.White };
        var overWhite = Render(dc => { AnnotationEditor.DrawItem(dc, white); AnnotationEditor.DrawLayers(dc, new[] { a, b }); });
        Check(At(overWhite, 90, 50).R is >= 252 and <= 255 && At(overWhite, 90, 50).G is >= 125 and <= 130,
            "highlight blend over white is light, not darkened by overlap");

        var editor = new ImageEditorWindow(ImageOps.Solid(200, 140, Colors.White));
        try
        {
            var bar = Field<AnnotationToolbar>(editor, "Toolbar");
            bar.SetTool(AnnotationTool.Pen);
            var widthSlider = (System.Windows.Controls.Slider)bar.FindName("WidthSlider");
            Check(Math.Abs(widthSlider.Maximum - 100) < 0.01, "pen width slider goes up to 100");
            widthSlider.Value = 100;
            Check(Math.Abs(bar.Thickness - 100) < 0.01, "pen width can be set to 100");
            bar.SetTool(AnnotationTool.Highlighter);
            Check(Math.Abs(((System.Windows.Controls.Slider)bar.FindName("WidthSlider")).Maximum - 100) < 0.01,
                "highlighter width slider goes up to 100");
            bar.SetTool(AnnotationTool.Rectangle);
            Check(Math.Abs(((System.Windows.Controls.Slider)bar.FindName("WidthSlider")).Maximum - 16) < 0.01,
                "other tools keep their own width limit");
            Call(editor, "SetTool", AnnotationTool.Pen);
            var thicknessField = typeof(PinWindow).GetField("_thickness", BindingFlags.Instance | BindingFlags.NonPublic)!;
            thicknessField.SetValue(editor, 99.0);
            typeof(PinWindow).GetMethod("AdjustActiveToolByWheel", Any)!.Invoke(editor, new object[] { 120 });
            Check(Math.Abs((double)thicknessField.GetValue(editor)! - 100) < 0.001, "pen wheel stops at 100");
            var ops = typeof(PinWindow).Assembly.GetType("Markshot.UI.AnnotationOps")!;
            var thickPen = new PenAnnotation { Thickness = 99, Color = Colors.Red };
            var wheeled = (double?)ops.GetMethod("WheelSize")!.Invoke(null, new object[] { thickPen, 120, ImageOps.Solid(10, 10, Colors.White) });
            Check(thickPen.Thickness == 100 && wheeled == 100, "selected pen wheel stops at 100");

            var canvas = Field<AnnotationEditor>(editor, "Editor");
            var stroke = Highlighter(20, 80, 180, 80, Colors.Red);
            var other = Highlighter(20, 30, 180, 30, Colors.Blue);
            canvas.Items.AddRange(new Annotation[] { stroke, other });
            var before = At(editor.Composite, 100, 80).G;
            Call(editor, "SetTool", AnnotationTool.Highlighter);
            ((System.Windows.Controls.Slider)bar.FindName("OpacitySlider")).Value = 25;
            Check(Math.Abs(stroke.HighlighterOpacity - 0.25) < 0.001 && Math.Abs(other.HighlighterOpacity - 0.25) < 0.001,
                "changing highlighter opacity updates every highlighter stroke");
            Check(At(editor.Composite, 100, 80).G > before + 40, "the rendered strokes become more transparent together");
            editor.UndoStep();
            stroke = canvas.Items.OfType<PenAnnotation>().First(p => p.Color == Colors.Red);
            other = canvas.Items.OfType<PenAnnotation>().First(p => p.Color == Colors.Blue);
            Check(Math.Abs(stroke.HighlighterOpacity - 0.5) < 0.001 && Math.Abs(other.HighlighterOpacity - 0.5) < 0.001,
                "one undo restores all highlighter opacities");

            // Ctrl+wheel on a selected highlighter updates every highlighter stroke too.
            editor.SelectElements(new[] { stroke });
            var wheel = typeof(PinWindow).GetMethod("AdjustSelectedByWheel", Any)!;
            wheel.Invoke(editor, new object[] { 120, true });
            Check(Math.Abs(stroke.HighlighterOpacity - 0.55) < 0.001 && Math.Abs(other.HighlighterOpacity - 0.55) < 0.001,
                "Ctrl+wheel on a selected highlighter updates every highlighter stroke");
            editor.UndoStep();
            stroke = canvas.Items.OfType<PenAnnotation>().First(p => p.Color == Colors.Red);
            other = canvas.Items.OfType<PenAnnotation>().First(p => p.Color == Colors.Blue);
            Check(Math.Abs(stroke.HighlighterOpacity - 0.5) < 0.001 && Math.Abs(other.HighlighterOpacity - 0.5) < 0.001,
                "undo after Ctrl+wheel restores all highlighter opacities");

            // Keystone on an edited stroke keeps its eraser gap.
            var bind = typeof(PinWindow).Assembly.GetType("Markshot.UI.AnnotationOps")!
                .GetMethod("BindEraser", BindingFlags.Static | BindingFlags.Public)!;
            Check((bool)bind.Invoke(null, new object[] { new Annotation[] { stroke }, new[] { new Point(100, 60), new Point(100, 100) }, 14d, 1d, 0d })!,
                "eraser binds to the highlighter stroke");
            var erased = editor.Composite;
            Check(At(erased, 100, 80).G > 220 && At(erased, 70, 80).G < 180, "erased gap shows the white background before keystone");
            editor.SelectElements(new[] { stroke });
            Call(editor, "StartSession", EditorOverlayMode.Keystone);
            var overlay = Field<EditorOverlay>(editor, "_overlay");
            Check(overlay != null, "keystone session opens for the selected highlighter");
            overlay.Quad[0] = new Point(0, 0);
            overlay.Quad[1] = new Point(200, 0);
            overlay.Quad[2] = new Point(200, 140);
            overlay.Quad[3] = new Point(0, 140);
            Call(editor, "ApplySession");
            var after = editor.Composite;
            Check(after.PixelWidth == 200 && after.PixelHeight == 140, "keystone result keeps the canvas");
            var (pixels, width, _) = ImageOps.ReadPixels(after);
            var red = Enumerable.Range(0, width * 140).Count(i => pixels[i * 4 + 2] > pixels[i * 4] + 30 && pixels[i * 4 + 3] > 20);
            Check(red > 0 && At(after, 100, 80).G > 220 && At(after, 70, 80).G < 180, $"keystone keeps highlighter ink and its erased gap ({red})");

            // A picture element whose own eraser/cutout mask has a gap keeps that gap through
            // keystone and rectangular crop too (the pixels, not just the live render, carry it).
            var masked = new ImageEditorWindow(ImageOps.Solid(200, 140, Colors.Red));
            try
            {
                var maskedCanvas = Field<AnnotationEditor>(masked, "Editor");
                var picture = maskedCanvas.Items.OfType<ImageAnnotation>().Single();
                picture.AddEraseStroke(new[] { new Point(100, 30), new Point(100, 110) }, 20, 1, 0);
                Check(At(masked.Composite, 100, 70).A == 0 && At(masked.Composite, 60, 70).A > 200,
                    "picture eraser mask cuts a see-through gap before keystone");
                masked.SelectElements(new[] { picture });
                Call(masked, "StartSession", EditorOverlayMode.Keystone);
                var maskedOverlay = Field<EditorOverlay>(masked, "_overlay");
                maskedOverlay.Quad[0] = new Point(0, 0);
                maskedOverlay.Quad[1] = new Point(200, 0);
                maskedOverlay.Quad[2] = new Point(200, 140);
                maskedOverlay.Quad[3] = new Point(0, 140);
                Call(masked, "ApplySession");
                var kept = masked.Composite;
                Check(At(kept, 100, 70).A == 0 && At(kept, 60, 70).A > 200,
                    "keystone keeps a picture element's erased gap instead of revealing the original ink");

                var cropped = new ImageEditorWindow(ImageOps.Solid(200, 140, Colors.Red));
                try
                {
                    var cropCanvas = Field<AnnotationEditor>(cropped, "Editor");
                    var cropPicture = cropCanvas.Items.OfType<ImageAnnotation>().Single();
                    cropPicture.AddEraseStroke(new[] { new Point(100, 30), new Point(100, 110) }, 20, 1, 0);
                    cropped.SelectElements(new[] { cropPicture });
                    Call(cropped, "StartSession", EditorOverlayMode.Crop);
                    Field<EditorOverlay>(cropped, "_overlay").Crop = new Rect(0, 0, 200, 140);
                    Call(cropped, "ApplySession");
                    Check(At(cropped.Composite, 100, 70).A == 0 && At(cropped.Composite, 60, 70).A > 200,
                        "straight rectangular crop keeps a picture element's erased gap");
                }
                finally { cropped.CloseWithoutAsking(); }
            }
            finally { masked.CloseWithoutAsking(); }
        }
        finally { editor.CloseWithoutAsking(); }

        Console.WriteLine("ALL PASS");
    }

    static PenAnnotation Highlighter(double x1, double y1, double x2, double y2, Color color)
    {
        var pen = new PenAnnotation { Highlight = true, Color = color, Thickness = 8, HighlighterOpacity = 0.5 };
        pen.Points.Add(new Point(x1, y1));
        pen.Points.Add(new Point(x2, y2));
        return pen;
    }

    static BitmapSource Render(Action<DrawingContext> draw)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) draw(dc);
        var bitmap = new RenderTargetBitmap(200, 100, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return bitmap;
    }

    static Color At(BitmapSource image, int x, int y)
    {
        var bytes = new byte[4];
        new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0).CopyPixels(new Int32Rect(x, y, 1, 1), bytes, 4, 0);
        return Color.FromArgb(bytes[3], bytes[2], bytes[1], bytes[0]);
    }

    static object Call(object target, string name, params object[] args)
    {
        for (var type = target.GetType(); type != null; type = type.BaseType)
            if (type.GetMethods(Any).SingleOrDefault(m => m.Name == name && m.GetParameters().Length == args.Length) is { } method)
                return method.Invoke(target, args);
        throw new MissingMethodException(name);
    }

    static T Field<T>(object target, string name)
    {
        for (var type = target.GetType(); type != null; type = type.BaseType)
            if (type.GetField(name, Any) is { } field) return (T)field.GetValue(target);
        throw new MissingFieldException(name);
    }

    static void Check(bool ok, string text)
    {
        if (!ok) throw new InvalidOperationException(text);
        Console.WriteLine("PASS " + text);
    }
}
