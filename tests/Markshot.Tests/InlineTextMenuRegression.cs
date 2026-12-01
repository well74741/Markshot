using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Markshot.Annotations;
using Markshot.UI;

static class InlineTextMenuRegression
{
    private static int _fail;

    public static void Run()
    {
        var box = new TextBox { Style = (Style)Application.Current.Resources["InlineTextBox"] };
        var commands = new[] { ApplicationCommands.Cut, ApplicationCommands.Copy, ApplicationCommands.Paste };
        var queried = new HashSet<ICommand>();
        // Verify command routing without letting WPF query or change the system clipboard.
        CommandManager.AddPreviewCanExecuteHandler(box, (_, e) =>
        {
            queried.Add(e.Command);
            e.CanExecute = true;
            e.Handled = true;
        });

        var canvas = new AnnotationEditor { Scale = 1 };
        var layer = new Canvas();
        layer.Children.Add(canvas);
        layer.Children.Add(box);
        var editor = new InlineTextEditor(box, canvas);
        var menu = box.ContextMenu ?? throw new InvalidOperationException("Inline editor has no scoped context menu.");
        var window = new Window
        {
            Content = layer, Width = 400, Height = 240, Left = -3000, Top = -3000,
            ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None
        };
        window.Show();
        try
        {
            editor.Begin(new TextAnnotation { Text = "Sample", Position = new Point(20, 20), FontSize = 80 }, false, selectAll: true);
            menu.PlacementTarget = box;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
            menu.Dispatcher.Invoke(() => menu.UpdateLayout(), DispatcherPriority.Loaded);

            var items = menu.Items.OfType<MenuItem>().ToArray();
            Check(items.Length == commands.Length && menu.Items.Count == items.Length &&
                  items.Select(item => item.Command).SequenceEqual(commands), "inline menu offers Cut, Copy, Paste in order");
            Check(items.All(item => ReferenceEquals(item.CommandTarget, box) && item.IsEnabled) &&
                  commands.All(command => queried.Contains(command)), "menu commands route to the inline textbox");
            Check(items.All(item => Equals(item.Header, ((RoutedUICommand)item.Command).Text) &&
                                    !string.IsNullOrWhiteSpace(item.InputGestureText)), "menu uses native labels and shortcuts");
            Check(menu.IsOpen && TextBlock.GetLineHeight(box) > 75 &&
                  items.All(item => item.FontSize == 12 && item.ActualHeight is > 16 and < 36),
                  "large annotation line height does not stretch the menu rows");
        }
        finally
        {
            menu.IsOpen = false;
            window.Close();
        }

        Console.WriteLine(_fail == 0 ? "ALL PASS" : $"{_fail} FAILED");
    }

    private static void Check(bool ok, string what)
    {
        Console.WriteLine((ok ? "PASS " : "FAIL ") + what);
        if (!ok) _fail++;
    }
}
