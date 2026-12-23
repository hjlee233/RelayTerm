using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using RelayTerm;

internal static partial class TabTests
{
    private static Border Frame(object tab) => (Border)tab.GetType().GetProperty("Frame", Flags).GetValue(tab);
    private static object[] PaneOrder() => TabOrder().Where(t => Frame(t).Visibility == Visibility.Visible)
        .OrderBy(t => Grid.GetRow(Frame(t))).ThenBy(t => Grid.GetColumn(Frame(t))).ToArray();

    private static void InspectSplitEditor(Action<SplitEditor> inspect)
    {
        var task = window.Dispatcher.InvokeAsync(() =>
        {
            var dialog = window.OwnedWindows.OfType<SplitEditor>().Single();
            try { inspect(dialog); }
            finally { if (dialog.IsVisible) dialog.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        try
        {
            Find<Button>("EditLayoutButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!task.Task.IsCompleted) throw new InvalidOperationException("Expected a split editor");
            task.Task.GetAwaiter().GetResult();
        }
        finally { task.Abort(); }
    }

    private static void CheckSplitReplacement()
    {
        var tabs = TabOrder();
        var active = Field(window, "active");
        var live = Panes;
        var scroll = Find<ScrollViewer>("TabScroll");
        static void Mode(string name) => Find<MenuItem>(name).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static Point Center(FrameworkElement source, FrameworkElement target) =>
            source.TranslatePoint(new Point(source.ActualWidth / 2, source.ActualHeight / 2), target);
        void DragTo(int tab, int slot, bool cancel = false)
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            var before = PaneOrder();
            var previousActive = Field(window, "active");
            var frame = Frame(before[slot]);
            var caption = (TextBlock)before[slot].GetType().GetProperty("Caption", Flags).GetValue(before[slot]);
            var start = Center(Headers[tab], scroll);
            var end = Center(frame, scroll);
            if (slot == 0 && tab == 1) end.X = start.X; // A straight downward drag must also start.
            Call("BeginTabDrag", tabs[tab], start);
            Call("TrackTabDrag", end);
            Check(caption.Text.StartsWith("여기에 놓기") && PaneOrder().SequenceEqual(before),
                "drag over terminal previews target without replacing it");
            if (cancel) Call("CancelTabDrag");
            else Call("FinishTabDrag", end);
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var expected = !cancel && before[slot] == previousActive && !before.Contains(tabs[tab])
                ? tabs[tab] : previousActive;
            Check(Field(window, "active") == expected,
                $"focus after drag {tab} to {slot}, prior {Array.IndexOf(tabs, previousActive)}, expected {Array.IndexOf(tabs, expected)}, actual {Array.IndexOf(tabs, Field(window, "active"))}");
            Check(!caption.Text.StartsWith("여기에 놓기") && !Headers[tab].IsMouseCaptured &&
                  TabOrder().SequenceEqual(tabs) && Panes.SequenceEqual(live) && live.All(p => p.IsRunning),
                "pane drag clears preview and preserves tab order and running sessions");
        }

        Mode("SingleMode");
        Call("Select", tabs[0], false);
        Mode("TwoMode");
        var overflow = new SplitEditor(PaneLayout.Presets.First(p => p.Count == 2),
            Enumerable.Range(1, 12).Select(id => $"{id}  long-session-name-that-needs-trimming").ToArray()) { Owner = window };
        try
        {
            overflow.Show();
            overflow.UpdateLayout();
            overflow.HiddenScroll.ScrollToRightEnd();
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            CaptureSettings((FrameworkElement)overflow.Content, "HiddenOverflow");
            Check(overflow.HiddenTabs.Children.Count == 10 &&
                  overflow.HiddenTabs.Children.OfType<Button>().All(b => b.ActualWidth is > 0 and <= 201),
                "long hidden names stay bounded");
            Check(overflow.HiddenScroll.HorizontalOffset > 0 && overflow.HiddenScroll.ComputedHorizontalScrollBarVisibility == Visibility.Visible,
                $"many hidden tabs scroll horizontally (viewport {overflow.HiddenScroll.ViewportWidth}, extent {overflow.HiddenScroll.ExtentWidth})");
        }
        finally { overflow.Close(); }
        InspectSplitEditor(dialog =>
        {
            var hidden = dialog.HiddenTabs.Children.OfType<Button>().Single();
            var tile = dialog.PreviewGrid.Children.OfType<Button>().First();
            string old = (string)tile.ToolTip, next = (string)hidden.ToolTip;
            Check(dialog.HiddenSection.IsVisible && old != next, "three tabs in two panes expose one hidden session");
            CaptureSettings((FrameworkElement)dialog.Content, "HiddenSessions");
            Click(hidden);
            Click(tile);
            Check(dialog.Order.SequenceEqual([2, 1]) && (string)hidden.ToolTip == old && (string)tile.ToolTip == next,
                "two clicks exchange the preview and hidden list");
            dialog.DropSession(2, new Point(-1, -1));
            Check(dialog.Order.SequenceEqual([2, 1]), "editor ignores a drop outside the preview");
        });
        Check(PaneOrder().SequenceEqual(tabs.Take(2)) && Field(window, "active") == tabs[0],
            "cancel keeps the original active pane and hidden tab");
        InspectSplitEditor(dialog =>
        {
            var tile = dialog.PreviewGrid.Children.OfType<Button>().First();
            dialog.DropSession(2, Center(tile, dialog.PreviewGrid));
            Click(dialog.ApplyButton);
        });
        Check(PaneOrder().SequenceEqual([tabs[2], tabs[1]]) && Field(window, "active") == tabs[2] &&
              ((Array)Call("Targets")).Cast<object>().SequenceEqual([tabs[2]]),
            "applying hidden tab replacement retargets the active slot and command scope");
        DragTo(0, 1, cancel: true);
        Check(PaneOrder().SequenceEqual([tabs[2], tabs[1]]), "cancel direct drop preserves panes");
        DragTo(0, 1);
        Check(PaneOrder().SequenceEqual([tabs[2], tabs[0]]) && Field(window, "active") == tabs[2],
            "drop into inactive slot keeps current session");
        DragTo(1, 0);
        Check(PaneOrder().SequenceEqual([tabs[1], tabs[0]]) && Field(window, "active") == tabs[1],
            "drop into active slot follows replacement");
        DragTo(0, 0);
        Check(PaneOrder().SequenceEqual(tabs.Take(2)) && Field(window, "active") == tabs[1],
            "visible tab drop swaps panes and keeps active session");
        Mode("ThreeMode");
        InspectSplitEditor(dialog => Check(dialog.HiddenSection.Visibility == Visibility.Collapsed,
            "no hidden section when all tabs are visible"));
        Mode("SingleMode");
        Call("Select", active, false);
    }

    private static void CheckSplitControls()
    {
        var split = Find<Button>("SplitButton");
        var preset = Find<Button>("PresetButton");
        var edit = Find<Button>("EditLayoutButton");
        var toolbar = (StackPanel)split.Parent;
        var tabs = TabOrder();
        var active = Field(window, "active");
        var screen = Find<Grid>("Screen");
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static void Choose(Button button, string name)
        {
            Click(button);
            var menu = button.ContextMenu;
            var items = menu.Items.OfType<MenuItem>().ToArray();
            if (button.Name == "SplitButton")
            {
                Check(items.Select(AutomationProperties.GetName).SequenceEqual(["단일", "2분할", "3분할", "4분할"]) &&
                    items.Count(i => i.IsChecked) == 1, "split choices and current check mark");
            }
            var choice = items.Single(i => AutomationProperties.GetName(i) == name || i.Header as string == name);
            Check(menu.IsOpen && choice.IsEnabled, $"available split action {name}");
            CaptureSettings(menu, button.Name);
            menu.IsOpen = false;
            choice.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            window.UpdateLayout();
        }
        void Edit(bool apply) => InspectSplitEditor(dialog =>
        {
            var grid = dialog.PreviewGrid;
            var tiles = grid.Children.OfType<Button>().ToArray();
            Click(tiles[0]);
            Click(tiles[2]);
            var divider = grid.Children.OfType<GridSplitter>().Single(s => s.ResizeDirection == GridResizeDirection.Columns);
            divider.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
            divider.RaiseEvent(new DragDeltaEventArgs(65, 0) { RoutedEvent = Thumb.DragDeltaEvent });
            divider.RaiseEvent(new DragCompletedEventArgs(65, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
            grid.UpdateLayout();
            Check(grid.ColumnDefinitions[0].ActualWidth > grid.ColumnDefinitions[1].ActualWidth + 100,
                "dragging the divider resizes both preview columns");
            Check(dialog.Order.SequenceEqual([2, 1, 0]) && PaneOrder().SequenceEqual(tabs.Take(3)),
                "editor keeps preview changes separate from live terminals");
            CaptureSettings((FrameworkElement)dialog.Content, "SplitEditor");
            if (apply) Click(dialog.ApplyButton);
        });

        Check(toolbar.Children.Cast<Button>().SequenceEqual([split, preset, edit]) && !edit.IsEnabled &&
              Find<MenuItem>("SingleMode").IsChecked && PaneOrder().Length == 1, "compact three-button toolbar starts single");
        Call("Select", tabs[1], false);
        Choose(split, "2분할");
        Check(PaneOrder().SequenceEqual(tabs.Take(2)) && Field(window, "active") == tabs[1] &&
              screen.ColumnDefinitions.Count == 2, "second active tab stays on the right");
        Choose(preset, "2분할 · 상하");
        Check(screen.ColumnDefinitions.Count == 1 && screen.RowDefinitions.Count == 2, "vertical two-pane preset");
        Choose(preset, "2분할 · 좌우");
        Choose(split, "3분할");
        Check(Find<MenuItem>("ThreeMode").IsChecked && Grid.GetColumnSpan(Frame(tabs[2])) == 2, "three-pane default");
        Choose(preset, "3분할 · 왼쪽 크게");
        Check(Grid.GetRowSpan(Frame(tabs[0])) == 2 && Grid.GetColumnSpan(Frame(tabs[2])) == 1,
            "change preset resets old spans");
        // Render just the group at its own origin, excluding the quick-connect field.
        var group = (Border)toolbar.Parent;
        var snapshot = new Border { Background = new VisualBrush(group) };
        snapshot.Measure(group.RenderSize);
        snapshot.Arrange(new Rect(group.RenderSize));
        CaptureSettings(snapshot, "SplitToolbar");
        Edit(false);
        Check(PaneOrder().SequenceEqual(tabs.Take(3)) && screen.ColumnDefinitions[0].Width.Value == 1,
            "cancel leaves order and proportions intact");
        Edit(true);
        Call("Select", tabs[0], false);
        window.UpdateLayout();
        Check(PaneOrder().SequenceEqual(tabs.Take(3).Reverse()) && screen.ColumnDefinitions[0].ActualWidth >
              screen.ColumnDefinitions[1].ActualWidth * 1.4 &&
              TabOrder().SequenceEqual(tabs) && Panes.All(p => p.IsRunning), "manual layout survives focus change");
        Call("Select", tabs[3], false);
        Check(PaneOrder().SequenceEqual([tabs[2], tabs[1], tabs[3]]), "hidden tab replaces only the active manual slot");
        Call("Select", tabs[0], false);
        Choose(preset, "탭 순서로 정렬");
        Check(PaneOrder().SequenceEqual(tabs.Take(3)), "reset manual order");
        Call("Select", tabs[3], false);
        Check(PaneOrder().SequenceEqual(tabs.Skip(1)), "automatic order includes the newly selected hidden tab");
        Call("Select", tabs[0], false);
        Choose(split, "4분할");
        Check(PaneOrder().SequenceEqual(tabs) && tabs.All(t => Grid.GetRowSpan(Frame(t)) == 1 &&
            Grid.GetColumnSpan(Frame(t)) == 1), "four-pane grid resets row spans");
        Choose(split, "3분할");
        Check(screen.ColumnDefinitions[0].ActualWidth > screen.ColumnDefinitions[1].ActualWidth * 1.4,
            "edited proportions survive changing the split count");
        Call("Select", active, false);
        Choose(split, "단일");
        Check(PaneOrder().Single() == active && !edit.IsEnabled, "return to single keeps active session");
    }
}
