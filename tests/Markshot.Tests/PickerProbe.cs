using System;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Markshot.UI;

static class PickerProbe
{
    static int _fail;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) _fail++; }
    static void Pump(int ms) { var u = DateTime.Now.AddMilliseconds(ms); while (DateTime.Now < u) { Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background); Thread.Sleep(5); } }

    static void Key(Window w, Key key)
    {
        var source = PresentationSource.FromVisual(w);
        if (source == null) { Check(false, "key target is still open"); return; }
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        w.RaiseEvent(args);
    }

    public static void Run()
    {
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var picker = new ColorPickerWindow(Colors.Red) { Left = -4000, Top = -4000, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false };
        picker.Show();
        Pump(300);
        var shieldField = typeof(ColorPickerWindow).GetField("_shield", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var button = (ButtonBase)picker.FindName("EyedropperButton");
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Pump(500);
        Check(shieldField.GetValue(picker) != null, "eyedropper stays active after it opens (focus goes back to the panel)");
        Key(picker, System.Windows.Input.Key.Escape);
        Pump(100);
        Check(shieldField.GetValue(picker) == null && picker.IsVisible, "Esc ends picking, the panel stays");
        Key(picker, System.Windows.Input.Key.Escape);
        Pump(300);
        Check(!picker.IsVisible && !picker.Accepted, "Esc again closes the panel (cancel)");
        Mouse.OverrideCursor = null;
        ModalOverTopmostOwner(detachedToolbar: false);
        ModalOverTopmostOwner(detachedToolbar: true);
        Console.WriteLine(_fail == 0 ? "ALL PASS" : $"{_fail} FAILED");
    }

    static void ModalOverTopmostOwner(bool detachedToolbar)
    {
        const BindingFlags fields = BindingFlags.NonPublic | BindingFlags.Instance;
        var owner = new Window
        {
            Topmost = true, ShowActivated = false, ShowInTaskbar = false, Opacity = 0,
            Left = -9200, Top = -9200, Width = 160, Height = 100,
        };
        owner.Show();
        Window toolbar = null;
        try
        {
            if (detachedToolbar)
            {
                var type = typeof(AnnotationToolbar).Assembly.GetType("Markshot.UI.ToolbarHostWindow")!;
                toolbar = (Window)Activator.CreateInstance(type, new Border { Width = 100, Height = 30 })!;
                toolbar.Owner = owner;
                toolbar.Left = toolbar.Top = -9200;
                toolbar.Opacity = 0;
                toolbar.Show();
            }

            var panel = new ColorPickerWindow(Color.FromArgb(153, 255, 0, 0))
            {
                Owner = toolbar ?? owner, Left = -9400, Top = -9400,
                WindowStartupLocation = WindowStartupLocation.Manual,
                ShowActivated = false, Opacity = 0,
            };
            var shieldField = typeof(ColorPickerWindow).GetField("_shield", fields)!;
            var button = (ButtonBase)panel.FindName("EyedropperButton");
            var originalCursor = Mouse.OverrideCursor;
            var sample = Color.FromRgb(24, 160, 230);
            Window activeShield = null;
            var exercised = false;
            panel.Loaded += (_, _) => panel.Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    exercised = true;
                    var shield = activeShield = shieldField.GetValue(panel) as Window;
                    Check(shield != null && Mouse.OverrideCursor == Cursors.Cross, "modal eyedropper enters crosshair mode");
                    if (shield == null) return;

                    Check(Above(panel, shield) && Above(shield, toolbar ?? owner) && Above(shield, owner),
                        detachedToolbar ? "the shield stays above both the pin and its detached toolbar" :
                        "the shield stays above the topmost capture owner and below the color panel");
                    if (detachedToolbar)
                    {
                        panel.Close();
                    }
                    else
                    {
                        // Only test propagation: the isolated shield never samples or captures the desktop.
                        ((Action<Color>)shield.GetType().GetField("Sampled", fields)!.GetValue(shield)!)(sample);
                        shield.GetType().GetMethod("End")!.Invoke(shield, new object[] { true, true });
                        Check(panel.Accepted && panel.SelectedColor == Color.FromArgb(153, sample.R, sample.G, sample.B) &&
                            shieldField.GetValue(panel) == null && !shield.IsVisible && Mouse.OverrideCursor == originalCursor,
                            "a confirmed sample keeps the alpha and closes the picker with its original cursor restored");
                    }
                }
                finally { if (panel.IsVisible) panel.Close(); }
            }), DispatcherPriority.ApplicationIdle);
            panel.ShowDialog();
            Check(exercised, "the modal picker test exercised the eyedropper");
            if (detachedToolbar)
            {
                Check(!panel.Accepted && shieldField.GetValue(panel) == null && activeShield is { IsVisible: false } && Mouse.OverrideCursor == originalCursor,
                    "closing the color panel mid-pick also closes the shield and restores the cursor");
            }
        }
        finally { toolbar?.Close(); owner.Close(); }
    }

    static bool Above(Window a, Window b)
    {
        var wanted = new System.Windows.Interop.WindowInteropHelper(a).Handle;
        for (var h = new System.Windows.Interop.WindowInteropHelper(b).Handle; h != IntPtr.Zero; h = GetWindow(h, 3 /* GW_HWNDPREV */))
            if (h == wanted) return true;
        return false;
    }

    [DllImport("user32.dll")]
    static extern IntPtr GetWindow(IntPtr hwnd, uint command);
}
