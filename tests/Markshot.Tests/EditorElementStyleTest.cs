using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Markshot.Annotations;
using Markshot.Core;
using Markshot.UI;

static class EditorElementStyleTest
{
    const BindingFlags Fields = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    public static void Run()
    {
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var config = Markshot.App.Config;
        var wasLocked = config.LockOriginalImage;
        config.LockOriginalImage = true;
        var editor = new ImageEditorWindow(ImageOps.Blank(160, 120));
        try
        {
            var canvas = Field<AnnotationEditor>(editor, "Editor");
            var original = canvas.Items.OfType<ImageAnnotation>().Single();
            var shape = new RectAnnotation { Rect = new Rect(30, 30, 48, 38), Thickness = 2, CornerRadius = 6, Color = Colors.Red };
            var caption = new TextAnnotation { Text = "Editable", Position = new Point(18, 78), FontSize = 22, Color = Colors.White };
            var photo = new ImageAnnotation { Rect = new Rect(112, 21, 22, 24), Image = ImageOps.Solid(22, 24, Colors.Teal), Radius = 5 };
            canvas.Items.AddRange(new Annotation[] { shape, caption, photo });
            var controls = Field<Dictionary<string, (Slider Slider, TextBlock Value)>>(editor, "_styleSliders");
            Check(controls.Keys.ToHashSet().SetEquals(new[] { "Shadow", "Border", "Opacity" }), "the panel offers three style sliders, not a corner slider");
            editor.SelectElements(Array.Empty<Annotation>());
            Check(!controls["Shadow"].Slider.IsEnabled && Field<FrameworkElement>(editor, "_lockOriginalSwitch").IsEnabled,
                "without a selection only the element sliders rest, not the original lock");

            editor.SelectElements(new[] { shape });
            Check(controls.Values.All(row => row.Slider.IsEnabled) && Field<FrameworkElement>(editor, "_borderColorRow").IsEnabled,
                "the shape enables shadow, outline, outline colour and opacity");
            controls["Border"].Slider.Value = 3;
            editor.SetBorderColor(Colors.Lime);
            var drawn = Render(shape);
            Check(At(drawn, 27, 48).G > 220 && At(drawn, 30, 48).R > 220 && At(drawn, 52, 48).A == 0,
                "the outline follows the real stroke and leaves the middle of the hollow rectangle clear");
            controls["Shadow"].Slider.Value = 14;
            var shadow = Render(shape);
            Check(At(shadow, 52, 76).A > 5 && At(shadow, 52, 76).R < 10 && shape.CornerRadius == 6,
                "a shadow is visible below the element without changing its existing corners");

            editor.SelectElements(new Annotation[] { shape, caption, photo, original });
            controls["Border"].Slider.Value = 5;
            editor.SetBorderColor(Colors.Lime);
            controls["Opacity"].Slider.Value = 55;
            Check(editor.SelectedElements.Count == 3 && new Annotation[] { shape, caption, photo }.All(a => a.BorderWidth == 5 && a.Opacity == .55) &&
                original.Protected && original.BorderWidth == 0 && original.Opacity == 1 && photo.Radius == 5,
                "mixed multi-select affects each editable layer but not the locked original or existing corners");
            var (textPixels, _, _) = ImageOps.ReadPixels(Render(caption));
            var lime = Enumerable.Range(0, textPixels.Length / 4).Count(i => textPixels[i * 4 + 1] > 200 && textPixels[i * 4 + 2] < 50 && textPixels[i * 4 + 3] > 50);
            Check(lime > 20 && caption.Text == "Editable", "the outline renders along a glyph run without flattening the text");
            editor.UndoStep();
            shape = canvas.Items.OfType<RectAnnotation>().Single();
            Check(shape.Opacity == 1 && shape.ShadowSize == 14 && shape.BorderWidth == 5, "one undo reverses only the opacity step");

            var history = new AnnotationHistory();
            history.Checkpoint(canvas.Items);
            var state = new PinArchiveState(new PinSnapshot(editor.Composite, ImageOps.Blank(160, 120), canvas.Items, 0, 0, 1, 1), history);
            var dir = Path.GetDirectoryName(AppConfig.ConfigPath)!;
            var restored = PinArchive.Create(state, Path.Combine(dir, "styles-v4.markpin")).Restore();
            Check(restored.Snapshot.Annotations.OfType<RectAnnotation>().Single() is { ShadowSize: 14, BorderWidth: 5, CornerRadius: 6 } copied && copied.BorderColor == Colors.Lime,
                "new pin archives preserve editable vector styles and existing corners");
            restored.History.Undo(restored.Snapshot.Annotations);
            Check(restored.Snapshot.Annotations.OfType<RectAnnotation>().Single().BorderWidth == 5, "archived undo steps retain the outline");
            var legacy = typeof(PinArchive).GetMethod("Create", BindingFlags.Static | BindingFlags.NonPublic, null,
                new[] { typeof(PinArchiveState), typeof(string), typeof(int) }, null)!;
            var old = ((PinArchive)legacy.Invoke(null, new object[] { state, Path.Combine(dir, "styles-v3.markpin"), 3 })!).Restore();
            Check(old.Snapshot.Annotations.OfType<RectAnnotation>().Single() is { ShadowSize: 0, BorderWidth: 0, CornerRadius: 6 } &&
                old.Snapshot.Annotations.OfType<ImageAnnotation>().Last() is { Radius: 5, BorderWidth: 5 }, "older archives still read their picture styles and default to no added vector style");
        }
        finally
        {
            editor.CloseWithoutAsking();
            config.LockOriginalImage = wasLocked;
        }
        Console.WriteLine("ALL PASS");
    }

    static BitmapSource Render(Annotation item) => ImageOps.Render(160, 120, dc => AnnotationEditor.DrawItem(dc, item));
    static Color At(BitmapSource image, int x, int y)
    {
        var bytes = new byte[4];
        new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0).CopyPixels(new Int32Rect(x, y, 1, 1), bytes, 4, 0);
        return Color.FromArgb(bytes[3], bytes[2], bytes[1], bytes[0]);
    }

    static T Field<T>(object target, string name)
    {
        for (var type = target.GetType(); type != null; type = type.BaseType)
            if (type.GetField(name, Fields) is { } field) return (T)field.GetValue(target);
        throw new MissingFieldException(name);
    }

    static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
        Console.WriteLine("PASS " + message);
    }
}
