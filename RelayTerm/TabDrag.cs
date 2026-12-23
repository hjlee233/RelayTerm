using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace RelayTerm;

public partial class MainWindow
{
    private sealed class TabDrag(Tab tab, Point down, double grip)
    {
        public Tab Tab { get; } = tab;
        public Point Down { get; } = down;
        public double Grip { get; } = grip;
        public bool Moving { get; set; }
        public int Destination { get; set; } = -1;
        public Tab? Pane { get; set; }
    }

    private TabDrag? tabDrag;
    private readonly DispatcherTimer tabPan = new() { Interval = TimeSpan.FromMilliseconds(32) };

    private void EnableTabDrag(Tab tab)
    {
        var header = tab.Header;
        // Bubble after the close button handles its own press.
        header.MouseLeftButtonDown += (_, e) =>
        {
            if (closingTabs || tabDrag != null) return;
            e.Handled = true;
            BeginTabDrag(tab, e.GetPosition(TabScroll));
        };
        header.MouseMove += (_, e) =>
        {
            if (tabDrag?.Tab != tab) return;
            if (e.LeftButton != MouseButtonState.Pressed) CancelTabDrag();
            else TrackTabDrag(e.GetPosition(TabScroll));
        };
        header.MouseLeftButtonUp += (_, e) =>
        {
            if (tabDrag?.Tab != tab) return;
            e.Handled = true;
            FinishTabDrag(e.GetPosition(TabScroll));
        };
        header.LostMouseCapture += (_, _) =>
        {
            if (tabDrag?.Tab == tab && !header.IsMouseCaptured) CancelTabDrag();
        };
    }

    private void BeginTabDrag(Tab tab, Point point)
    {
        if (!tab.Header.CaptureMouse()) return;
        var grip = point.X + TabScroll.HorizontalOffset - VisualTreeHelper.GetOffset(tab.Header).X;
        tabDrag = new TabDrag(tab, point, grip);
    }

    private int PanDirection(Point point)
    {
        if (point.X < 26 && TabScroll.HorizontalOffset > 0) return -1;
        if (point.X > TabScroll.ActualWidth - 26 && TabScroll.HorizontalOffset < TabScroll.ScrollableWidth) return 1;
        return 0;
    }

    private void PanTabs(object? sender, EventArgs e)
    {
        if (tabDrag == null || Mouse.LeftButton != MouseButtonState.Pressed) { CancelTabDrag(); return; }
        ScrollDuringDrag(Mouse.GetPosition(TabScroll));
    }

    private void ScrollDuringDrag(Point point)
    {
        TabScroll.ScrollToHorizontalOffset(TabScroll.HorizontalOffset + PanDirection(point) * 16);
        TrackTabDrag(point);
    }

