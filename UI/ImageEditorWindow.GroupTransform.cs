using Markshot.Annotations;

namespace Markshot.UI;

public sealed partial class ImageEditorWindow
{
    private FrameHit _groupAdjustment = FrameHit.None;
    private (int Layer, Annotation Original)[]? _groupTransformSources;

    private void BeginGroupAdjustment(Point point, FrameHit hit, bool copy, bool captureMouse = true)
    {
        BeginGroupMove(point, copy, captureMouse: false);
        _groupAdjustment = hit;
        if (captureMouse)
        {
            SetGroupFrameCursor(hit);
            _stage.CaptureMouse();
        }
    }

    private void SetGroupFrameCursor(FrameHit hit)
    {
        var cursor = hit.IsHandle ? AnnotationEditor.ResizeCursor(hit.Handle, 0) :
            hit.Rotate ? ToolCursors.GetRotationCursor(true) : Cursors.SizeAll;
        _stage.Cursor = cursor;
        InputLayer.Cursor = cursor;
    }

    private void ResetGroupAdjustment()
    {
        _groupAdjustment = FrameHit.None;
        _groupTransformSources = null;
        Editor.TurningGroupFrame = null;
        _stage.Cursor = null;
    }

    private void UpdateGroupGesture(Point point, ModifierKeys modifiers)
    {
        if (_group.Count < 2) return;
        if (!_groupMoved)
        {
            if ((point - _groupLast).Length * _zoom < 2) return;
            _groupMoved = true;
            _history.CommitArmed();
            CommitGroupDuplicateDrag();
            UpdateUndoButtons();
            _groupStart = GroupBounds();
            _groupPress = _groupLast;
            if (_groupAdjustment.IsHandle || _groupAdjustment.Rotate)
            {
                // Each preview is based on the unmodified gesture start, not on the preceding frame's
                // rounded geometry or clamped font sizes. Frozen images are only referenced, never flattened.
                _groupTransformSources = _group.Select(item => (Editor.Items.IndexOf(item), item)).ToArray();
            }
        }

        var shift = (modifiers & ModifierKeys.Shift) != 0;
        if (_groupTransformSources != null)
        {
            TransformGroupGesture(point, shift);
        }
        else
        {
            var current = GroupBounds();
            var (dx, dy) = LockToAxis(point.X - _groupPress.X, point.Y - _groupPress.Y, shift);
            var place = Snap(_group, new Rect(_groupStart.X + dx, _groupStart.Y + dy, _groupStart.Width, _groupStart.Height));
            foreach (var item in _group) item.Translate(place.X - current.X, place.Y - current.Y);
        }

        _groupLast = point;
        Editor.InvalidateVisual();
    }

    private void TransformGroupGesture(Point point, bool shift)
    {
        var start = _groupStart;
        var pivot = new Point(start.Left + start.Width / 2, start.Top + start.Height / 2);
        var angle = 0d;
        var factor = 1d;
        if (_groupAdjustment.Rotate)
        {
            double AngleAt(Point p) => Math.Atan2(p.Y - pivot.Y, p.X - pivot.X) * 180 / Math.PI;
            angle = Math.IEEERemainder(AngleAt(point) - AngleAt(_groupPress), 360);
            if (shift) angle = Math.Round(angle / 15) * 15;
            Editor.TurningGroupFrame = (start, angle);
        }
        else
        {
            // Resize the group proportionally so mixed/turned elements do not shear. Keep the opposite
            // handle fixed, even when the mouse was pressed on the padded frame rather than the exact handle.
            var width = Math.Max(1, start.Width);
            var height = Math.Max(1, start.Height);
            var handles = AnnotationEditor.HandleCenters(new Rect(pivot.X - width / 2, pivot.Y - height / 2, width, height));
            var handle = _groupAdjustment.Handle;
            pivot = handles[(handle + 4) % 8];
            var axis = handles[handle] - pivot;
            var proposed = 1 + Vector.Multiply(point - _groupPress, axis) / axis.LengthSquared;
            factor = ClampGroupScale(proposed, Math.Max(start.Width, start.Height));
        }

        var turn = new RotateTransform(angle, pivot.X, pivot.Y);
        Point Map(Point p) => turn.Transform(pivot + (p - pivot) * factor);
        for (var i = 0; i < _groupTransformSources!.Length; i++)
        {
            var (layer, original) = _groupTransformSources[i];
            var replacement = original.Clone();
            var b = original.Bounds;
            var center = new Point(b.Left + b.Width / 2, b.Top + b.Height / 2);
            var place = Map(center);
            if (factor != 1)
            {
                AnnotationOps.Resize(replacement, new Rect(b.Left, b.Top, b.Width * factor, b.Height * factor), 4);
            }

            var resized = replacement.Bounds;
            replacement.Translate(place.X - resized.Left - resized.Width / 2, place.Y - resized.Top - resized.Height / 2);
            replacement.Rotation = Math.IEEERemainder(original.Rotation + angle, 360);
            if (replacement is NumberAnnotation badge && original is NumberAnnotation { Tail: { } tail })
                badge.Tail = Map(tail); // unlike the badge's glyph, its arrow is stored in canvas coordinates
            Editor.Items[layer] = _group[i] = replacement;
        }
    }

    private double ClampGroupScale(double proposed, double extent)
    {
        var min = Math.Min(1, 4 / Math.Max(1, extent));
        var max = Math.Max(1, 30000 / Math.Max(1, extent));
        foreach (var (_, item) in _groupTransformSources!)
        {
            // Keep the entire group at the same scale when its first text/badge reaches an existing limit.
            if (item is TextAnnotation { FontSize: > 0 } text)
            {
                min = Math.Max(min, Math.Min(1, 6 / text.FontSize));
                max = Math.Min(max, Math.Max(1, 400 / text.FontSize));
            }
            else if (item is NumberAnnotation { Radius: > 0 } badge)
            {
                min = Math.Max(min, Math.Min(1, 8 / badge.Radius));
                max = Math.Min(max, Math.Max(1, 80 / badge.Radius));
            }
        }

        return Math.Clamp(proposed, min, max);
    }
}
