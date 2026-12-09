using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Markshot.Annotations;
using Markshot.Core;
using Markshot.UI;

static class EditorColourSelectionTest
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly;

    public static void Run()
    {
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var config = Markshot.App.Config;
        var oldLock = config.LockOriginalImage;
        config.LockOriginalImage = true;
        var editor = new ImageEditorWindow(ImageOps.Solid(120, 90, Color.FromRgb(30, 40, 50)));
        try
        {
            var canvas = Field<AnnotationEditor>(editor, "Editor");
            var source = canvas.Items.OfType<ImageAnnotation>().Single();
            var rectangle = new RectAnnotation { Color = Colors.Red, Fill = true, Rect = new Rect(12, 12, 32, 32) };
            var text = new TextAnnotation { Text = "Editable", Color = Colors.DarkBlue, Position = new Point(10, 50), FontSize = 14 };
            var pasted = new ImageAnnotation { Image = ImageOps.Solid(20, 22, Colors.Green), Rect = new Rect(60, 18, 20, 22) };
            canvas.Items.AddRange(new Annotation[] { rectangle, text, pasted });
            var controls = Field<Dictionary<string, (Slider Slider, TextBlock Value)>>(editor, "_sliders");
            var unlock = Field<ToggleButton>(editor, "_unlockForColour");
            var reset = Field<Button>(editor, "_adjustReset");
            Check(unlock.IsChecked == true && Equals(unlock.Content, "解锁原图") && unlock.Parent is StackPanel header &&
                header.Children.IndexOf(unlock) + 1 == header.Children.IndexOf(reset), "the checked colour-only unlock is immediately left of reset");

            var originalPixels = source.Image;
            editor.SetAdjust(new ImageAdjust(Invert: true));
            Check(At(editor.Composite, 3, 3) == Color.FromRgb(225, 215, 205) && source.Protected && editor.OriginalImageLocked,
                "the default colour override grades the locked original without unlocking it for other operations");
            Check(ReferenceEquals(source.Origin, originalPixels), "colour still retains the original pixels for reset");
            unlock.IsChecked = false;
            unlock.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            editor.SetAdjust(new ImageAdjust(Brightness: 75));
            Check(!controls["Brightness"].Slider.IsEnabled && source.Adjust is { Invert: true, Brightness: 0 } && pasted.Adjust == null,
                "turning off the override blocks colouring the locked original without falling through to a pasted layer");

            editor.SelectElements(new Annotation[] { rectangle });
            Check(controls["Brightness"].Slider.IsEnabled && !controls["Blur"].Slider.IsEnabled && controls["Opacity"].Slider.Value == 100,
                "the panel follows selected vector elements and disables bitmap-only filters");
            editor.SetAdjust(new ImageAdjust(Invert: true));
            Check(At(editor.Composite, 30, 30) == Colors.Cyan && rectangle.Color == Colors.Red && rectangle.Rect == new Rect(12, 12, 32, 32) &&
                At(editor.Composite, 3, 3) == Color.FromRgb(225, 215, 205), "colour changes the vector paint, not its base style, bounds or the original image");
            controls["Opacity"].Slider.Value = 0;
            Check(At(editor.Composite, 30, 30) == Color.FromRgb(225, 215, 205) && rectangle.Opacity == 1,
                "colour opacity can reach zero without changing the element-style opacity");
            reset.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Check(At(editor.Composite, 30, 30) == Colors.Red && !reset.IsEnabled, "reset restores the selected vector's original look");

            editor.SelectElements(new Annotation[] { text });
            editor.SetAdjust(new ImageAdjust(Hue: 120));
            _ = editor.Composite;
            Check(text.Text == "Editable" && text.TextColor != text.Color, "graded text remains editable text");
            var tonedText = text.TextColor;
            editor.SelectElements(new Annotation[] { text, pasted });
            controls["Brightness"].Slider.Value = 16;
            _ = editor.Composite;
            Check(canvas.Items.OfType<TextAnnotation>().Single().TextColor != tonedText && pasted.Adjust is { Brightness: 16, Hue: 0 } &&
                source.Adjust is { Brightness: 0, Invert: true }, "one slider affects a mixed selection and does not copy the first layer's hue or touch the base");
            editor.UndoStep();
            Check(canvas.Items.OfType<TextAnnotation>().Single().TextColor == tonedText && canvas.Items.OfType<ImageAnnotation>().Last().Adjust == null,
                "one undo restores both targets while preserving an earlier text grade");
            editor.RedoStep();
            var graded = canvas.Items.OfType<TextAnnotation>().Single();
            Check(graded.Text == "Editable" && graded.TextColor != tonedText, "redo restores the adjustment without flattening text");

            var history = new AnnotationHistory();
            history.Checkpoint(canvas.Items);
            var full = editor.Composite;
            var state = new PinArchiveState(new PinSnapshot(full, ImageOps.Blank(120, 90), canvas.Items, 0, 0, 1, 1), history);
            var directory = Path.GetDirectoryName(AppConfig.ConfigPath)!;
            var archive = PinArchive.Create(state, Path.Combine(directory, "colour-v3.markpin")).Restore();
            Check(archive.Snapshot.Annotations.OfType<TextAnnotation>().Single().TextColor == graded.TextColor,
                "pin archives retain the editable paint grade");
            archive.History.Undo(archive.Snapshot.Annotations);
            Check(archive.Snapshot.Annotations.OfType<TextAnnotation>().Single().TextColor == graded.TextColor,
                "lazy pin undo snapshots also retain the paint grade");
            var createOld = typeof(PinArchive).GetMethod("Create", BindingFlags.Static | BindingFlags.NonPublic, null,
                new[] { typeof(PinArchiveState), typeof(string), typeof(int) }, null)!;
            var old = ((PinArchive)createOld.Invoke(null, new object[] { state, Path.Combine(directory, "colour-v2.markpin"), 2 })!).Restore();
            var oldText = old.Snapshot.Annotations.OfType<TextAnnotation>().Single();
            Check(oldText.TextColor == oldText.Color && old.Snapshot.Annotations.OfType<ImageAnnotation>().First().IsInitialImage,
                "v2 archives still load their styles and original-image identity without colour metadata");
        }
        finally
        {
            editor.CloseWithoutAsking();
            config.LockOriginalImage = oldLock;
        }
        Console.WriteLine("ALL PASS");
    }

    static Color At(BitmapSource bitmap, int x, int y)
    {
        var p = new byte[4];
        new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0).CopyPixels(new Int32Rect(x, y, 1, 1), p, 4, 0);
        return Color.FromArgb(p[3], p[2], p[1], p[0]);
    }

    static T Field<T>(object target, string name)
    {
        for (var t = target.GetType(); t != null; t = t.BaseType)
            if (t.GetField(name, Any) is { } f) return (T)f.GetValue(target);
        throw new MissingFieldException(name);
    }

    static void Check(bool result, string detail)
    {
        if (!result) throw new InvalidOperationException(detail);
        Console.WriteLine("PASS " + detail);
    }
}
