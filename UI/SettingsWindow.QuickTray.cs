using System.Windows.Automation;

namespace Markshot.UI;

public partial class SettingsWindow
{
    private List<QuickTrayEntry> _quickTrayDraft = new();
    private ReorderBehavior? _quickTrayReorder;

    internal (bool Horizontal, bool Shortcuts) MenuVisibility => (FloatMenuSwitch.IsChecked == true, QuickTraySwitch.IsChecked == true);
    internal event Action<bool, bool>? MenuVisibilityChanged;

    private void InitQuickTray()
    {
        QuickTraySwitch.IsChecked = _config.QuickTrayEnabled;
        foreach (var toggle in new[] { FloatMenuSwitch, QuickTraySwitch })
        {
            toggle.Checked += PreviewMenuVisibility;
            toggle.Unchecked += PreviewMenuVisibility;
        }
        _quickTrayDraft = QuickTray.Normalize(_config.QuickTrayEntries);
        var reorder = new ReorderBehavior(QuickTrayOccupiedSlots);
        _quickTrayReorder = reorder;
        reorder.Reordered += order => _quickTrayDraft = QuickTray.Reorder(_quickTrayDraft, order);
        RenderQuickTraySlots();
    }

    private void PreviewMenuVisibility(object sender, RoutedEventArgs e)
    {
        var (horizontal, shortcuts) = MenuVisibility;
        MenuVisibilityChanged?.Invoke(horizontal, shortcuts);
    }

    /// <summary>Merge an order from the open tray without replacing draft entries or committing settings.</summary>
    internal void SyncQuickTrayOrder(IReadOnlyList<string> order)
    {
        var merged = QuickTray.Reorder(_quickTrayDraft, order);
        if (!_quickTrayDraft.SequenceEqual(merged))
        {
            _quickTrayDraft = merged;
            RenderQuickTraySlots();
        }
    }

    private void RenderQuickTraySlots()
    {
        _quickTrayReorder?.Cancel();
        QuickTrayOccupiedSlots.Children.Clear();
        QuickTrayEmptySlots.Children.Clear();
        foreach (var entry in _quickTrayDraft)
        {
            QuickTrayOccupiedSlots.Children.Add(BuildQuickTraySlot(entry));
        }

        for (var i = _quickTrayDraft.Count; i < QuickTray.Capacity; i++)
        {
            QuickTrayEmptySlots.Children.Add(BuildQuickTraySlot(null));
        }
    }

    private Grid BuildQuickTraySlot(QuickTrayEntry? entry)
    {
        // Include the gap in the item's width so neighbours slide by one full slot.
        var item = new Grid { Width = Tile, Height = Tile, Tag = entry?.Path };
        var plate = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(2)
        };
        Theme.Bind(plate, Border.BackgroundProperty, entry is null ? 0xFF1B1B1B : 0xFF2C2C2C);
        Theme.Bind(plate, Border.BorderBrushProperty, 0x1FFFFFFF);
        item.Children.Add(plate);
        if (entry is null)
        {
            return item;
        }

        var path = entry.Path;
        var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var label = string.IsNullOrEmpty(name) ? path : name;
        AutomationProperties.SetName(item, label);
        item.Background = Brushes.Transparent;
        item.Cursor = Cursors.Hand;
        item.ToolTip = path + "\n单击显示 / 隐藏，长按拖动排序，右键移除";
        item.MouseEnter += (_, _) => Theme.Bind(plate, Border.BackgroundProperty, 0xFF3A3A3A);
        item.MouseLeave += (_, _) => Theme.Bind(plate, Border.BackgroundProperty, 0xFF2C2C2C);

        var icon = new Image
        {
            Source = QuickTray.Icon(path), Width = 18, Height = 18, Opacity = entry.Enabled ? 1 : 0.4
        };
        plate.Child = icon;
        item.MouseLeftButtonUp += (_, _) =>
        {
            if (_quickTrayReorder is { JustDragged: true } or { IsDragging: true })
            {
                return;
            }

            var index = _quickTrayDraft.FindIndex(candidate => string.Equals(candidate.Path, path, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                var enabled = !_quickTrayDraft[index].Enabled;
                _quickTrayDraft[index] = _quickTrayDraft[index] with { Enabled = enabled };
                icon.Opacity = enabled ? 1 : 0.4;
            }
        };

        var remove = new MenuItem { Header = "移除" };
        remove.Click += (_, _) =>
        {
            _quickTrayDraft.RemoveAll(candidate => string.Equals(candidate.Path, path, StringComparison.OrdinalIgnoreCase));
            RenderQuickTraySlots();
        };
        item.ContextMenu = new ContextMenu { Items = { remove } };
        return item;
    }

    private string[] QuickTrayDropPaths(IDataObject data)
    {
        if (_quickTrayDraft.Count >= QuickTray.Capacity)
        {
            return Array.Empty<string>();
        }

        var known = _quickTrayDraft.Select(entry => entry.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return QuickTray.FromDrop(data).Where(known.Add).Take(QuickTray.Capacity - _quickTrayDraft.Count).ToArray();
    }

    internal bool AddQuickTrayDrop(IDataObject data)
    {
        var paths = QuickTrayDropPaths(data);
        if (paths.Length == 0)
        {
            return false;
        }

        _quickTrayDraft.AddRange(paths.Select(path => new QuickTrayEntry(path)));
        RenderQuickTraySlots();
        return true;
    }

    private void QuickTray_DragOver(object sender, DragEventArgs e)
    {
        // Inspect paths only on drop; Explorer can send repeated DragOver events for paths on slow drives.
        var canDrop = (e.AllowedEffects & DragDropEffects.Copy) != 0 && _quickTrayDraft.Count < QuickTray.Capacity
            && e.Data.GetDataPresent(DataFormats.FileDrop, autoConvert: false);
        e.Effects = canDrop ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void QuickTray_Drop(object sender, DragEventArgs e)
    {
        e.Effects = (e.AllowedEffects & DragDropEffects.Copy) != 0 && AddQuickTrayDrop(e.Data)
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }
}
