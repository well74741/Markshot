using System;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Markshot.Annotations;
using Markshot.UI;

static class GroupFrameRegression
{
    const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
    static int _fail;
    static void Check(bool ok, string label) { Console.WriteLine((ok ? "PASS " : "FAIL ") + label); if (!ok) _fail++; }
    static Point Center(Rect r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);
    static bool Near(Point a, Point b) => (a - b).Length < 0.01;
    static T Get<T>(object o, string name)
    {
        for (var t = o.GetType(); t != null; t = t.BaseType)
            if (t.GetField(name, Any) is { } f) return (T)f.GetValue(o);
        throw new MissingFieldException(name);
    }
    static object Call(object o, string name, params object[] args)
    {
        for (var t = o.GetType(); t != null; t = t.BaseType)
            if (t.GetMethods(Any).SingleOrDefault(m => m.Name == name && m.GetParameters().Length == args.Length) is { } m)
                return m.Invoke(o, args);
        throw new MissingMethodException(name);
    }

    public static void Run()
    {
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var bitmap = BitmapSource.Create(640, 420, 96, 96, PixelFormats.Bgra32, null, new byte[640 * 420 * 4], 640 * 4);
        var editor = new ImageEditorWindow(bitmap) { ShowActivated = false };
        var snap = Markshot.App.Config.EditorSnap;
        try
        {
            Markshot.App.Config.EditorSnap = false; // test the drag's axis, not the snapping policy
            var canvas = Get<AnnotationEditor>(editor, "Editor");
            var history = Get<AnnotationHistory>(editor, "_history");
            var shape = new RectAnnotation { Rect = new Rect(80, 80, 40, 30), Rotation = 20, Fill = true };
            var text = new TextAnnotation { Text = "仍可编辑", Position = new Point(210, 100), FontSize = 24 };
            var ink = new PenAnnotation();
            ink.Points.Add(new Point(155, 164)); ink.Points.Add(new Point(180, 171));
            shape.AddEraseStroke(new[] { new Point(90, 90), new Point(94, 92) }, 4);
            canvas.Items.AddRange(new Annotation[] { shape, text, ink });
            editor.SelectElements(new Annotation[] { shape, text, ink });
            history.Clear();
            FrameHit FrameHitAt(Point p) => (FrameHit)Call(editor, "GroupFrameAt", p);
            Rect Bounds() => (Rect)Call(editor, "GroupBounds");
            void Begin(Point p, bool copy = false) => Call(editor, "BeginGroupAdjustment", p, FrameHitAt(p), copy, false);
            void Drag(Point p, ModifierKeys keys = ModifierKeys.None) => Call(editor, "UpdateGroupGesture", p, keys);
            void End(Point p) => Call(editor, "EndSelectDrag", p);

            var original = Bounds();
            Check(canvas.Group?.Count == 3 && editor.SelectedElements.All(item => original.Contains(AnnotationEditor.RotatedBounds(item))),
                "multi-selection uses the union of all members, including an already-rotated shape");
            var gap = new Point(155, 109);
            Check(FrameHitAt(gap).Inside && !editor.SelectedElements.Any(a => AnnotationEditor.RotatedBounds(a).Contains(gap)),
                "the combined box can be moved by dragging the gap between elements");
            Begin(gap);
            Drag(gap + new Vector(16, 5), ModifierKeys.Shift);
            End(gap + new Vector(16, 5));
            Check(Near(Bounds().Location, original.Location + new Vector(16, 0)) && history.CanUndo,
                "drag from a gap moves the entire selection; Shift keeps the dominant axis");

            var beforeResize = Bounds();
            var realHandleFrame = AnnotationEditor.SelectionFrame(beforeResize, canvas.Scale);
            var start = realHandleFrame.BottomRight;
            var end = start + (beforeResize.BottomRight - beforeResize.TopLeft) * 0.5;
            Check(FrameHitAt(start).Handle == 4, "common bottom-right handle is hit-testable");
            Begin(start);
            Drag(start + (end - start) * 0.24);
            Drag(end);
            End(end);
            var scaled = editor.SelectedElements.OfType<RectAnnotation>().Single();
            var scaledText = editor.SelectedElements.OfType<TextAnnotation>().Single();
            Check(Math.Abs(scaled.Rect.Width - 60) < 0.01 && Math.Abs(scaled.Rect.Height - 45) < 0.01 &&
                Math.Abs(scaledText.FontSize - 36) < 0.01 && scaledText.Text == text.Text && scaled.EraseMasks?.Count == 1,
                "repeated resize previews scale proportionally from the original, retaining text and erase data");

            var beforeRotate = Bounds();
            var pivot = Center(beforeRotate);
            var rotationGrip = AnnotationEditor.RotateGripCenters(AnnotationEditor.SelectionFrame(beforeRotate, canvas.Scale), canvas.Scale)[0];
            var turnedPointer = AnnotationEditor.RotatePoint(rotationGrip, pivot, 88);
            Check(FrameHitAt(rotationGrip).Rotate, "the common rotation grip is hit-testable");
            Begin(rotationGrip);
            Drag(turnedPointer, ModifierKeys.Shift);
            Check(canvas.TurningGroupFrame is { Angle: 90 } && editor.SelectedElements.OfType<RectAnnotation>().Single().Rotation == 110,
                "rotation remains live on the group box and Shift snaps it to 15-degree steps");
            Check((bool)Call(editor, "EditorKey", Key.Escape, false) && canvas.TurningGroupFrame == null &&
                editor.SelectedElements.OfType<RectAnnotation>().Single().Rotation == 20,
                "Escape cancels a group adjustment and restores selection and geometry");

            Begin(rotationGrip, copy: true);
            Drag(turnedPointer, ModifierKeys.Shift);
            var rotationRelease = turnedPointer;
            End(rotationRelease);
            var originals = canvas.Items.OfType<RectAnnotation>().ToArray();
            Check(originals.Length == 2 && originals[0].Rotation == 20 && originals[1].Rotation == 110 &&
                Near(Center(originals[1].Bounds), AnnotationEditor.RotatePoint(Center(originals[0].Bounds), pivot, 90)),
                "Alt-drag of the group rotation grip transforms only the duplicated group around its shared center");
            var picked = editor.SelectedElements.ToArray();
            Check((bool)Call(editor, "CopySelectionOrCanvas"), "group Copy accepts text, shapes and freehand ink together");
            Call(editor, "PasteAnnotation");
            var pasted = editor.SelectedElements.ToArray();
            Check(pasted.Length == 3 && pasted.OfType<PenAnnotation>().Count() == 1 && pasted.OfType<TextAnnotation>().Single().Text == text.Text &&
                picked.Zip(pasted).All(pair => pair.First.GetType() == pair.Second.GetType() && pair.First.Rotation == pair.Second.Rotation) &&
                (pasted[1].Bounds.Location - pasted[0].Bounds.Location - (picked[1].Bounds.Location - picked[0].Bounds.Location)).Length < 0.01,
                "pasting the transformed group keeps editable elements, rotation and relative positions");

            var clipboard = typeof(ImageEditorWindow).Assembly.GetType("Markshot.UI.AnnotationClipboard")!;
            var onSmallerCanvas = (System.Collections.Generic.List<Annotation>)clipboard.GetMethod("PasteGroup")!
                .Invoke(null, new object[] { new Rect(0, 0, 90, 80) });
            Check(onSmallerCanvas.Count == 3 && (onSmallerCanvas[2].Bounds.Location - onSmallerCanvas[0].Bounds.Location -
                (picked[2].Bounds.Location - picked[0].Bounds.Location)).Length < 0.01,
                "recentered paste into a smaller canvas translates every group member by the same amount");
        }
        finally { Markshot.App.Config.EditorSnap = snap; editor.CloseWithoutAsking(); }
        Console.WriteLine(_fail == 0 ? "ALL PASS" : $"{_fail} FAILED");
    }
}
