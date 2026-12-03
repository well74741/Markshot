using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Markshot.Core;
using Markshot.UI;

static class QuickTrayTest
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static readonly Assembly AppAssembly = typeof(FloatButtonWindow).Assembly;
    private static readonly Type TrayWindow = AppAssembly.GetType("Markshot.UI.FloatQuickTrayWindow")!;
    private static int _fail;

    private static object Call(object obj, string name, params object[] args) => obj.GetType().GetMethods(Any)
        .Single(m => m.Name == name && m.GetParameters().Length == args.Length).Invoke(obj, args);
    private static T Field<T>(object obj, string name) => (T)obj.GetType().GetField(name, Any)!.GetValue(obj);
    private static T Prop<T>(object obj, string name) => (T)obj.GetType().GetProperty(name, Any)!.GetValue(obj);
    private static Rect CenteredFace(Rect anchor, Rect work, int count, double dpi, out Rect hit, out bool down)
    {
        var result = TrayWindow.GetMethod("PlaceAt", Any)!.Invoke(null, new object[] { anchor, work, count, new DpiScale(dpi, dpi), 1.3, 24d });
        hit = Prop<Rect>(result, "Hit");
        down = Prop<bool>(result, "Down");
        return Prop<Rect>(result, "Face");
    }
    private static void Check(bool ok, string assertion)
    {
        Console.WriteLine((ok ? "PASS " : "FAIL ") + assertion);
        if (!ok) _fail++;
    }

    private static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static void LayoutCases()
    {
        var work = new Rect(-2560, -240, 2560, 1360);
        var anchor = new Rect(-872, 830, 70, 70);
        foreach (var dpi in new[] { 1.0, 1.25, 1.5, 2.0 })
        {
            var plate = CenteredFace(anchor, work, 10, dpi, out var hit, out var down);
            Check(!down && work.Contains(plate) && Math.Abs((plate.Left + plate.Width / 2) - (anchor.Left + anchor.Width / 2)) <= 0.5
                && plate.Bottom < anchor.Top && hit.Bottom == anchor.Top + 1,
                $"10 shortcuts above a negative-origin monitor, centered with an unbroken hover gap at {dpi:P0} DPI");
        }
        anchor.Y = work.Top + 6;
        var nearTop = CenteredFace(anchor, work, 10, 1.5, out var downHit, out var opensDown);
        Check(opensDown && nearTop.Top > anchor.Bottom && downHit.Top == anchor.Bottom - 1 && work.Contains(nearTop),
            "near the top edge the same centered plate opens below, with the same hover gap");
        var shortWork = new Rect(-1440, -30, 1440, 410);
        var limited = CenteredFace(new Rect(-840, 170, 90, 90), shortWork, 10, 2, out _, out var downLimited);
        Check(!downLimited && shortWork.Contains(limited) && limited.Height < 200,
            "an unusually short work area shrinks the column in the roomier direction, without overlap");
    }

    private static void Runtime(AppConfig config)
    {
        var work = System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
        config.FloatButtonX = work.Left + work.Width * 3 / 4;
        config.FloatButtonY = work.Bottom - work.Height / 4;
        var window = new FloatButtonWindow(config, _ => { }, () => { }, () => { })
        {
            ShowActivated = false, Opacity = 0, FullscreenOverride = () => false, PointerOnItOverride = () => false
        };
        window.Show();
        try
        {
            Pump(150);
            var tray = Field<object>(window, "_quickTray");
            Field<Canvas>(tray, "_root").Opacity = 0; // don't cover the user's desktop; still layout a real HWND
            var anchor = (Rect)Call(window, "MainPixelBounds");
            var pointType = AppAssembly.GetType("Markshot.Core.Native+POINT")!;
            object At(double x, double y)
            {
                var point = Activator.CreateInstance(pointType)!;
                pointType.GetField("X", Any)!.SetValue(point, (int)x);
                pointType.GetField("Y", Any)!.SetValue(point, (int)y);
                return point;
            }
            var outside = At(work.Left + 1, work.Top + 1);
            // A far-away sampled pointer never becomes a placement coordinate.
            Call(window, "CheckHover", false, false, outside);
            Call(window, "Hover", true);
            var visual = Field<Border>(tray, "_plate");
            var native = Field<HwndSource>(tray, "_source");
            var handle = native.Handle;
            var placedBeforeRendering = Prop<Rect>(tray, "PixelBounds");
            Check(visual.Opacity < 0.01 && placedBeforeRendering.Contains(Prop<Rect>(tray, "FaceBounds")),
                "the first tray surface is blank and at its final screen position before the animation's first frame");
            Pump(150);
            var nativeBounds = Prop<Rect>(tray, "PixelBounds");
            var face = Prop<Rect>(tray, "FaceBounds");
            var drawn = new Rect(visual.PointToScreen(new Point(0, 0)), visual.PointToScreen(new Point(visual.ActualWidth, visual.ActualHeight)));
            Check(window.IsExpanded && Prop<bool>(tray, "IsOpen") && nativeBounds.Contains(face),
                "both menus open; the actual native tray window contains its face");
            Check(anchor == (Rect)Call(window, "MainPixelBounds") && face.Bottom < anchor.Top &&
                Math.Abs(face.Left + face.Width / 2 - anchor.Left - anchor.Width / 2) <= 0.5 &&
                Math.Abs(face.Left - drawn.Left) <= 1 && Math.Abs(face.Top - drawn.Top) <= 1 && Math.Abs(face.Bottom - drawn.Bottom) <= 1,
                $"the drawn plate is above and centered on the unmoved main icon ({drawn}; anchor {anchor})");
            Check(GetWindowLongW(native.Handle, -20) is var style && (style & 0x08000080) == 0x08000080,
                "native tray is non-activating and does not add a taskbar window");
            var shadowPoint = new IntPtr(unchecked((ushort)(int)(anchor.Left + anchor.Width / 2) | ((int)(anchor.Top + 3) << 16)));
            Check(SendMessageW(native.Handle, 0x0084, IntPtr.Zero, shadowPoint).ToInt64() == -1,
                "the tray shadow does not intercept hits on the main icon");
            Call(window, "CheckHover", false, false, At(face.Left + face.Width / 2, anchor.Top - 2));
            Check(window.IsExpanded && Prop<bool>(tray, "IsOpen") && Field<bool>(window, "_checkingMouseHandoff"),
                "the hover gap keeps both menus open and checks for a fast exit before the tray receives mouse input");
            Call(window, "CheckHover", true, false, outside);
            Check(window.IsExpanded && Prop<bool>(tray, "IsOpen"), "the horizontal row also keeps both menus open");
            Call(window, "CheckHover", false, false, outside);
            Check(!window.IsExpanded && !Prop<bool>(tray, "IsOpen") && Prop<bool>(window, "Folding") && IsWindowVisible(native.Handle),
                "leaving the group starts the same animated fold on both panes");
            Pump(160);
            Check(!Prop<bool>(window, "Folding") && IsWindowVisible(handle) && visual.Visibility == Visibility.Hidden &&
                visual.Opacity == 0 && !Field<Canvas>(tray, "_root").IsHitTestVisible &&
                SendMessageW(handle, 0x0084, IntPtr.Zero, shadowPoint).ToInt64() == -1,
                "normal fold clears the tray's pixels and hit area without hiding its native surface");
            Call(window, "Hover", true);
            Check(ReferenceEquals(native, Field<HwndSource>(tray, "_source")) && visual.Opacity < 0.01,
                "opening again uses the same blank surface rather than re-showing an old frame");
            Pump(150);
            Call(window, "CheckHover", false, false, outside);
            Call(window, "Hover", true);
            Pump(25);
            Check(visual.Opacity > 0.85, $"returning during the fold continues from the current opacity ({visual.Opacity:F2})");
            Pump(135);
            Check(window.IsExpanded && Prop<bool>(tray, "IsOpen") && IsWindowVisible(handle),
                "quick reentry interrupts the old fold without hiding the reopened panes");

            var horizontalFace = (FrameworkElement)Field<Border>(window, "_plate").Child;
            Size HorizontalSize() => new Rect(horizontalFace.PointToScreen(new Point()),
                horizontalFace.PointToScreen(new Point(horizontalFace.ActualWidth, horizontalFace.ActualHeight))).Size;
            var horizontalSize = HorizontalSize();
            config.FloatIconSize = 1.5;
            window.ApplyLook();
            Pump(120);
            var scaledAnchor = (Rect)Call(window, "MainPixelBounds");
            var scaledVertical = Prop<Rect>(tray, "FaceBounds");
            var scaledHorizontal = HorizontalSize();
            Check(window.IsExpanded && Prop<bool>(tray, "IsOpen") &&
                Math.Abs(scaledHorizontal.Width - horizontalSize.Width * 1.5) <= 2 &&
                Math.Abs(scaledHorizontal.Height - horizontalSize.Height * 1.5) <= 2 &&
                Math.Abs(scaledVertical.Width - face.Width * 1.5) <= 2 && Math.Abs(scaledVertical.Height - face.Height * 1.5) <= 2,
                "icon sizing updates both menu plates while they are open");
            Check(Math.Abs(scaledAnchor.Left + scaledAnchor.Width / 2 - anchor.Left - anchor.Width / 2) <= 1 &&
                Math.Abs(scaledVertical.Left + scaledVertical.Width / 2 - scaledAnchor.Left - scaledAnchor.Width / 2) <= 1,
                "resizing keeps the icon fixed and the vertical menu centered on it");
            var previousUiScale = UiScale.Factor;
            var previousUiSize = previousUiScale switch { UiScale.Large => "Large", UiScale.Medium => "Medium", _ => "Small" };
            try
            {
                UiScale.Apply(previousUiSize == "Large" ? "Small" : "Large");
                Pump(120);
                var ratio = UiScale.Factor / previousUiScale;
                var resizedVertical = Prop<Rect>(tray, "FaceBounds");
                var resizedHorizontal = HorizontalSize();
                // Test the main icon's DIP size: rounding the two screen edges independently
                // can change the pixel width by a pixel when the larger pane is laid out beside it.
                Check(Math.Abs(resizedHorizontal.Width - scaledHorizontal.Width * ratio) <= 2 &&
                    Math.Abs(resizedVertical.Height - scaledVertical.Height * ratio) <= 2 &&
                    Field<Border>(window, "_main").Width == FloatButtonWindow.BaseSize * config.FloatIconSize,
                    $"the toolbar size factor applies to both menus without rescaling the main icon (horizontal {resizedHorizontal.Width:0.0}/{scaledHorizontal.Width * ratio:0.0}, vertical {resizedVertical.Height:0.0}/{scaledVertical.Height * ratio:0.0})");
            }
            finally { UiScale.Apply(previousUiSize); }
            config.FloatIconSize = 1;
            window.ApplyLook();
            Pump(120);
            Call(window, "PreviewShadow", (25d, "#101325", 0.6d));
            Pump(120);
            var effect = window.IconImage.Effect;
            Check(effect is DropShadowEffect { BlurRadius: 25, Color.B: 0x25 } &&
                ReferenceEquals(effect, Field<Border>(window, "_plate").Effect) && ReferenceEquals(effect, visual.Effect) &&
                anchor == (Rect)Call(window, "MainPixelBounds") && face == Prop<Rect>(tray, "FaceBounds"),
                "shadow parameters and preview are shared without moving either face");
            window.Suspend();
            Check(!Prop<bool>(tray, "IsOpen") && !window.IsExpanded && Field<HwndSource>(tray, "_source") == null && !IsWindowVisible(handle),
                "capture removes the native surface immediately so no old frame can reappear");
            window.Resume();
            Call(window, "MoveTo", window.Center.X, (double)work.Top + 4, true);
            Call(window, "Hover", true);
            Pump(150);
            var anchorAtTop = (Rect)Call(window, "MainPixelBounds");
            var lowerFace = Prop<Rect>(tray, "FaceBounds");
            var lowerDrawn = visual.PointToScreen(new Point(0, 0));
            Check(Prop<bool>(tray, "OpensDown") && lowerFace.Top > anchorAtTop.Bottom &&
                Math.Abs(lowerFace.Left + lowerFace.Width / 2 - anchorAtTop.Left - anchorAtTop.Width / 2) <= 0.5 &&
                Math.Abs(lowerDrawn.Y - lowerFace.Top) <= 1 && Math.Abs(lowerDrawn.X - lowerFace.Left) <= 1,
                "the real HWND reopens below a moved icon near the work area's top edge");

            var dragStart = window.Center;
            var trayStart = Prop<Rect>(tray, "PixelBounds");
            var oldSide = window.PanelOnLeft;
            var pointer = typeof(FloatButtonWindow).GetField("DragPointerOverride", Any)!;
            var originalPointer = pointer.GetValue(null);
            void SetWindowField(string name, object value) => window.GetType().GetField(name, Any)!.SetValue(window, value);
            var cursor = new Point(100 + work.Left + work.Width / 4 - dragStart.X, 117);
            try
            {
                pointer.SetValue(null, (Func<Point>)(() => cursor));
                SetWindowField("_pressCenter", (dragStart.X, dragStart.Y));
                SetWindowField("_pressPoint", At(100, 100));
                SetWindowField("_pressed", true);
                Call(window, "OnMainMove", window, new MouseEventArgs(Mouse.PrimaryDevice, 0));
                Check(Prop<bool>(window, "MoveWaiting") && Prop<bool>(window, "Folding") &&
                    !Prop<bool>(tray, "IsOpen") && visual.Visibility == Visibility.Visible && visual.HasAnimatedProperties,
                    "starting the icon drag starts both folds and queues the first move without waiting");
                Call(window, "ApplyPendingMove", null, EventArgs.Empty);
                var draggedTray = Prop<Rect>(tray, "PixelBounds");
                Check(draggedTray.Size == trayStart.Size &&
                    ((draggedTray.Location - trayStart.Location) - (window.Center - dragStart)).Length <= 1,
                    "the vertical fold translates with the icon without resizing or recomputing the side");
                cursor += new Vector(12, 9);
                Call(window, "EndPress", false);
                var releasedTray = Prop<Rect>(tray, "PixelBounds");
                Check(((releasedTray.Location - trayStart.Location) - (window.Center - dragStart)).Length <= 1 && window.PanelOnLeft == oldSide,
                    "a quick release keeps both folding panes aligned at the final position, without flipping sides early");
                Pump(170);
                Check(!Prop<bool>(window, "Folding") && Field<HwndSource>(tray, "_source") == null && window.PanelOnLeft != oldSide,
                    "both panes finish their fold, then the next horizontal opening uses the new side");
            }
            finally { pointer.SetValue(null, originalPointer); }

            config.FloatMenuEnabled = false;
            Call(window, "RefreshQuickTray");
            Call(window, "Hover", true);
            Check(!window.IsExpanded && Prop<bool>(tray, "IsOpen"), "switching off the horizontal menu leaves the vertical tray usable");
            config.QuickTrayEnabled = false;
            config.FloatMenuEnabled = true;
            Call(window, "RefreshQuickTray");
            Call(window, "Hover", true);
            Check(window.IsExpanded && Field<object>(window, "_quickTray") == null, "switching off the vertical tray preserves the horizontal menu");
        }
        finally { window.Close(); }
    }

    private static void CaptureSettingsRows(Grid layout)
    {
        // Render this settings section directly from WPF; no desktop screenshot or input.
        var width = (int)Math.Ceiling(layout.ActualWidth);
        var height = (int)Math.Ceiling(layout.ActualHeight);
        var visual = new DrawingVisual();
        using (var draw = visual.RenderOpen())
        {
            draw.DrawRectangle(Theme.Brush(0xFF222222), null, new Rect(0, 0, width + 24, height + 24));
            draw.DrawRectangle(new VisualBrush(layout) { Stretch = Stretch.None }, null, new Rect(12, 12, width, height));
        }
        var bitmap = new RenderTargetBitmap(width + 24, height + 24, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create("quicktray-settings.png");
        encoder.Save(file);
    }

    private static void Settings(string folder, string batch, string program, string link)
    {
        var config = new AppConfig { QuickTrayEntries = new() { new(folder), new(batch), new(program) } };
        config.Save();
        var window = new SettingsWindow(config);
        var row = (StackPanel)window.FindName("QuickTrayOccupiedSlots");
        var empty = (StackPanel)window.FindName("QuickTrayEmptySlots");
        var floatRow = (StackPanel)window.FindName("FloatActionsRow");
        var floatSwitch = (ToggleButton)window.FindName("FloatMenuSwitch");
        var shortcutSwitch = (ToggleButton)window.FindName("QuickTraySwitch");
        var settingsGrid = (Grid)floatSwitch.Parent;
        string LabelFor(ToggleButton toggle) => settingsGrid.Children.OfType<TextBlock>()
            .Single(label => Grid.GetColumn(label) == 0 && Grid.GetRow(label) == Grid.GetRow(toggle)).Text;
        IEnumerable<string> Paths() => row.Children.OfType<FrameworkElement>().Select(child => (string)child.Tag);
        Grid Tile(int index) => (Grid)row.Children[index];
        static Border Plate(Grid tile) => (Border)tile.Children[0];
        Image Icon(int index) => (Image)Plate(Tile(index)).Child;
        var asked = false;
        var answer = window.GetType().GetField("AskOverride", Any)!;
        answer.SetValue(window, (Func<int>)(() => { asked = true; return 1; }));
        try
        {
            var autoStart = (ToggleButton)window.FindName("AutoStartCheck");
            var autoStartRow = (Panel)autoStart.Parent;
            var appearance = (Grid)autoStartRow.Parent;
            var hint = appearance.Children.OfType<TextBlock>().Single(label => label.Text.StartsWith("选择后即时预览", StringComparison.Ordinal));
            Check(autoStart is not CheckBox && ReferenceEquals(autoStart.Style, window.FindResource("Switch")) &&
                autoStart.LayoutTransform is ScaleTransform { ScaleX: 0.85, ScaleY: 0.85 } &&
                Grid.GetRow(autoStartRow) > Grid.GetRow(hint) &&
                appearance.Children.OfType<TextBlock>().Any(label => label.Text == "开机自启" && Grid.GetRow(label) == Grid.GetRow(autoStartRow)),
                "Windows startup uses a compact standard switch below the Appearance preview hint");
            var startup = autoStart.IsChecked;
            autoStart.IsChecked = startup != true; // exercise the draft only; never use the real startup writer in this suite
            Check(window.HasUnsavedChanges, "switching startup requires saving settings");
            autoStart.IsChecked = startup;
            Check(LabelFor(floatSwitch) == "悬浮按钮" && LabelFor(shortcutSwitch) == "快捷方式" &&
                ReferenceEquals(shortcutSwitch.Parent, settingsGrid) && Grid.GetColumn(floatSwitch) == 2 && Grid.GetColumn(shortcutSwitch) == 2 &&
                settingsGrid.Children.OfType<ToggleButton>().Count() == 2,
                "both settings labels are visible on the left, with one aligned total switch per row on the right");
            Check(floatRow.Orientation == Orientation.Horizontal && floatRow.Children.OfType<Border>().Count(tile => tile.Width == 28) == 7,
                "floating actions keep the original 28-DIP tiles without individual toggle controls");
            Check(row.Orientation == Orientation.Horizontal && empty.Orientation == Orientation.Horizontal &&
                row.Children.Count == 3 && empty.Children.Count == 7 && !empty.IsEnabled &&
                row.Children.OfType<Grid>().Concat(empty.Children.OfType<Grid>()).All(tile => tile.Width == 28) &&
                empty.Children.OfType<Grid>().All(tile => Plate(tile).Child == null && tile.ContextMenu == null),
                "quick shortcuts use the matching horizontal row of ten slots, with inert empty slots");
            Check(ReferenceEquals(row.Parent, empty.Parent) && Panel.GetZIndex(row) > Panel.GetZIndex(empty),
                "dragged shortcut tiles paint above the empty-slot panel when the two overlap");
            // Available card width near the settings window's minimum, including room for the page scrollbar.
            settingsGrid.Measure(new Size(416, double.PositiveInfinity));
            settingsGrid.Arrange(new Rect(0, 0, 416, settingsGrid.DesiredSize.Height));
            var last = (FrameworkElement)empty.Children[^1];
            var slotEnd = last.TranslatePoint(new Point(last.ActualWidth, 0), settingsGrid).X;
            var switchStart = shortcutSwitch.TranslatePoint(new Point(0, 0), settingsGrid).X;
            Check(slotEnd <= switchStart && switchStart + shortcutSwitch.ActualWidth <= settingsGrid.ActualWidth &&
                Math.Abs(floatSwitch.TranslatePoint(new Point(0, 0), settingsGrid).X - switchStart) < 0.5,
                "all ten slots fit before the aligned right-side switches at the minimum card width");
            CaptureSettingsRows(settingsGrid);
            Check(Icon(0).Source is BitmapSource && Icon(1).Source is BitmapSource && Icon(2).Source is BitmapSource,
                "folder, bat and exe use Windows shell icons");
            var data = new DataObject(DataFormats.FileDrop, new[] { batch, link, folder });
            Check((bool)Call(window, "AddQuickTrayDrop", data) && row.Children.Count == 4 && empty.Children.Count == 6 &&
                Icon(3).Source is BitmapSource, "external FileDrop accepts a real lnk, ignores duplicates and retrieves its icon");
            ((MenuItem)Tile(1).ContextMenu!.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(Paths().SequenceEqual(new[] { folder, program, link }) && empty.Children.Count == 7,
                "removing a middle shortcut compacts the settings slots");
            // Drive the settings row's horizontal drag, without capturing the user's mouse.
            row.Measure(new Size(double.PositiveInfinity, 28));
            row.Arrange(new Rect(0, 0, row.DesiredSize.Width, 28));
            var rows = row.Children.OfType<FrameworkElement>().ToArray();
            var reorder = Field<ReorderBehavior>(window, "_quickTrayReorder");
            void Set(string name, object value) => reorder.GetType().GetField(name, Any)!.SetValue(reorder, value);
            Set("_slots", rows.Select(item => (item, item.TranslatePoint(new Point(0, 0), row).X, item.ActualWidth)).ToList());
            Set("_from", 2);
            Set("_target", 2);
            Set("_pressPoint", new Point(70, 14));
            Set("_dragging", true);
            Call(reorder, "MoveDrag", new Point(8, 14)); // cross the first tile's midpoint
            Call(reorder, "EndDrag", true);
            Check(Paths().SequenceEqual(new[] { link, folder, program }) && empty.Children.Count == 7,
                "horizontal settings drop moves one occupied item, not a copy or a blank slot");
            Call(window, "SyncQuickTrayOrder", (object)new[] { program, folder, program, batch });
            Check(Paths().SequenceEqual(new[] { link, program, folder }) && window.HasUnsavedChanges &&
                config.QuickTrayEntries.Select(x => x.Path).SequenceEqual(new[] { folder, batch, program }),
                "live reorder only updates known draft slots, once each, and is not persisted");
            window.Close();
            Check(asked && AppConfig.Load().QuickTrayEntries.Select(x => x.Path).SequenceEqual(new[] { folder, batch, program }),
                "closing an unsaved reorder asks and discard leaves saved order unchanged");
        }
        finally { if (window.IsVisible) window.Close(); }

        var saved = new SettingsWindow(config);
        ((ToggleButton)saved.FindName("QuickTraySwitch")).IsChecked = true;
        ((ToggleButton)saved.FindName("FloatMenuSwitch")).IsChecked = false;
        Call(saved, "SyncQuickTrayOrder", (object)new[] { program, batch, folder });
        var savedRow = (Panel)saved.FindName("QuickTrayOccupiedSlots");
        var first = (Grid)savedRow.Children[0];
        first.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
        Check(((Image)Plate(first).Child).Opacity < 1 && saved.HasUnsavedChanges && !config.QuickTrayEnabled && config.FloatMenuEnabled,
            "clicking the occupied icon dims it; both total switches and slot visibility stay in the draft before saving");
        Call(saved, "Save_Click", saved, new RoutedEventArgs());
        Check(!saved.HasUnsavedChanges && config.QuickTrayEnabled && !config.FloatMenuEnabled &&
            config.QuickTrayEntries.SequenceEqual(new[] { new QuickTrayEntry(program, false), new QuickTrayEntry(batch), new QuickTrayEntry(folder) }),
            "save applies both independent switches, enabled states and order");
        saved.Close();
    }

    private static void MenuTogglePreview(string folder)
    {
        var work = System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
        var config = new AppConfig
        {
            FloatMenuEnabled = true, QuickTrayEnabled = true, QuickTrayEntries = new() { new(folder) },
            FloatButtonX = work.Right - 90, FloatButtonY = work.Bottom - 90,
        };
        config.Save();
        var desktop = new FloatButtonWindow(config, _ => { }, () => { }, () => { }) { Opacity = 0, FullscreenOverride = () => false };
        desktop.Show();
        void Hover()
        {
            if (Field<object>(desktop, "_quickTray") is { } tray) Field<Canvas>(tray, "_root").Opacity = 0;
            Call(desktop, "Hover", true);
        }
        bool ShortcutsOpen() => Field<object>(desktop, "_quickTray") is { } tray && Prop<bool>(tray, "IsOpen");
        SettingsWindow OpenSettings()
        {
            var settings = new SettingsWindow(config);
            Action<bool, bool> preview = (horizontal, shortcuts) => Call(desktop, "PreviewMenuVisibility", horizontal, shortcuts);
            settings.GetType().GetEvent("MenuVisibilityChanged", Any)!.GetAddMethod(nonPublic: true)!.Invoke(settings, new object[] { preview });
            settings.SavedChanges += () => { config.Save(); Call(desktop, "RefreshQuickTray"); };
            settings.Closed += (_, _) => Call(desktop, "RefreshQuickTray");
            return settings;
        }

        try
        {
            Pump(140);
            Hover();
            var settings = OpenSettings();
            var horizontal = (ToggleButton)settings.FindName("FloatMenuSwitch");
            var shortcuts = (ToggleButton)settings.FindName("QuickTraySwitch");
            horizontal.IsChecked = false;
            Check(!desktop.IsExpanded && ShortcutsOpen(), "turning the horizontal switch off immediately hides only its pane");
            Hover();
            Check(!desktop.IsExpanded && ShortcutsOpen(), "hover still uses the unsaved horizontal switch while settings is open");
            horizontal.IsChecked = true;
            Hover();
            Check(desktop.IsExpanded && ShortcutsOpen(), "turning the horizontal switch back on previews it on the next hover");
            shortcuts.IsChecked = false;
            Hover();
            Check(desktop.IsExpanded && !ShortcutsOpen(), "turning the shortcut switch off leaves the horizontal pane enabled");
            shortcuts.IsChecked = true;
            Hover();
            Check(desktop.IsExpanded && ShortcutsOpen(), "turning the shortcut switch back on previews it on the next hover");
            shortcuts.IsChecked = false;
            horizontal.IsChecked = false;
            Hover();
            Check(!desktop.IsExpanded && !ShortcutsOpen(), "both switches off means hovering never opens either pane");
            config.Save(); // e.g. the main icon was dragged and its position was saved while settings was open
            var onDisk = AppConfig.Load();
            Check(settings.HasUnsavedChanges && onDisk.FloatMenuEnabled && onDisk.QuickTrayEnabled, "other config writes cannot persist the switch preview");
            settings.Close(); // the test harness answers 不保存
            Hover();
            Check(desktop.IsExpanded && ShortcutsOpen(), "discarding settings restores both saved hover switches");

            var saved = OpenSettings();
            ((ToggleButton)saved.FindName("FloatMenuSwitch")).IsChecked = false;
            Call(saved, "Save_Click", saved, new RoutedEventArgs());
            saved.Close();
            Hover();
            onDisk = AppConfig.Load();
            Check(!desktop.IsExpanded && ShortcutsOpen() && !onDisk.FloatMenuEnabled && onDisk.QuickTrayEnabled,
                "saving keeps the previewed switches after the settings window closes");
        }
        finally { desktop.Close(); }
    }

    internal static void Run()
    {
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown; // scenarios close and reopen independent windows
        var root = Path.Combine(Path.GetDirectoryName(AppConfig.PathOverride)!, "quicktray");
        var folder = Path.Combine(root, "a folder");
        Directory.CreateDirectory(folder);
        var batch = Path.Combine(root, "test.bat");
        File.WriteAllText(batch, "@rem not executed\r\n");
        var program = Path.Combine(Environment.SystemDirectory, "notepad.exe");
        var link = Path.Combine(root, "example.lnk");
        var shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        var shortcut = shell.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { link })!;
        shortcut.GetType().InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, new object[] { program });
        shortcut.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
        Marshal.FinalReleaseComObject(shortcut);
        Marshal.FinalReleaseComObject(shell);
        LayoutCases();
        Runtime(new AppConfig { QuickTrayEnabled = true, QuickTrayEntries = new List<QuickTrayEntry> { new(folder), new(batch), new(program, false) } });
        Settings(folder, batch, program, link);
        MenuTogglePreview(folder);
        Console.WriteLine(_fail == 0 ? "ALL PASS" : $"{_fail} FAILED");
    }

    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int GetWindowLongW(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageW(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);
}
