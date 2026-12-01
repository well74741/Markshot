using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Markshot.Annotations;
using Markshot.Core;
using Markshot.UI;

static class PenCanvasSampleRegression
{
    static void Check(bool pass, string message)
    {
        if (!pass) throw new Exception(message);
        Console.WriteLine("PASS " + message);
    }

    static bool Near(Color? actual, byte r, byte g, byte b) => actual is { } color && color.A == 255 &&
        Math.Abs(color.R - r) <= 2 && Math.Abs(color.G - g) <= 2 && Math.Abs(color.B - b) <= 2;

    static RectAnnotation Block(Rect rect, Color color, double opacity = 1) =>
        new() { Rect = rect, Fill = true, Color = color, Opacity = opacity };

    public static void Run()
    {
        // Detached canvas only: no window, config, clipboard, or mouse state.
        var blue = ImageOps.Solid(160, 120, Colors.Blue);
        var clear = ImageOps.Blank(160, 120);
        var canvas = new AnnotationEditor { Source = blue, Scale = 0.25 };
        Color? At(double x, double y) => PenEyedropper.SampleCanvas(canvas, new Point(x, y), canvas.Source!);

        var shape = Block(new Rect(45, 25, 70, 55), Colors.Red);
        var pen = new PenAnnotation { Thickness = 10, Color = Colors.Lime };
        pen.Points.AddRange(new[] { new Point(55, 50), new Point(100, 50) });
        canvas.Items.Add(shape);
        canvas.Items.Add(pen);
        Check(At(75.6, 50.8) == Colors.Lime && At(75, 39) == Colors.Red && At(140, 90) == Colors.Blue,
            "pin samples stroke, shape, and base pixels at native coordinates despite zoom");
        canvas.Marquee = new Rect(28, 28, 126, 78);
        canvas.Eyedrop = (new Point(69.5, 44.5), Colors.Yellow);
        canvas.Selected = shape;
        Check(At(75, 50) == Colors.Lime && At(140, 90) == Colors.Blue, "selection UI and the picker cross do not tint the sample");

        pen.Hidden = true;
        shape.Opacity = 0.5;
        Check(Near(At(75, 50), 128, 0, 128), "hidden stroke is ignored and shape opacity blends over the pin base");
        var overFadedPin = PenEyedropper.SampleCanvas(canvas, new Point(75, 50), blue, sourceOpacity: 0.5);
        Check(Near(overFadedPin, 170, 0, 85), "pin image opacity participates in layer blending");
        shape.Opacity = 1;
        shape.AddEraseStroke(new[] { new Point(70, 40), new Point(89, 40) }, 8);
        shape.AddEraseStroke(new[] { new Point(70, 64), new Point(89, 64) }, 8, strength: 0.5);
        Check(At(79, 40) == Colors.Blue && Near(At(79, 64), 128, 0, 128), "hard and partial erase masks reveal the pixels below");

        canvas.Source = clear;
        var picture = new ImageAnnotation { Image = blue, Rect = new Rect(14, 12, 100, 86) };
        canvas.Items.Insert(0, picture);
        Check(At(24, 24) == Colors.Blue && At(95, 60) == Colors.Red && At(155, 110) == null,
            "editor samples picture layers on its transparent canvas and returns no colour for empty space");
        picture.Image = ImageOps.Solid(160, 120, Colors.Gold); // a content preview changes the picture actually drawn
        canvas.Preview = Block(new Rect(91, 54, 13, 12), Colors.Cyan);
        Check(At(24, 24) == Colors.Gold && At(95, 60) == Colors.Cyan, "current image and drawing previews appear in the sample");
        canvas.Preview = null;
        canvas.Items.Clear();
        canvas.Items.Add(Block(new Rect(30, 30, 70, 70), Color.FromArgb(128, 199, 101, 53)));
        Check(Near(At(55, 55), 199, 101, 53), "partially transparent pixels return straight rather than premultiplied RGB");

        canvas.Items.Clear();
        canvas.Source = blue;
        canvas.ShowSelectionChrome = true;
        canvas.Selection = new Rect(30, 20, 100, 80);
        canvas.SelectionPath = new EllipseGeometry(canvas.Selection);
        var translatedRect = new Rect(30, 20, 100, 80);
        var translated = ImageOps.Solid(100, 80, Colors.Gold);
        Color? CaptureAt(int x, int y) => PenEyedropper.SampleCanvas(canvas, new Point(x, y), blue, overlay: translated, overlayArea: translatedRect);
        canvas.Items.Add(Block(new Rect(70, 50, 20, 20), Colors.Lime));
        Check(CaptureAt(60, 52) == Colors.Gold && CaptureAt(80, 60) == Colors.Lime && CaptureAt(31, 21) == null && CaptureAt(20, 52) == null,
            "capture samples annotation over its translation, inside the actual selection shape only");
        var cutout = new CutoutAnnotation { Thickness = 14 };
        cutout.Points.AddRange(new[] { new Point(54, 60), new Point(94, 60) });
        canvas.Items.Add(cutout);
        Cutouts.Bake(canvas.Items, cutout);
        canvas.Items.Add(Block(new Rect(82, 55, 12, 12), Colors.Cyan));
        Check(CaptureAt(60, 60) == null && CaptureAt(77, 60) == null && CaptureAt(88, 60) == Colors.Cyan,
            "capture cutouts remove base and earlier marks but not later layers");

        canvas.ShowSelectionChrome = false;
        canvas.SourceCornerRadius = 20;
        canvas.Items.Clear();
        Check(At(1, 1) == null && At(20, 20) == Colors.Blue && At(-0.1, 20) == null && At(160, 20) == null,
            "rounded pin corners and points outside image bounds cannot be picked");
        Console.WriteLine("ALL PASS");
    }
}
