using Avalonia;
using Avalonia.Controls;

namespace TapSale.Controls;

/// <summary>Tiles of one size in as many columns as fit: the width is shared, so a row always ends at the edge. One column with <see cref="MinTileWidth"/> infinite: a list.</summary>
internal sealed class TileGrid : Panel
{
    public double MinTileWidth { get; init; } = 200;

    public double Spacing { get; init; } = 12;

    /// <summary>Always this many columns (a keypad); 0: as many as fit.</summary>
    public int FixedColumns { get; init; }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 800 : availableSize.Width;
        var (_, tile) = Columns(width);
        var height = 0d;
        foreach (var child in Children)
        {
            child.Measure(new Size(tile, double.PositiveInfinity));
            height = Math.Max(height, child.DesiredSize.Height);
        }

        var rows = Rows(width);
        return new Size(width, rows == 0 ? 0 : rows * height + (rows - 1) * Spacing);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (columns, tile) = Columns(finalSize.Width);
        var height = Children.Count == 0 ? 0 : Children.Max(child => child.DesiredSize.Height);
        for (var index = 0; index < Children.Count; index++)
        {
            Children[index].Arrange(new Rect(index % columns * (tile + Spacing), index / columns * (height + Spacing), tile, height));
        }

        return finalSize;
    }

    private (int Columns, double Tile) Columns(double width)
    {
        var columns = FixedColumns > 0 ? FixedColumns : Math.Max(1, (int)((width + Spacing) / (MinTileWidth + Spacing)));
        // whole pixels: a width that is rounded up would push the last tile over the edge
        return (columns, Math.Max(0, Math.Floor((width - (columns - 1) * Spacing) / columns)));
    }

    private int Rows(double width)
    {
        var (columns, _) = Columns(width);
        return (Children.Count + columns - 1) / columns;
    }
}
