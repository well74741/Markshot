using System;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using Markshot.Annotations;
using Markshot.Core;
using Markshot.UI;

static class OffCanvasDrawRegression
{
    const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
    static void Check(bool pass, string message)
    {
        if (!pass) throw new Exception(message);
        Console.WriteLine("PASS " + message);
    }
    static object Call(object o, string name, params object[] args)
    {
        for (var t = o.GetType(); t != null; t = t.BaseType)
            if (t.GetMethods(Any).SingleOrDefault(m => m.Name == name && m.GetParameters().Length == args.Length) is { } method)
                return method.Invoke(o, args);
        throw new MissingMethodException(name);
    }
    static T Field<T>(object o, string name)
    {
        for (var t = o.GetType(); t != null; t = t.BaseType)
            if (t.GetField(name, Any) is { } field) return (T)field.GetValue(o);
        throw new MissingFieldException(name);
    }

    public static void Run()
    {
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var editor = new ImageEditorWindow(ImageOps.Solid(160, 100, Colors.Navy));
        try
        {
            Call(editor, "EnterEditMode");
            var canvas = Field<AnnotationEditor>(editor, "Editor");
            bool MarginReady() => (bool)editor.GetType().GetProperty("CanDrawFromCanvasMargin", Any)!.GetValue(editor);
            void Draw(AnnotationTool tool, Point start, Point end)
            {
                Call(editor, "SetTool", tool);
                Check(MarginReady(), $"the editor margin forwards presses for {tool}");
                Call(editor, "BeginDrawingAt", start);
                var gesture = Field<CreationGesture>(editor, "_gesture");
                Check(gesture.LastPointer == start && ReferenceEquals(canvas.Preview, gesture.Target),
                    "the normal drawing preview retains the original press outside the canvas");
                gesture.Move(end, false, false);
                Call(editor, "CommitAnnotation");
            }

            Call(editor, "SetTool", AnnotationTool.Select);
            Check(!MarginReady(), "selection mode retains its own input rather than drawing from the margin");
            Draw(AnnotationTool.Pen, new Point(-24, 38), new Point(65, 38));
            var pen = canvas.Items.OfType<PenAnnotation>().Single();
            Check(pen.Points[0].X == -24 && pen.Points[^1].X == 65 &&
                PenEyedropper.SampleCanvas(canvas, new Point(12, 38), canvas.Source!) == pen.Color,
                "a pen stroke can start to the left and paint continuous pixels after entering the canvas");

            Draw(AnnotationTool.Rectangle, new Point(182, -17), new Point(125, 27));
            var shape = canvas.Items.OfType<RectAnnotation>().Single();
            Check(shape.Rect == new Rect(125, -17, 57, 44), "the shape retains its external origin while extending into the canvas");
            var saved = editor.Composite;
            Check(saved.PixelWidth == 160 && saved.PixelHeight == 100 &&
                  PenEyedropper.Sample(saved, new Point(159, 26)) is { } shapePixel && shapePixel != Colors.Navy,
                "the visible portion of the shape exports inside the unchanged canvas dimensions");
            Call(editor, "Undo");
            Check(!canvas.Items.OfType<RectAnnotation>().Any() && canvas.Items.OfType<PenAnnotation>().Count() == 1,
                "drawing across the boundary is one ordinary undo step");

            Call(editor, "SetTool", AnnotationTool.Eraser);
            Check(MarginReady(), "the eraser can also start in the margin");
            Call(editor, "BeginDrawingAt", new Point(-18, 38));
            Field<CreationGesture>(editor, "_gesture").Move(new Point(36, 38), false, false);
            Check(canvas.LiveEraser?[0].X == -18 && canvas.LiveEraser?[^1].X == 36 && (bool)Call(editor, "CancelGesture"),
                "the live eraser crosses the canvas edge and keeps normal cancellation behavior");
        }
        finally { editor.CloseWithoutAsking(); }
        Console.WriteLine("ALL PASS");
    }
}
