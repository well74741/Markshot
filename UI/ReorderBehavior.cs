using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Markshot.UI;

/// <summary>
/// Long-press-and-drag reordering for a row or column. Holding an item for a moment picks it up —
/// it wiggles — and dragging it along the panel slides its neighbours aside. A short
/// click stays a normal click. Children must carry their key in <c>Tag</c>.
/// </summary>
public sealed class ReorderBehavior
{
    private static readonly TimeSpan HoldTime = TimeSpan.FromMilliseconds(420);

    /// <summary>Left button state (replaceable in tests).</summary>
    internal static Func<bool> LeftButtonDown = () => Mouse.LeftButton == MouseButtonState.Pressed;

    private readonly Panel _panel;
    private readonly DispatcherTimer _hold = new() { Interval = HoldTime };
    private FrameworkElement? _pressed;
    private Point _pressPoint;
    private bool _dragging;
    private List<(FrameworkElement Item, double Start, double Length)> _slots = new();
    private int _from;
    private int _target;
    private readonly bool _vertical;

    public ReorderBehavior(Panel panel, bool vertical = false)
    {
        _panel = panel;
        _vertical = vertical;
        _hold.Tick += (_, _) => BeginDrag();
        panel.PreviewMouseLeftButtonDown += OnDown;
        panel.PreviewMouseMove += OnMove;
        panel.PreviewMouseLeftButtonUp += OnUp;
        panel.LostMouseCapture += (_, e) =>
        {
            // Only the row's own capture: a button inside loses its capture when the row takes it over
            // (that event bubbles up here too) and must not end the drag that is just starting.
            if (_dragging && ReferenceEquals(e.OriginalSource, _panel))
            {
                EndDrag(commit: true);
            }
        };
    }

    /// <summary>The keys of all children (hidden ones included) in their new order.</summary>
    public event Action<IReadOnlyList<string>>? Reordered;

    /// <summary>True right after a drag, so the release is not taken as a click.</summary>
    public bool JustDragged { get; private set; }

    public bool IsDragging => _dragging;
    internal event Action? DragEnded;

    internal void Cancel()
    {
        _hold.Stop();
        _pressed = null;
        EndDrag(commit: false);
    }

    private DependencyProperty OffsetProperty => _vertical ? TranslateTransform.YProperty : TranslateTransform.XProperty;
    private double Along(Point point) => _vertical ? point.Y : point.X;
    private double Length(FrameworkElement item) => _vertical ? item.ActualHeight : item.ActualWidth;

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        JustDragged = false;
        _hold.Stop();
        _pressed = ItemAt(e.OriginalSource as DependencyObject);
        if (_pressed == null)
        {
            return;
        }

        _pressPoint = e.GetPosition(_panel);
        _hold.Start();
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        var point = e.GetPosition(_panel);
        if (_dragging && !LeftButtonDown())
        {
            EndDrag(commit: true); // the release went somewhere else
            return;
        }

        if (!_dragging)
        {
            // Moving before the hold time: an ordinary press (e.g. dragging a slider), no reorder.
            if (_pressed != null && (point - _pressPoint).Length > 6)
            {
                _hold.Stop();
                _pressed = null;
            }

            return;
        }

