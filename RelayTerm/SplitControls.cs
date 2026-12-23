using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace RelayTerm;

public partial class MainWindow
{
    private int capacity = 1;
    private bool customOrder;
    private bool applyingPaneOrder;
    private readonly Dictionary<int, PaneLayout> layouts =
        PaneLayout.Presets.GroupBy(p => p.Count).ToDictionary(g => g.Key, g => g.First());
    private PaneLayout? appliedLayout;

    // Keep the requested split ready for new tabs, without leaving empty cells.
    private PaneLayout CurrentLayout => layouts[Math.Max(1, visible.Count)];

    private void RefreshSplitButton()
    {
        var layout = layouts[capacity];
        SplitIcon.Child = layout.Preview();
        SplitButton.ToolTip = $"화면 분할 선택 · 현재 {layout.Label}";
        AutomationProperties.SetName(SplitButton, $"화면 분할 선택, 현재 {layout.Label}");
        SingleMode.IsChecked = capacity == 1;
        TwoMode.IsChecked = capacity == 2;
        ThreeMode.IsChecked = capacity == 3;
        FourMode.IsChecked = capacity == 4;
    }

    private void LayoutClick(object sender, RoutedEventArgs e) =>
        ChooseLayout(layouts[int.Parse((string)((MenuItem)sender).Tag)]);

    private void ChooseLayout(PaneLayout layout)
    {
        capacity = layout.Count;
        layouts[capacity] = layout;
        RefreshSplitButton();
        ArrangePanes();
        active?.Terminal.FocusTerminal();
    }

    private MenuItem LayoutChoice(PaneLayout layout, string label, bool selected)
    {
        var item = new MenuItem
        {
            IsChecked = selected,
            Header = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { layout.Preview(), new TextBlock { Text = label, Margin = new Thickness(10, 0, 0, 0) } }
            }
        };
        AutomationProperties.SetName(item, label);
        item.Click += (_, _) => ChooseLayout(layout);
        return item;
    }

    private static void OpenLayoutMenu(Button button, ContextMenu menu)
    {
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        button.ContextMenu = menu;
        menu.Closed += (_, _) => button.ContextMenu = null;
        menu.IsOpen = true;
    }

    private void ShowSplitMenu(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        foreach (var layout in layouts.Values.OrderBy(p => p.Count))
            menu.Items.Add(LayoutChoice(layout, layout.Label, capacity == layout.Count));
        OpenLayoutMenu(SplitButton, menu);
    }

    private void ShowPresetMenu(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        foreach (var group in PaneLayout.Presets.Where(p => p.Count > 1).GroupBy(p => p.Count))
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            foreach (var preset in group)
                menu.Items.Add(LayoutChoice(preset, $"{preset.Label} · {preset.Name}", layouts[capacity].Cells == preset.Cells));
        }
        menu.Items.Add(new Separator());
        var reset = new MenuItem { Header = "탭 순서로 정렬", IsChecked = !customOrder, IsEnabled = customOrder };
        reset.Click += (_, _) =>
        {
            customOrder = false;
            ArrangePanes();
            active?.Terminal.FocusTerminal();
        };
        menu.Items.Add(reset);
        OpenLayoutMenu(PresetButton, menu);
    }

    private void EditLayout(object sender, RoutedEventArgs e)
    {
        if (visible.Count < 2) return;
        var original = visible.ToArray();
        var choices = original.Concat(tabs.Where(t => !visible.Contains(t))).ToArray();
        var editor = new SplitEditor(CurrentLayout, choices.Select(t => t.Name).ToArray()) { Owner = this };
        if (editor.ShowDialog() == true && visible.SequenceEqual(original))
        {
            var order = editor.Order.Select(i => choices[i]).ToArray();
            if (order.All(tabs.Contains))
            {
                layouts[visible.Count] = editor.Result;
                RefreshSplitButton();
                ApplyPaneOrder(order);
                return;
            }
        }
        active?.Terminal.FocusTerminal();
    }

    private void ApplyPaneOrder(Tab[] order)
    {
        // Keep the active session unless it was replaced. In that case follow its slot.
        int slot = active == null ? -1 : visible.IndexOf(active);
        var next = active != null && order.Contains(active) ? active : order[Math.Max(0, slot)];
        if (!visible.SequenceEqual(order)) customOrder = true;
        visible.Clear();
        visible.AddRange(order);
        // Hiding a focused native terminal can synchronously activate a sibling.
        // Finish arranging the frames before accepting native focus changes again.
        applyingPaneOrder = true;
        try
        {
            Select(next, false);
            Screen.UpdateLayout();
            next.Terminal.FocusTerminal();
        }
        finally { applyingPaneOrder = false; }
    }
}
