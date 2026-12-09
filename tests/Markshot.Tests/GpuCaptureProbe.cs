using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Markshot.Core;
using Markshot.UI;

// Explicit local diagnostic: no real screen pixels, activation, input, clipboard or user config.
// Read this process's GPU memory counters externally while it prints the sampling plateaus.
static class GpuCaptureProbe
{
    static readonly Int32Rect Bounds = new(-10000, -10000, 1920, 1080);
    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    public static void Run(string variant)
    {
        if (variant == "software") RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        Theme.Apply(ThemeMode.Dark);
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Console.WriteLine($"PID {Environment.ProcessId}, mode {variant}, tier {RenderCapability.Tier >> 16}");
        var windows = new List<WeakReference>();
        var pictures = new List<WeakReference>();
        var history = variant == "copy" ? typeof(ClipboardService).Assembly.GetType("Markshot.Core.ClipboardPinHistory", true) : null;
        var retained = history == null ? null : Activator.CreateInstance(history, new object[] { 20, 128L * 1024 * 1024 });
        var remember = history?.GetMethod("Remember", Private);
        Stage("baseline");
        for (var batch = 1; batch <= 3; batch++)
        {
            for (var i = 0; i < 8; i++)
            {
                var sequence = (uint)((batch - 1) * 8 + i + 1);
                Cycle(variant, sequence == 1, windows, pictures, remember == null ? null : image =>
                    remember.Invoke(retained, new object[] { sequence, image }));
            }
            Stage($"closed {batch * 8}");
        }
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Stage($"after GC: {windows.Count(w => w.IsAlive)} windows, {pictures.Count(w => w.IsAlive)} pictures alive");
        GC.KeepAlive(retained);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Cycle(string variant, bool hold, List<WeakReference> windows, List<WeakReference> pictures, Action<BitmapSource> remember)
    {
        var shot = MakeImage();
        Window win;
        if (variant == "plain")
        {
            win = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = Bounds.X, Top = Bounds.Y,
                Width = Bounds.Width, Height = Bounds.Height, ShowActivated = false,
                Content = new System.Windows.Controls.Image { Source = shot } };
        }
        else
        {
            var overlay = OverlayWindow.CreateSpare();
            overlay.ShowActivated = false;
            // The real Loaded handler forces foreground and warms up desktop-window detection.
            var loaded = typeof(OverlayWindow).GetMethod("OnLoaded", Private, null, new[] { typeof(object), typeof(RoutedEventArgs) }, null)!;
            overlay.Loaded -= (RoutedEventHandler)loaded.CreateDelegate(typeof(RoutedEventHandler), overlay);
            overlay.Load(shot, Bounds);
            win = overlay;
        }
        win.Show();
        var hwnd = new WindowInteropHelper(win).Handle;
        var source = HwndSource.FromHwnd(hwnd);
        Pump(110);
        if (win is OverlayWindow capture)
        {
            var selection = new Rect(160, 90, 320, 200);
            typeof(OverlayWindow).GetMethod("SelectRegion", Private)!.Invoke(capture, new object[] { selection });
            typeof(OverlayWindow).GetMethod("FadeBright", Private)!.Invoke(capture, new object[] { selection, 0d });
            if (remember != null)
            {
                var compose = typeof(OverlayWindow).GetMethod("Compose", Private, null, Type.EmptyTypes, null)!;
                remember((BitmapSource)compose.Invoke(capture, null)!);
            }
        }
        if (hold) Stage("open");
        else Pump(80);
        windows.Add(new WeakReference(win));
        pictures.Add(new WeakReference(shot));
        win.Close();
        Pump(60);
        if (source is not { IsDisposed: true }) throw new InvalidOperationException("Closed window retained its WPF HWND source.");
    }

    static BitmapSource MakeImage()
    {
        var pixels = new byte[Bounds.Width * Bounds.Height * 4];
        new Random(421).NextBytes(pixels);
        var image = BitmapSource.Create(Bounds.Width, Bounds.Height, 96, 96, PixelFormats.Bgr32, null, pixels, Bounds.Width * 4);
        image.Freeze();
        return image;
    }

    static void Stage(string name)
    {
        Console.WriteLine("SAMPLE " + name);
        Pump(2000);
    }

    static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.SystemIdle) { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }
}