        MoveDrag(point);
    }

    private void MoveDrag(Point point)
    {
        var offset = Along(point) - Along(_pressPoint);
        var dragged = _slots[_from];
        Translate(dragged.Item).SetValue(OffsetProperty, offset);
        var center = dragged.Start + dragged.Length / 2 + offset;

        // Where it would land among the other visible items.
        var target = _from;
        for (var i = 0; i < _slots.Count; i++)
        {
            var slotCenter = _slots[i].Start + _slots[i].Length / 2;
            if (i < _from && center < slotCenter)
            {
                target = Math.Min(target, i);
            }
            else if (i > _from && center > slotCenter)
            {
                target = Math.Max(target, i);
            }
        }

        if (target == _target)
        {
            return;
        }

        _target = target;
        for (var i = 0; i < _slots.Count; i++)
        {
            if (i == _from)
            {
                continue;
            }

            var shift = i > _from && i <= target ? -dragged.Length
                : i < _from && i >= target ? dragged.Length
                : 0;
            Translate(_slots[i].Item).BeginAnimation(OffsetProperty,
                new DoubleAnimation(shift, Motion.Fast) { EasingFunction = Motion.Ease });
        }
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        _hold.Stop();
        if (_dragging)
        {
            e.Handled = true;
            EndDrag(commit: true);
        }

        _pressed = null;
    }

    private void BeginDrag()
    {
        _hold.Stop();
        if (_pressed == null || !LeftButtonDown())
        {
            return;
        }

        _slots = _panel.Children.OfType<FrameworkElement>()
            .Where(child => child.Visibility == Visibility.Visible && Length(child) > 0)
            .Select(child => (child, Along(child.TranslatePoint(new Point(0, 0), _panel)), Length(child)))
            .ToList();
        _from = _slots.FindIndex(slot => ReferenceEquals(slot.Item, _pressed));
        if (_from < 0)
        {
            return;
        }

        _target = _from;
        var item = _pressed;
        _dragging = true; // before the capture: taking it raises a mouse move
        if (!_panel.CaptureMouse()) // the button loses its press: no click on release
        {
            _dragging = false;
            _pressed = null;
            return;
        }

        Panel.SetZIndex(item, 10);
        Wiggle(item, true);
    }

    private void EndDrag(bool commit)
    {
        if (!_dragging)
        {
            return;
        }

        _dragging = false;
        _pressed = null;
        JustDragged = true;
        var dragged = _slots[_from].Item;
        Wiggle(dragged, false);
        Panel.SetZIndex(dragged, 0);
        foreach (var (item, _, _) in _slots)
        {
            var translate = Translate(item);
            translate.BeginAnimation(OffsetProperty, null);
            translate.SetValue(OffsetProperty, 0d);
        }

        if (_panel.IsMouseCaptured)
        {
            _panel.ReleaseMouseCapture();
        }

        if (commit && _target != _from)
        {
            // Move among the visible items; hidden (collapsed) children keep their own places.
            var landing = _slots[_target].Item;
            var children = _panel.Children;
            children.Remove(dragged);
            var index = children.IndexOf(landing);
            children.Insert(_target > _from ? index + 1 : index, dragged);
            Reordered?.Invoke(children.OfType<FrameworkElement>().Select(child => child.Tag as string ?? "").ToList());
        }

        DragEnded?.Invoke();
    }

    private FrameworkElement? ItemAt(DependencyObject? source)
    {
        while (source != null && !ReferenceEquals(source, _panel))
        {
            var parent = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
            if (ReferenceEquals(parent, _panel))
            {
                return source as FrameworkElement;
            }

            source = parent;
        }

        return null;
    }

    private static TranslateTransform Translate(FrameworkElement item)
    {
        if (item.RenderTransform is TransformGroup { Children.Count: 2 } group && group.Children[1] is TranslateTransform translate)
        {
            return translate;
        }

        var created = new TranslateTransform();
        item.RenderTransformOrigin = new Point(0.5, 0.5);
        item.RenderTransform = new TransformGroup { Children = { new RotateTransform(0), created } };
        return created;
    }

    /// <summary>The picked-up item wiggles until it is dropped.</summary>
    private static void Wiggle(FrameworkElement item, bool on)
    {
        Translate(item);
        var rotate = (RotateTransform)((TransformGroup)item.RenderTransform).Children[0];
        if (!on)
        {
            rotate.BeginAnimation(RotateTransform.AngleProperty, null);
            rotate.Angle = 0;
            item.Opacity = 1;
            return;
        }

        var wiggle = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever, Duration = TimeSpan.FromMilliseconds(260) };
        wiggle.KeyFrames.Add(new LinearDoubleKeyFrame(-5, KeyTime.FromPercent(0.25)));
        wiggle.KeyFrames.Add(new LinearDoubleKeyFrame(5, KeyTime.FromPercent(0.75)));
        wiggle.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(1)));
        rotate.BeginAnimation(RotateTransform.AngleProperty, wiggle);
        item.Opacity = 0.85;
    }
}
