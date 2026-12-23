using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;

namespace RelayTerm;

internal readonly record struct PaneCell(int Row, int Column, int RowSpan = 1, int ColumnSpan = 1)
{
    public void Place(UIElement element)
    {
        Grid.SetRow(element, Row);
        Grid.SetColumn(element, Column);
        Grid.SetRowSpan(element, RowSpan);
        Grid.SetColumnSpan(element, ColumnSpan);
    }
}

// The toolbar, menus, editor and terminal grid all use the same reading order.
internal sealed record PaneLayout(string Name, double[] Widths, double[] Heights, params PaneCell[] Cells)
{
    public static readonly PaneLayout[] Presets =
    [
        new("단일", [1], [1], new PaneCell(0, 0)),
        new("좌우", [1, 1], [1], new(0, 0), new(0, 1)),
        new("상하", [1], [1, 1], new(0, 0), new(1, 0)),
        new("아래 크게", [1, 1], [1, 1], new(0, 0), new(0, 1), new(1, 0, 1, 2)),
        new("왼쪽 크게", [1, 1], [1, 1], new(0, 0, 2), new(0, 1), new(1, 1)),
        new("위 크게", [1, 1], [1, 1], new(0, 0, 1, 2), new(1, 0), new(1, 1)),
        new("세 열", [1, 1, 1], [1], new(0, 0), new(0, 1), new(0, 2)),
        new("바둑판", [1, 1], [1, 1], new(0, 0), new(0, 1), new(1, 0), new(1, 1)),
        new("왼쪽 크게", [1, 1], [1, 1, 1], new(0, 0, 3), new(0, 1), new(1, 1), new(2, 1)),
        new("위 크게", [1, 1, 1], [1, 1], new(0, 0, 1, 3), new(1, 0), new(1, 1), new(1, 2))
    ];

    public int Count => Cells.Length;
    public string Label => Count == 1 ? "단일" : $"{Count}분할";

    public void Configure(Grid grid)
    {
        grid.ColumnDefinitions.Clear();
        grid.RowDefinitions.Clear();
        foreach (double width in Widths)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width, GridUnitType.Star) });
        foreach (double height in Heights)
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(height, GridUnitType.Star) });
    }

    public Grid Preview()
    {
        var grid = new Grid { Width = 24, Height = 18, VerticalAlignment = VerticalAlignment.Center };
        Configure(grid);
        foreach (var cell in Cells)
        {
            var box = new Border { Margin = new Thickness(.5), BorderThickness = new Thickness(1) };
            box.SetBinding(Border.BorderBrushProperty, new Binding
            {
                RelativeSource = RelativeSource.Self, Path = new PropertyPath(TextElement.ForegroundProperty)
            });
            cell.Place(box);
            grid.Children.Add(box);
        }
        return grid;
    }
}
