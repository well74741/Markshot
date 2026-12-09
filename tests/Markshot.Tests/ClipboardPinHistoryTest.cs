using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Markshot.Core;

static class ClipboardPinHistoryTest
{
    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
    static readonly Type HistoryType = typeof(ClipboardService).Assembly.GetType("Markshot.Core.ClipboardPinHistory", true);

    public static void Run()
    {
        var a = Picture(1);
        var b = Picture(2);
        var c = Picture(3);
        var d = Picture(4);
        var history = NewHistory();
        Remember(history, 101, a);
        Remember(history, 103, b); // sequence numbers need not be consecutive
        Remember(history, 105, c);
        Check(Next(history, 105, c, 1) == c, "first command pins the current image");
        Remember(history, 105, c); // the other notification for this same clipboard write
        Remember(history, 103, b); // a late notification for an older write
        Check(Next(history, 105, c, 2) == b && Next(history, 105, c, 3) == a,
            "repeated commands pin newest to oldest without duplicates or resetting on late notifications");
        Check(Next(history, 105, c, 4) == null, "exhaustion does not loop");
        Check(Next(history, 105, c, 12_003) == c && Next(history, 105, c, 12_004) == b,
            "after a pause the next series starts at the newest image");
        Check(Next(history, 106, d, 12_005) == d && Next(history, 106, d, 12_006) == c,
            "a fresh copy restarts the series even when the watcher has not sampled it yet");
        HistoryType.GetMethod("ResetSeries", Instance).Invoke(history, null);
        Check(Next(history, 106, d, 12_007) == d, "a non-image pin resets the traversal without discarding images");

        var bounded = NewHistory(capacity: 2);
        Remember(bounded, 1, a);
        Remember(bounded, 2, b);
        Check(Next(bounded, 3, c, 0) == c && Next(bounded, 3, c, 1) == b && Next(bounded, 3, c, 2) == null,
            "oldest copies are evicted at the count limit");
        var small = NewHistory(bytes: 8);
        var big = Picture(5, 3);
        Remember(small, 1, a);
        Remember(small, 2, b);
        Remember(small, 3, c);
        Check(Next(small, 4, big, 0) == big && Next(small, 4, big, 1) == c && Next(small, 4, big, 2) == b &&
              Next(small, 4, big, 3) == null, "the byte limit evicts oldest images but a large current image is still pinnable");
        var wrapped = NewHistory();
        Remember(wrapped, uint.MaxValue, a);
        Check(Next(wrapped, 1, b, 0) == b && Next(wrapped, 1, b, 1) == a, "DWORD sequence wrap preserves the order");

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(Picture(42, 1, 128)));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        var pngOnly = new DataObject();
        pngOnly.SetData("PNG", stream.ToArray());
        var read = ReadImage(pngOnly);
        var pixel = new byte[4];
        new FormatConvertedBitmap(read, PixelFormats.Bgra32, null, 0).CopyPixels(pixel, 4, 0);
        Check(read.IsFrozen && pixel[0] == 42 && pixel[3] == 128, "PNG-only clipboard data decodes and retains transparency");
        var native = new DataObject(DataFormats.Bitmap, a);
        native.SetData("PNG", new MemoryStream(new byte[] { 1, 2, 3 }));
        Check(ReadImage(native) == a, "a broken PNG falls back to a normal bitmap");
        Check(ReadImage(new DataObject(DataFormats.UnicodeText, "test")) == null, "text is not mistaken for an image");

        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var crops = NewHistory();
        var original = ExportAndRemember(crops);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Check(!original.IsAlive, "a small saved clipboard crop does not keep the original desktop bitmap alive");
        _ = Next(crops, 2, d, 0);
        var savedCrop = Next(crops, 2, d, 1) ?? throw new InvalidOperationException("The saved crop was not available for pinning.");
        var sample = new byte[4];
        savedCrop.CopyPixels(new Int32Rect(0, 0, 1, 1), sample, 4, 0);
        Check(savedCrop is { PixelWidth: 3, PixelHeight: 2, IsFrozen: true } && savedCrop.Format == PixelFormats.Bgra32 &&
            Math.Abs(savedCrop.DpiX - 120) < 0.01 && Math.Abs(savedCrop.DpiY - 144) < 0.01 && sample[0] == 42 && sample[3] == 128,
            "the retained selection still has its exact crop dimensions, pixels, transparency and DPI");
        Console.WriteLine("ALL PASS");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference ExportAndRemember(object history)
    {
        const int w = 48, h = 32;
        var pixels = new byte[w * h * 4];
        var pixelOffset = (5 * w + 7) * 4;
        pixels[pixelOffset] = 42;
        pixels[pixelOffset + 3] = 128;
        var desktop = BitmapSource.Create(w, h, 120, 144, PixelFormats.Bgra32, null, pixels, w * 4);
        desktop.Freeze();
        var overlay = new Markshot.UI.OverlayWindow(desktop, new Int32Rect(-10000, -10000, w, h));
        // Compose without showing a modal window, feeding desktop input, or touching the real clipboard.
        var type = overlay.GetType();
        type.GetField("_selection", Instance).SetValue(overlay, new Rect(7, 5, 3, 2));
        type.GetField("_cornerRadius", Instance).SetValue(overlay, 0d);
        var crop = (BitmapSource)type.GetMethod("Compose", Instance, null, Type.EmptyTypes, null).Invoke(overlay, null);
        Remember(history, 1, crop);
        var fade = (System.Windows.Controls.Image)overlay.FindName("BrightFade");
        var translated = (System.Windows.Controls.Image)overlay.FindName("TranslatedImage");
        fade.Source = translated.Source = desktop;
        overlay.Close();
        Check(fade.Source == null && translated.Source == null, "closing the capture releases hidden fade and translation image sources");
        return new WeakReference(desktop);
    }

    static object NewHistory(int capacity = 20, long bytes = 1024) =>
        Activator.CreateInstance(HistoryType, Instance | BindingFlags.Public, null, new object[] { capacity, bytes }, null);
    static void Remember(object history, uint sequence, BitmapSource image) =>
        HistoryType.GetMethod("Remember", Instance).Invoke(history, new object[] { sequence, image });
    static BitmapSource Next(object history, uint sequence, BitmapSource current, long now) =>
        (BitmapSource)HistoryType.GetMethod("Next", Instance).Invoke(history, new object[] { sequence, current, now });
    static BitmapSource ReadImage(IDataObject data) =>
        (BitmapSource)typeof(ClipboardService).GetMethod("ReadPinImage", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new[] { data });

    static BitmapSource Picture(byte blue, int width = 1, byte alpha = 255)
    {
        var pixels = new byte[width * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = blue;
            pixels[i + 3] = alpha;
        }
        var image = BitmapSource.Create(width, 1, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        image.Freeze();
        return image;
    }

    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine("PASS " + message);
    }
}
