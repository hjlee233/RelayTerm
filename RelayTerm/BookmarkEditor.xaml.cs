using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace RelayTerm;

internal partial class BookmarkEditor : UserControl
{
    private readonly ObservableCollection<SftpBookmark> items = [];
    private Point? down;
    private int source = -1;

    public BookmarkEditor()
    {
        InitializeComponent();
        List.ItemsSource = items;
        UpdateButtons();
    }

    internal void LoadItems(IEnumerable<SftpBookmark> marks)
    {
        items.Clear();
        foreach (var mark in marks) items.Add(mark);
        Select(0);
    }

    internal SftpBookmark[] Snapshot() => [.. items];
    internal void FocusList() => List.Focus();

    private void Select(int index)
    {
        List.SelectedIndex = Math.Min(index, items.Count - 1);
        if (List.SelectedItem != null) List.ScrollIntoView(List.SelectedItem);
        UpdateButtons();
    }

    private void Changed(object sender, SelectionChangedEventArgs e) => UpdateButtons();
    private void UpdateButtons()
    {
        int index = List.SelectedIndex;
        Count.Text = $"{items.Count}개";
        Empty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Modify.IsEnabled = Remove.IsEnabled = index >= 0;
        Up.IsEnabled = index > 0;
        Down.IsEnabled = index >= 0 && index < items.Count - 1;
    }

    private void ShowEditor(int index)
    {
        var dialog = new BookmarkDialog(Window.GetWindow(this), items, index);
        if (dialog.ShowDialog() != true) return;
        if (dialog.Result == null) items.RemoveAt(index);
        else if (index < 0) { index = items.Count; items.Add(dialog.Result); }
        else items[index] = dialog.Result;
        Select(index);
    }

    private void Add(object sender, RoutedEventArgs e) => ShowEditor(-1);
    private void Edit(object sender, RoutedEventArgs e) => ShowEditor(List.SelectedIndex);
    private void Delete(object sender, RoutedEventArgs e)
    {
        int index = List.SelectedIndex;
        if (index < 0) return;
        items.RemoveAt(index);
        Select(index);
    }
    private void ListKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && down != null) { e.Handled = true; CancelDrag(); return; }
        if (List.SelectedIndex < 0) return;
        if (e.Key == Key.Delete) { e.Handled = true; Delete(sender, e); }
        if (e.Key is Key.Enter or Key.F2) { e.Handled = true; Edit(sender, e); }
    }
    private void DoubleClick(object sender, MouseButtonEventArgs e)
    {
        int index = IndexAt(e.GetPosition(List));
        if (e.ChangedButton == MouseButton.Left && index >= 0)
        { e.Handled = true; ShowEditor(index); }
    }
    private void Move(int from, int to)
    {
        if (from < 0 || to < 0 || to >= items.Count || from == to) return;
        items.Move(from, to);
        Select(to);
    }
    private void MoveUp(object sender, RoutedEventArgs e) => Move(List.SelectedIndex, List.SelectedIndex - 1);
    private void MoveDown(object sender, RoutedEventArgs e) => Move(List.SelectedIndex, List.SelectedIndex + 1);
    private int IndexAt(Point p) => List.InputHitTest(p) is DependencyObject node &&
        ItemsControl.ContainerFromElement(List, node) is ListBoxItem item
        ? List.ItemContainerGenerator.IndexFromContainer(item) : -1;
    private void DragStart(object sender, MouseButtonEventArgs e)
    {
        var p = e.GetPosition(List);
        source = IndexAt(p);
        if (source < 0 || e.ClickCount != 1 || !List.CaptureMouse()) return;
        List.Focus();
        List.SelectedIndex = source;
        down = p;
        e.Handled = true;
    }
    private void DragMove(object sender, MouseEventArgs e)
    {
        if (down is not Point start) return;
        if (e.LeftButton != MouseButtonState.Pressed) { CancelDrag(); return; }
        var p = e.GetPosition(List);
        if (Math.Abs(start.Y - p.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        List.Cursor = Cursors.SizeNS;
        int target = IndexAt(p);
        if (target >= 0) List.SelectedIndex = target;
    }
    private void DragEnd(object sender, MouseButtonEventArgs e)
    {
        if (down == null) return;
        int target = List.Cursor == Cursors.SizeNS ? IndexAt(e.GetPosition(List)) : -1;
        CancelDrag();
        Move(source, target);
        e.Handled = true;
    }
    private void LostDrag(object sender, MouseEventArgs e) { if (!List.IsMouseCaptured) CancelDrag(); }
    private void CancelDrag()
    {
        if (down == null) return;
        down = null;
        List.ClearValue(CursorProperty);
        List.SelectedIndex = source;
        if (List.IsMouseCaptured) List.ReleaseMouseCapture();
    }
}
