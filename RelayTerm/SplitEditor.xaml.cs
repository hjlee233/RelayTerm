using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace RelayTerm;

internal partial class SplitEditor : Window
{
    private readonly string[] names;
    private readonly Button[] tiles;
    private int? selected;
    private int? dropTarget;
    // Slots first, followed by the off-screen tabs. An exchange always keeps each tab exactly once.
    private readonly int[] positions;
    internal IEnumerable<int> Order => positions.Take(Result.Count);
    internal PaneLayout Result { get; private set; }

    internal SplitEditor(PaneLayout layout, string[] names)
    {
        InitializeComponent();
        Result = layout;
        this.names = names;
        positions = Enumerable.Range(0, names.Length).ToArray();
        tiles = new Button[names.Length];
        if (names.Length > layout.Count)
        {
            HiddenSection.Visibility = Visibility.Visible;
            HiddenLabel.Text = $"숨겨진 세션  {names.Length - layout.Count}";
            PreviewGrid.Height = Math.Clamp(SystemParameters.WorkArea.Height - 310, 210, 280);
        }
        layout.Configure(PreviewGrid);
        foreach (var column in PreviewGrid.ColumnDefinitions) column.MinWidth = 115;
        foreach (var row in PreviewGrid.RowDefinitions) row.MinHeight = 65;
        foreach (int index in positions)
        {
            bool hidden = index >= layout.Count;
            var tile = tiles[index] = new Button
            {
                Margin = hidden ? new Thickness(0, 0, 6, 3) : new Thickness(4),
                Padding = hidden ? new Thickness(10, 6, 10, 6) : new Thickness(6),
                Content = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis }
            };
            if (hidden)
            {
                tile.MaxWidth = 200;
                HiddenTabs.Children.Add(tile);
            }
            else
            {
                layout.Cells[index].Place(tile);
                PreviewGrid.Children.Add(tile);
            }
            tile.Click += (_, _) => Pick(index);
            // Button captures the pointer on press. A release over a different tile
            // swaps the preview only, without starting a file drag over a native terminal.
            tile.PreviewMouseMove += (_, e) =>
            {
                if (!tile.IsMouseCaptured) return;
                var target = DropTarget(index, e.GetPosition(PreviewGrid));
                if (target == dropTarget) return;
                dropTarget = target;
                RefreshTiles();
            };
            tile.LostMouseCapture += (_, _) =>
            {
                if (dropTarget == null) return;
                dropTarget = null;
                RefreshTiles();
            };
            tile.PreviewMouseLeftButtonUp += (_, e) =>
            {
                if (tile.IsMouseCaptured) DropSession(index, e.GetPosition(PreviewGrid));
            };
        }
        foreach (var cell in layout.Cells)
        {
            int right = cell.Column + cell.ColumnSpan, bottom = cell.Row + cell.RowSpan;
            if (right < layout.Widths.Length)
                AddHandle(new PaneCell(cell.Row, right - 1, cell.RowSpan), true);
            if (bottom < layout.Heights.Length)
                AddHandle(new PaneCell(bottom - 1, cell.Column, 1, cell.ColumnSpan), false);
        }
        RefreshTiles();
    }

    private void ScrollHidden(object sender, MouseWheelEventArgs e)
    {
        if (HiddenScroll.ScrollableWidth <= 0) return;
        HiddenScroll.ScrollToHorizontalOffset(HiddenScroll.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    private int? DropTarget(int source, Point point)
    {
        for (int i = 0; i < Result.Count; ++i)
            if (i != source && new Rect(tiles[i].RenderSize).Contains(PreviewGrid.TranslatePoint(point, tiles[i])))
                return i;
        return null;
    }

    internal void DropSession(int source, Point point)
    {
        if (DropTarget(source, point) is int target) Swap(source, target);
    }

    private void AddHandle(PaneCell cell, bool vertical)
    {
        var handle = new GridSplitter
        {
            ResizeBehavior = GridResizeBehavior.CurrentAndNext,
            ResizeDirection = vertical ? GridResizeDirection.Columns : GridResizeDirection.Rows,
            HorizontalAlignment = vertical ? HorizontalAlignment.Right : HorizontalAlignment.Stretch,
            VerticalAlignment = vertical ? VerticalAlignment.Stretch : VerticalAlignment.Bottom,
            Margin = vertical ? new Thickness(0, 5, -2, 5) : new Thickness(5, 0, 5, -2)
        };
        if (vertical) handle.Width = 5;
        else handle.Height = 5;
        handle.SetResourceReference(BackgroundProperty, "Line");
        AutomationProperties.SetName(handle, vertical ? "너비 조절" : "높이 조절");
        cell.Place(handle);
        PreviewGrid.Children.Add(handle);
    }

    private void RefreshTiles()
    {
        for (int i = 0; i < tiles.Length; ++i)
        {
            var tile = tiles[i];
            string name = names[positions[i]];
            ((TextBlock)tile.Content).Text = name;
            tile.ToolTip = name;
            AutomationProperties.SetName(tile, i < Result.Count ? $"{i + 1}번 칸, {name}" : $"숨겨진 세션, {name}");
            bool highlighted = (dropTarget ?? selected) == i;
            tile.SetResourceReference(BackgroundProperty, highlighted ? "Selection" : "PaneHead");
            tile.SetResourceReference(ForegroundProperty, highlighted ? "SelectedInk" : "Ink");
            tile.SetResourceReference(BorderBrushProperty, highlighted ? "Teal" : "Line");
        }
    }

    private void Pick(int index)
    {
        if (selected is int from && (from < Result.Count || index < Result.Count)) Swap(from, index);
        else
        {
            selected = selected == index ? null : index;
            RefreshTiles();
        }
    }

    private void Swap(int from, int to)
    {
        (positions[from], positions[to]) = (positions[to], positions[from]);
        selected = null;
        RefreshTiles();
    }

    private void ResetSizes(object sender, RoutedEventArgs e)
    {
        foreach (var column in PreviewGrid.ColumnDefinitions) column.Width = new GridLength(1, GridUnitType.Star);
        foreach (var row in PreviewGrid.RowDefinitions) row.Height = new GridLength(1, GridUnitType.Star);
    }

    private void Apply(object sender, RoutedEventArgs e)
    {
        Result = Result with
        {
            Widths = PreviewGrid.ColumnDefinitions.Select(c => c.Width.Value).ToArray(),
            Heights = PreviewGrid.RowDefinitions.Select(r => r.Height.Value).ToArray()
        };
        DialogResult = true;
    }
}