    private void TrackTabDrag(Point point)
    {
        if (tabDrag is not { } drag) return;
        var header = drag.Tab.Header;
        if (!drag.Moving)
        {
            if (Math.Abs(point.X - drag.Down.X) < SystemParameters.MinimumHorizontalDragDistance &&
                (visible.Count < 2 || point.Y < TabScroll.ActualHeight ||
                 Math.Abs(point.Y - drag.Down.Y) < SystemParameters.MinimumVerticalDragDistance)) return;
            drag.Moving = true;
            header.Opacity = 0.85;
            Panel.SetZIndex(header, 1);
            ToolTipService.SetIsEnabled(header, false);
            tabPan.Tick += PanTabs;
        }
        // Native terminal HWNDs cover the WPF surface. Use captured coordinates against
        // the actual frame bounds so the whole pane accepts a tab without an OLE file drop.
        var target = visible.Count > 1 && point.Y >= TabScroll.ActualHeight
            ? visible.FirstOrDefault(t => t != drag.Tab && t.Frame.IsVisible &&
                new Rect(t.Frame.RenderSize).Contains(TabScroll.TranslatePoint(point, t.Frame)))
            : null;
        if (target != drag.Pane)
        {
            var previous = drag.Pane;
            drag.Pane = target;
            if (previous != null) UpdatePaneDecoration(previous);
            if (target != null) UpdatePaneDecoration(target);
        }
        if (point.Y < -16 || point.Y >= TabScroll.ActualHeight)
        {
            if (drag.Destination >= 0) ClearTabOffsets();
            drag.Destination = -1;
            header.Cursor = target == null ? Cursors.No : Cursors.SizeAll;
            tabPan.Stop();
            return;
        }
        header.Cursor = Cursors.SizeWE;
        if (PanDirection(point) != 0) tabPan.Start();
        else tabPan.Stop();

        // Render offsets preview the drop. Hit tests use untransformed layout positions.
        double x = Math.Clamp(point.X, 0, TabScroll.ActualWidth) + TabScroll.HorizontalOffset;
        int from = tabs.IndexOf(drag.Tab);
        int to = 0;
        foreach (var tab in tabs)
            if (tab != drag.Tab && x >= VisualTreeHelper.GetOffset(tab.Header).X + tab.Header.ActualWidth / 2) to++;
        drag.Destination = to;
        double width = header.ActualWidth;
        double left = Math.Clamp(x - drag.Grip, 0, Math.Max(0, Strip.ActualWidth - width));
        for (int i = 0; i < tabs.Count; i++)
        {
            var row = tabs[i].Header;
            double shift = i == from ? left - VisualTreeHelper.GetOffset(row).X :
                i > from && i <= to ? -width : i < from && i >= to ? width : 0;
            if (row.RenderTransform is TranslateTransform offset && !offset.IsFrozen) offset.X = shift;
            else if (shift != 0) row.RenderTransform = new TranslateTransform(shift, 0);
        }
    }

    private void ClearTabOffsets()
    {
        foreach (var tab in tabs) tab.Header.ClearValue(RenderTransformProperty);
    }

    private void CancelTabDrag()
    {
        if (tabDrag is not { } drag) return;
        tabDrag = null;
        if (drag.Pane != null) UpdatePaneDecoration(drag.Pane);
        var header = drag.Tab.Header;
        if (drag.Moving)
        {
            tabPan.Stop();
            tabPan.Tick -= PanTabs;
            ClearTabOffsets();
            header.ClearValue(OpacityProperty);
            header.ClearValue(Panel.ZIndexProperty);
            header.ClearValue(ToolTipService.IsEnabledProperty);
            header.Cursor = Cursors.Hand;
        }
        if (header.IsMouseCaptured) header.ReleaseMouseCapture();
    }

    private void FinishTabDrag(Point point)
    {
        if (tabDrag is not { } drag) return;
        TrackTabDrag(point);
        CancelTabDrag();
        int from = tabs.IndexOf(drag.Tab);
        if (closingTabs || from < 0) return;
        if (!drag.Moving)
        {
            if (point.Y >= 0 && point.Y <= TabScroll.ActualHeight) Select(drag.Tab);
            return;
        }
        if (drag.Pane != null)
        {
            var order = visible.ToArray();
            int target = visible.IndexOf(drag.Pane);
            if (target < 0 || order.Length < 2) return;
            int source = visible.IndexOf(drag.Tab);
            if (source >= 0) order[source] = drag.Pane;
            order[target] = drag.Tab;
            ApplyPaneOrder(order);
            return;
        }
        int to = drag.Destination;
        if (to < 0 || to == from) return;
        // Keep the live terminal instances and focus while updating automatic pane order.
        tabs.RemoveAt(from);
        tabs.Insert(to, drag.Tab);
        Strip.Children.RemoveAt(from);
        Strip.Children.Insert(to, drag.Tab.Header);
        ArrangePanes();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (tabDrag == null && tabs.Contains(drag.Tab)) drag.Tab.Header.BringIntoView();
        });
    }
}
