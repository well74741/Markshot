using System;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Markshot.Annotations;
using Markshot.UI;

static class TextFrameRegression
{
    static object Call(InlineTextEditor editor, string name, params object[] args) =>
        typeof(InlineTextEditor).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, args);

    static void Check(bool pass, string message)
    {
        if (!pass) throw new Exception(message);
        Console.WriteLine("PASS " + message);
    }

    public static void Run()
    {
        // Detached controls: no HWND, mouse capture, simulated desktop input, or clipboard.
        foreach (var unit in new[] { 0.5, 1.0, 1.25, 2.0 })
        {
            var canvas = new AnnotationEditor { Scale = unit };
            var box = new TextBox();
            var editor = new InlineTextEditor(box, canvas);
            var text = new TextAnnotation { Position = new Point(163, 93), FontSize = 30 };
            canvas.Items.Add(text);
            editor.Begin(text, isNew: true);
            box.Text = "Inline editing\r\nkeeps this text";

            var start = text.Position;
            var bounds = text.Bounds;
            var frame = AnnotationEditor.SelectionFrame(bounds, unit);
            var press = new Point(frame.Left + 7 * unit, frame.Top);
            var move = AnnotationEditor.HitEditFrame(text, press, unit);
            Check(move.Inside && !move.IsHandle && !move.Rotate, $"outline next to an editing handle moves at {unit} px/DIP");
            Check(editor.FrameCursorAt(press) == System.Windows.Input.Cursors.SizeAll, "cursor uses the same units as the text frame");
            Point CapturedPointer(Point pixel) => (Point)Call(editor, "PixelFromDip", new Point(pixel.X / unit, pixel.Y / unit));
            void Drag(Point pixel) => Call(editor, "UpdateFrameDrag", CapturedPointer(pixel), false);

            // The initial press comes from the host in image pixels; captured moves come in DIPs.
            Call(editor, "PrepareFrameDrag", text, press, move);
            Drag(press + new Vector(2.5 * unit, 0));
            Check(text.Position == start, "less than 3 DIPs does not move the text");
            var delta = new Vector(12 * unit, 5 * unit);
            Drag(press + delta);
            Check((text.Position - (start + delta)).Length < 0.001 && text.FontSize == 30 &&
                text.Text == "Inline editing\nkeeps this text" && editor.Target == text,
                $"captured drag follows the pointer without changing typed text or size at {unit} px/DIP");

            // A real resize handle still works; a neighbouring section of the outline does not resize.
            frame = AnnotationEditor.SelectionFrame(text.Bounds, unit);
            press = new Point(frame.Right, frame.Top + frame.Height / 2);
            var resize = AnnotationEditor.HitEditFrame(text, press, unit);
            Check(resize.Handle == 3, "the visible right handle is a resize target");
            Call(editor, "PrepareFrameDrag", text, press, resize);
            Drag(press + new Vector(text.Bounds.Width / 4, 0));
            Check(Math.Abs(text.FontSize - 37.5) < 0.001 && text.Text == "Inline editing\nkeeps this text",
                "right handle grows the text proportionally, without a zoom-dependent jump");

            bounds = text.Bounds;
            frame = AnnotationEditor.SelectionFrame(bounds, unit);
            var center = new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
            var outline = new Point(frame.Left + 7 * unit, frame.Top);
            var grip = AnnotationEditor.RotateGripCenters(frame, unit)[0];
            var ghostGrip = frame.TopLeft + new Vector(-17 * unit, 2 * unit);
            text.Rotation = 27;
            Point Turn(Point point) => AnnotationEditor.RotatePoint(point, center, text.Rotation);
            Check(!AnnotationEditor.HitEditFrame(text, center, unit).Any, "the body remains available to the caret while editing");
            Check(AnnotationEditor.HitEditFrame(text, Turn(grip), unit).Rotate, "the drawn rotated grip is usable while editing");
            editor.Commit();
            Check(canvas.Items.Contains(text) && !editor.IsActive && AnnotationEditor.HitFrame(text, center, unit).Inside,
                "committing keeps the text and lets its body move");
            var committedMove = AnnotationEditor.HitFrame(text, Turn(outline), unit);
            Check(committedMove.Inside && !committedMove.IsHandle && !committedMove.Rotate &&
                AnnotationEditor.HitFrame(text, Turn(frame.TopRight), unit).Handle == 2 &&
                AnnotationEditor.HitFrame(text, Turn(grip), unit).Rotate &&
                !AnnotationEditor.HitFrame(text, Turn(ghostGrip), unit).Any,
                "committed rotated text separates outline, visible resize square and rotate grip");
        }

        Console.WriteLine("ALL PASS");
    }
}
