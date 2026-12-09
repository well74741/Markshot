using System;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Markshot.Annotations;
using Markshot.Core;
using Markshot.UI;

static class ShapeOverFillTest
{
    const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    public static void Run()
    {
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var picture = ImageOps.Solid(240, 160, Colors.Navy);
        var capture = new OverlayWindow(picture, new Int32Rect(-6000, -6000, 240, 160));
        try
        {
            Call(capture, "SelectRegion", new Rect(0, 0, 240, 160));
            CheckDrawing(capture, "StartAnnotation", "capture");
        }
        finally { capture.Close(); }

        var pin = new PinWindow(picture, -6000, -6000);
        try
        {
            // Exercise the pin's drawing methods without showing its owned toolbar window.
            CheckDrawing(pin, "BeginDrawingAt", "pin");
        }
        finally { pin.CloseImmediately(); }

        var editor = new ImageEditorWindow(picture);
        try
        {
            Call(editor, "EnterEditMode");
            CheckDrawing(editor, "BeginDrawingAt", "image editor");
        }
        finally { editor.CloseWithoutAsking(); }

        var hitTest = typeof(PinWindow).Assembly.GetType("Markshot.UI.AnnotationOps", true)!.GetMethod("HitDrawingAnnotation")!;
        var lower = new RectAnnotation { Rect = new Rect(50, 55, 50, 40), Thickness = 2 };
        var upper = new RectAnnotation { Rect = new Rect(20, 20, 120, 100), Thickness = 2, Fill = true };
        Annotation Hit(Point at, params Annotation[] shapes) =>
            (Annotation)hitTest.Invoke(null, new object[] { shapes, at, 3d, AnnotationTool.Rectangle });
        Check(Hit(new Point(75, 55), lower, upper) == null, "an outline behind a visible fill does not steal the drawing press");
        upper.Fill = false;
        Check(Hit(new Point(75, 55), lower, upper) == lower, "a lower outline is still reachable through an empty shape");
        upper.CornerRadius = 25;
        Check(Hit(new Point(27.32, 27.32), upper) == upper && Hit(new Point(20, 20), upper) == null,
            "the editable outline follows a rounded corner instead of its empty square corner");
        var oval = new EllipseAnnotation { Rect = upper.Rect, Thickness = 2, Fill = true };
        Check(Hit(new Point(80, 70), oval) == null && Hit(new Point(80, 20), oval) == oval,
            "a filled ellipse reserves only its contour while drawing shapes");
        Console.WriteLine("ALL PASS");
    }

    static void CheckDrawing(Window window, string begin, string label)
    {
        var canvas = (AnnotationEditor)Field(window, "Editor");
        var input = (FrameworkElement)Field(window, "InputLayer");
        var originalBounds = new Rect(24, 22, 176, 104);
        var initialCount = canvas.Items.Count; // the image editor already has its base image layer
        Call(window, "SetTool", AnnotationTool.Rectangle);
        var drawCursor = input.Cursor;
        Draw(originalBounds.TopLeft, originalBounds.BottomRight);
        var original = canvas.Items.OfType<RectAnnotation>().Single();
        original.Fill = true;

        var innerStart = new Point(80, 60);
        var innerEnd = new Point(126, 95);
        Call(window, "UpdateAnnotationHover", innerStart);
        Check(!canvas.ShowHover && input.Cursor == drawCursor && Call(window, "HitDrawingAnnotation", innerStart) == null,
            $"{label}: the newly drawn rectangle's fill keeps the draw cursor and is not selected by the drawing press");
        Check(Call(window, "HitDrawingAnnotation", new Point(24, 64)) == original,
            $"{label}: the original rectangle's outline still accepts clicks");
        Draw(innerStart, innerEnd);
        Check(canvas.Items.Count == initialCount + 2 && canvas.Items[^1] is RectAnnotation newShape && newShape.Rect == new Rect(innerStart, innerEnd) &&
            original.Rect == originalBounds && Equals(Field(window, "_tool"), AnnotationTool.Rectangle),
            $"{label}: the drag creates a second rectangle without moving the first or switching tools");

        Call(window, "SetTool", AnnotationTool.Ellipse);
        var ellipseStart = new Point(138, 60);
        var ellipseEnd = new Point(173, 92);
        Check(Call(window, "HitDrawingAnnotation", ellipseStart) == null, $"{label}: the ellipse tool can also start in the rectangle fill");
        Draw(ellipseStart, ellipseEnd);
        Check(canvas.Items.Count == initialCount + 3 && canvas.Items[^1] is EllipseAnnotation ellipse && ellipse.Rect == new Rect(ellipseStart, ellipseEnd),
            $"{label}: an ellipse can be layered over the filled rectangle");

        Call(window, "SetTool", AnnotationTool.Select);
        Check(Call(window, "HitAnnotation", new Point(52, 55)) == original, $"{label}: selection mode can still pick the original by its fill");

        void Draw(Point start, Point end)
        {
            Call(window, begin, start);
            ((CreationGesture)Field(window, "_gesture")).Move(end, false, false);
            Call(window, "CommitAnnotation");
        }
    }

    static object Call(object target, string name, params object[] args)
    {
        for (var type = target.GetType(); type != null; type = type.BaseType)
            if (type.GetMethods(Members).SingleOrDefault(m => m.Name == name && m.GetParameters().Length == args.Length) is { } method)
                return method.Invoke(target, args);
        throw new MissingMethodException(name);
    }

    static object Field(object target, string name)
    {
        for (var type = target.GetType(); type != null; type = type.BaseType)
            if (type.GetField(name, Members) is { } field) return field.GetValue(target);
        throw new MissingFieldException(name);
    }

    static void Check(bool ok, string text)
    {
        if (!ok) throw new InvalidOperationException(text);
        Console.WriteLine("PASS " + text);
    }
}
