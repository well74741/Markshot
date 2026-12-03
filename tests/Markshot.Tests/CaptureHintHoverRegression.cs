using System;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Markshot.Core;
using Markshot.UI;

static class CaptureHintHoverRegression
{
    const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

    static void Check(bool pass, string message)
    {
        if (!pass) throw new Exception(message);
        Console.WriteLine("PASS " + message);
    }

    static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    public static void Run()
    {
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var screen = ImageOps.Solid(1280, 480, Colors.Navy);
        var overlay = new OverlayWindow(screen, new Int32Rect(-6000, -6000, screen.PixelWidth, screen.PixelHeight));
        try
        {
            var root = (FrameworkElement)overlay.FindName("Root");
            var layer = (Canvas)overlay.FindName("UiLayer");
            var hint = (Border)overlay.FindName("Hint");
            var card = (Border)overlay.FindName("HintCard");
            var input = (UIElement)overlay.FindName("InputLayer");
            void Call(string name, params object[] args) => typeof(OverlayWindow).GetMethod(name, Private)!.Invoke(overlay, args);
            void Move(Point point) => Call("UpdateHintHover", point);
            void Layout()
            {
                var size = new Size(2200, 480);
                root.Measure(size);
                root.Arrange(new Rect(size));
                root.UpdateLayout();
            }
            Rect Bounds(Border hintSlot) => new((Point)VisualTreeHelper.GetOffset(hintSlot), hintSlot.RenderSize);

            // Real card layout on two simulated monitors with different top edges.
            Call("ArrangeHintSlots", (object)new[] { new Rect(0, 0, 1100, 480), new Rect(1100, 170, 1100, 310) });
            var copy = (Border)layer.Children[layer.Children.IndexOf(hint) + 1];
            Layout();
            var bounds = Bounds(hint);
            var inside = new Point(bounds.Left + 2, bounds.Top + bounds.Height / 2);
            var beside = new Point(2, bounds.Bottom);
            var above = new Point(5, bounds.Top - 4);
            var below = new Point(2, bounds.Bottom + 1);
            var other = Bounds(copy);
            var overCopy = new Point(1102, other.Top - 4);
            Check(!hint.IsHitTestVisible && !copy.IsHitTestVisible && input.IsHitTestVisible,
                "the hint and its monitor copy cannot intercept capture input");

            Move(below);
            Check(card.Opacity == 1, "just below the card's bottom the hint remains visible");
            var dragging = typeof(OverlayWindow).GetField("_dragging", Private)!;
            dragging.SetValue(overlay, true); // a capture drag has started but does not yet have an area
            Motion.PopIn(hint, fromAbove: true);
            Move(beside);
            Check(!bounds.Contains(beside) && card.Opacity > 0,
                "at the card's bottom height beside the card the fade starts without snapping");
            Pump(220);
            Check(card.Opacity == 0, "the full monitor width at the card's bottom height hides it");
            for (var i = 0; i < 10; i++)
            {
                Move(i % 2 == 0 ? inside : above);
                Pump(25);
            }
            Check(card.Opacity == 0 && hint.Visibility == Visibility.Visible && Bounds(hint) == bounds,
                "moving inside the band or above the card keeps it transparent without losing its bounds");

            Move(below);
            Pump(40);
            var reversingFrom = card.Opacity;
            Move(inside);
            Check(Math.Abs(card.Opacity - reversingFrom) < 0.01, "re-entering reverses the fade without an opacity jump");
            Pump(220);
            Check(card.Opacity == 0, "the reversed fade settles at transparent");

            Move(overCopy);
            Pump(220);
            Check(!other.Contains(overCopy) && card.Opacity == 1 && copy.Child.Opacity == 0,
                "only the hovered monitor fades, using its own top edge even outside its card");
            root.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseLeaveEvent });
            Pump(220);
            Check(copy.Child.Opacity == 1, "leaving the overlay restores the hovered card");

            Move(inside);
            Call("SelectRegion", new Rect(0, 0, screen.PixelWidth, screen.PixelHeight));
            Move(below);
            Pump(220);
            Check(hint.Visibility == Visibility.Collapsed && copy.Visibility == Visibility.Collapsed,
                "selecting the full image still collapses the shortcut hints during a hover fade");
            dragging.SetValue(overlay, false);
            Call("ResetCapture");
            Layout();
            Move(new Point(2, Bounds(hint).Bottom + 8));
            Pump(220);
            Check(hint.Visibility == Visibility.Visible && card.Opacity == 1,
                "reset restores the original hint visibility");
        }
        finally { overlay.Close(); }
        Console.WriteLine("ALL PASS");
    }
}
