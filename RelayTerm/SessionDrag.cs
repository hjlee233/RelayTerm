using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace RelayTerm;

public partial class MainWindow
{
    private sealed record SessionDrag(TreeViewItem Row, Point Down, object[] Items, string Status)
    {
        public bool Moving { get; set; }
    }

    private SessionDrag? sessionDrag;
    private readonly DispatcherTimer sessionPan = new() { Interval = TimeSpan.FromMilliseconds(80) };

    private void EnableSessionDrag()
    {
        Sessions.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount != 1 || Keyboard.Modifiers != ModifierKeys.None) return;
            var point = e.GetPosition(Sessions);
            if (SessionRowAt(point, true)?.TemplatedParent is not TreeViewItem row) return;
            if (BeginSessionDrag(row, point)) e.Handled = true;
        };
        Sessions.PreviewMouseMove += (_, e) =>
        {
            if (sessionDrag == null) return;
            if (e.LeftButton != MouseButtonState.Pressed) CancelSessionDrag();
            else TrackSessionDrag(e.GetPosition(Sessions));
        };
        Sessions.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (sessionDrag == null) return;
            e.Handled = true;
            FinishSessionDrag(e.GetPosition(Sessions));
        };
        Sessions.LostMouseCapture += (_, _) => { if (!Sessions.IsMouseCaptured) CancelSessionDrag(); };
        Deactivated += (_, _) => CancelSessionDrag();
        sessionPan.Tick += (_, _) =>
        {
            if (Mouse.LeftButton != MouseButtonState.Pressed) { CancelSessionDrag(); return; }
            var point = Mouse.GetPosition(Sessions);
            if (point.X < 0 || point.X >= Sessions.ActualWidth || point.Y < 0 || point.Y >= Sessions.ActualHeight) return;
            if (FindScrollViewer(Sessions) is not { } scroll) return;
            if (point.Y < 18 && scroll.VerticalOffset > 0) scroll.LineUp();
            else if (point.Y > Sessions.ActualHeight - 18 && scroll.VerticalOffset < scroll.ScrollableHeight) scroll.LineDown();
            else return;
            scroll.UpdateLayout();
            TrackSessionDrag(point);
        };
    }

    // The item itself includes its expanded subtree. Only its template's header is a row.
    private Border? SessionRowAt(Point point, bool starting)
    {
        for (var hit = Sessions.InputHitTest(point) as Visual; hit != null && hit != Sessions;
             hit = VisualTreeHelper.GetParent(hit) as Visual)
        {
            if (starting && hit is ToggleButton) return null;
            if (hit is Border { Name: "Row", TemplatedParent: TreeViewItem } row) return row;
        }
        return null;
    }

    private bool BeginSessionDrag(TreeViewItem row, Point point)
    {
        if (!Sessions.CaptureMouse()) return false;
        // Defer collapsing a multi-selection until a click is released without dragging.
        bool group = picked.Count > 1 && picked.Contains(row);
        if (!group)
        {
            row.IsSelected = true;
            row.Focus();
            SelectOne(row);
        }
        sessionDrag = new(row, point, group ? SelectedProfiles().Cast<object>().ToArray() : [row.Tag], Status.Text);
        return true;
    }

    private SessionDrop? SessionDestination(Point point, out Rect marker)
    {
        marker = Rect.Empty;
        if (new Rect(SessionRootDrop.RenderSize).Contains(Sessions.TranslatePoint(point, SessionRootDrop)))
            return new("");
        if (!new Rect(Sessions.RenderSize).Contains(point)) return null;
        if (SessionRowAt(point, false) is not { TemplatedParent: TreeViewItem row } header)
        {
            // Only the space below the last branch is a root drop, never a scrollbar or indent.
            if (FindScrollViewer(Sessions) is not { } viewer ||
                viewer.Template.FindName("PART_ScrollContentPresenter", viewer) is not ScrollContentPresenter viewport ||
                !new Rect(viewport.RenderSize).Contains(Sessions.TranslatePoint(point, viewport))) return null;
            var last = (TreeViewItem)Sessions.Items[Sessions.Items.Count - 1];
            double bottom = last.TranslatePoint(new Point(0, last.ActualHeight), Sessions).Y;
            if (point.Y < bottom) return null;
            marker = new Rect(0, bottom, Sessions.ActualWidth, 2);
            return new("");
        }
        var top = header.TranslatePoint(new Point(), Sessions);
        double fraction = (point.Y - top.Y) / header.ActualHeight;
        double left = Math.Max(0, top.X);
        double width = Math.Max(0, Math.Min(Sessions.ActualWidth, top.X + header.ActualWidth) - left);
        if (row.Tag is string folder && fraction is >= 0.25 and <= 0.75)
        {
            marker = new Rect(left, top.Y, width, header.ActualHeight);
            return new(folder);
        }
        bool after = fraction >= 0.5;
        double y = after ? row.TranslatePoint(new Point(0, row.ActualHeight), Sessions).Y : top.Y;
        marker = new Rect(left, Math.Clamp(y - 1, 0, Math.Max(0, Sessions.ActualHeight - 2)), width, 2);
        return new(SessionDrop.ParentOf(row.Tag), row.Tag, after);
    }

    private SessionDrop? TrackSessionDrag(Point point)
    {
        if (sessionDrag is not { } drag) return null;
        if (!drag.Moving)
        {
            if (Math.Abs(point.X - drag.Down.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(point.Y - drag.Down.Y) < SystemParameters.MinimumVerticalDragDistance) return null;
            drag.Moving = true;
            SessionRootDrop.Visibility = Visibility.Visible;
            sessionPan.Start();
        }
        var drop = SessionDestination(point, out var marker);
        string? error = drop == null ? "목록 안의 위치를 선택하세요." : store.MoveError(drag.Items, drop);
        bool valid = error == null && drop != null;
        Sessions.Cursor = valid ? Cursors.SizeAll : Cursors.No;
        SessionRootDrop.BorderThickness = new Thickness(valid && marker.IsEmpty ? 3 : 1);
        SessionDropMark.Visibility = Shown(valid && !marker.IsEmpty);
        if (!valid || drop == null)
        {
            Status.Text = error;
            return null;
        }
        if (!marker.IsEmpty)
        {
            Canvas.SetLeft(SessionDropMark, marker.Left);
            Canvas.SetTop(SessionDropMark, marker.Top);
            SessionDropMark.Width = marker.Width;
            SessionDropMark.Height = marker.Height;
        }
        string target = drop.Parent.Length == 0 ? "최상위" : drop.Parent;
        string where = drop.Anchor == null ? "맨 아래" : drop.After ? "항목 뒤" : "항목 앞";
        Status.Text = $"이동  ·  {target}  ·  {where}  ·  Esc 취소";
        return drop;
    }

    private void CancelSessionDrag()
    {
        if (sessionDrag is not { } drag) return;
        sessionDrag = null;
        sessionPan.Stop();
        SessionRootDrop.Visibility = Visibility.Hidden;
        SessionDropMark.Visibility = Visibility.Collapsed;
        Sessions.ClearValue(CursorProperty);
        if (drag.Moving) Status.Text = drag.Status;
        if (Sessions.IsMouseCaptured) Sessions.ReleaseMouseCapture();
    }

    private void FinishSessionDrag(Point point)
    {
        if (sessionDrag is not { } drag) return;
        var drop = drag.Moving ? TrackSessionDrag(point) : null;
        CancelSessionDrag();
        if (!drag.Moving)
        {
            if (drag.Items.Length > 1) SetSelection([drag.Row], anchor = drag.Row, true);
            return;
        }
        if (drop == null) return;
        Dictionary<object, object> moved = [];
        if (!RunChange(() => moved = store.MoveItems(drag.Items, drop))) return;
        object Current(object old) => moved.GetValueOrDefault(old, old);
        // Keep live shells bound to the same saved SSH targets, including nested sessions.
        foreach (var tab in tabs)
            if (tab.StoredProfile is { } saved && moved.TryGetValue(saved, out var latest))
            {
                tab.StoredProfile = (Profile)latest;
                tab.Profile = tab.Profile with { Folder = tab.StoredProfile.Folder };
            }
        var focus = Current(drag.Row.Tag);
        foreach (var folder in folders) folder.Tag = Current(folder.Tag);
        if (beforeSearch != null)
            beforeSearch = beforeSearch with { Collapsed = beforeSearch.Collapsed.Select(f => (string)Current(f))
                .ToHashSet(StringComparer.OrdinalIgnoreCase) };
        RefreshAfterChange($"항목 {drag.Items.Length}개를 이동했습니다.", focus);
        if (Sessions.SelectedItem is TreeViewItem row)
        {
            row.Focus();
            if (drag.Items.Length > 1)
            {
                var selected = drag.Items.Select(Current).ToHashSet();
                SetSelection(SessionRows(Sessions.Items, false).Where(r => selected.Contains(r.Tag)), row, false);
            }
        }
    }
}
