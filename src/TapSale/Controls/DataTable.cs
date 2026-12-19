using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using MatDesktop;

namespace TapSale.Controls;

/// <summary>
/// A table in a card: a header row with the column names, then the rows (virtualised, a row is chosen by click or keys, a double click
/// or Enter opens it: <see cref="ItemActivated"/>). Columns have a width ("2*", "120") and a cell made by code; a right-aligned column
/// suits numbers. The toolbar above and the actions and pagination below belong to the page (<see cref="ListToolbar"/>,
/// <see cref="Pager"/>). An empty table says so in <see cref="EmptyText"/>. With <see cref="CanReorder"/> a row is dragged to another place or moved with Alt and
/// the arrow keys: <see cref="ItemMoved"/> says where to.
/// </summary>
public sealed class DataTable<T> : Border
    where T : class
{
    private readonly List<Column> _columns = [];
    private readonly Panel _body;
    private readonly Grid _header = new() { Margin = new Thickness(16, 10, 16, 10) };
    private readonly ListBox _list = new();
    private readonly Border _dropLine = new() { Height = 3, CornerRadius = new CornerRadius(1.5), IsVisible = false, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12, 0) };
    private Point? _pressedAt;
    private T? _pressed;
    private int? _dropIndex;
    private readonly TextBlock _empty = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20, 36), TextAlignment = TextAlignment.Center };

    public DataTable(string name)
    {
        this.Themed("MatCard");
        Padding = new Thickness(0);
        ClipToBounds = true;
        _list.Themed("MatList");
        _list.Padding = new Thickness(6, 4, 6, 6);
        _list.ItemContainerTheme = RowTheme();
        _list.ItemTemplate = new FuncDataTemplate<T>((item, _) => item is null ? new Panel() : Row(item), supportsRecycling: false);
        AutomationProperties.SetName(_list, name);
        _list.SelectionChanged += (_, _) => SelectionChanged?.Invoke(this, EventArgs.Empty);
        _list.DoubleTapped += (_, _) => Activate();
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _list.SelectedItem is not null)
            {
                e.Handled = true;
                Activate();
            }
        };
        _empty.Themed("MatText.Muted");
        EmptyText = MatLanguage.T("Keine Einträge.", "No entries.");

        var headerLine = Ui.Docked(new Border { Child = _header, BorderThickness = new Thickness(0, 0, 0, 1) }.Use(Border.BorderBrushProperty, "Mat.Border"), Dock.Top);
        headerLine.Use(Border.BackgroundProperty, "Mat.Surface2");
        _dropLine.Use(Border.BackgroundProperty, "Mat.Accent");
        _body = new Panel { Children = { _list, _empty, _dropLine } };
        _list.AddHandler(PointerPressedEvent, OnRowPressed, RoutingStrategies.Tunnel);
        _list.AddHandler(PointerMovedEvent, OnRowMoved, RoutingStrategies.Tunnel);
        _list.AddHandler(PointerReleasedEvent, OnRowReleased, RoutingStrategies.Tunnel);
        _list.AddHandler(KeyDownEvent, OnMoveKey, RoutingStrategies.Tunnel);
        _list.PointerCaptureLost += (_, _) => EndDrag();
        Child = new DockPanel { Children = { headerLine, _body } };
    }

    /// <summary>The chosen row changed.</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>A row was opened (double click, Enter).</summary>
    public event EventHandler<T>? ItemActivated;

    /// <summary>A row was moved: the item and the place it takes among the rows (0 = first).</summary>
    public event EventHandler<(T Item, int Index)>? ItemMoved;

    /// <summary>The rows can be put into another order.</summary>
    public bool CanReorder { get; set; }

    /// <summary>A row is in the hand right now.</summary>
    public bool IsDragging => _dropIndex is not null;

    public ListBox List => _list;

    public T? SelectedItem
    {
        get => _list.SelectedItem as T;
        set => _list.SelectedItem = value;
    }

    public int ItemCount => _list.ItemCount;

    /// <summary>What an empty table says ("Noch keine Läufe.").</summary>
    public string EmptyText
    {
        get => _empty.Text ?? "";
        set => _empty.Text = value;
    }

    /// <summary>
    /// The rows; the row of <paramref name="preferredKey"/> is chosen when it is there, else the chosen one stays chosen when it is still there (by
    /// <paramref name="keyOf"/>), else the first is chosen.
    /// </summary>
    public void SetItems(IReadOnlyList<T> items, Func<T, object>? keyOf = null, bool selectFirst = true, object? preferredKey = null)
    {
        var selectedKey = SelectedItem is { } selected && keyOf is not null ? keyOf(selected) : null;
        T? RowOf(object? key) => key is null || keyOf is null ? null : items.FirstOrDefault(item => Equals(keyOf(item), key));
        _list.ItemsSource = items;
        _list.SelectedItem = RowOf(preferredKey) ?? RowOf(selectedKey) ?? (selectFirst ? items.FirstOrDefault() : null);
        _empty.IsVisible = items.Count == 0;
    }

    /// <summary>Adds a column: its name, its width ("2*", "140") and the cell of a row.</summary>
    public DataTable<T> AddColumn(string header, string width, Func<T, Control> cell, bool alignRight = false)
    {
        var column = new Column(header, GridLength.Parse(width), cell, alignRight);
        _columns.Add(column);
        _header.ColumnDefinitions.Add(new ColumnDefinition(column.Width));
        var title = new TextBlock { Text = header, FontSize = MatTokens.Type.FsSm, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 12, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        title.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        title.HorizontalAlignment = alignRight ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        _header.Children.Add(Ui.Cell(title, 0, _columns.Count - 1));
        return this;
    }

    /// <summary>A plain text cell (trimmed with an ellipsis, the whole text as tool tip).</summary>
    public static TextBlock TextCell(string text, string? colour = null, bool isStrong = false)
    {
        var block = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        if (colour is not null)
        {
            block.Use(TextBlock.ForegroundProperty, colour);
        }

        if (isStrong)
        {
            block.FontWeight = FontWeight.SemiBold;
        }

        ToolTip.SetTip(block, text.Length > 40 ? text : null);
        return block;
    }

    private Control Row(T item)
    {
        var grid = new Grid { MinHeight = 38 };
        for (var index = 0; index < _columns.Count; index++)
        {
            var column = _columns[index];
            grid.ColumnDefinitions.Add(new ColumnDefinition(column.Width));
            var cell = column.Cell(item);
            cell.Margin = new Thickness(0, 4, 12, 4);
            cell.VerticalAlignment = VerticalAlignment.Center;
            if (column.AlignRight)
            {
                cell.HorizontalAlignment = HorizontalAlignment.Right;
            }

            grid.Children.Add(Ui.Cell(cell, 0, index));
        }

        return grid;
    }

    // ---- Moving a row ----------------------------------------------------------------------------------------------

    private void OnRowPressed(object? sender, PointerPressedEventArgs e)
    {
        _pressed = CanReorder && e.GetCurrentPoint(_list).Properties.IsLeftButtonPressed ? ItemAt(e.GetPosition(_list)) : null;
        _pressedAt = _pressed is null ? null : e.GetPosition(_list);
    }

    private void OnRowMoved(object? sender, PointerEventArgs e)
    {
        if (_pressed is null || _pressedAt is not { } start)
        {
            return;
        }

        var position = e.GetPosition(_list);
        if (_dropIndex is null)
        {
            if (Math.Abs(position.Y - start.Y) < 8)
            {
                return;
            }

            e.Pointer.Capture(_list);
            Cursor = new Cursor(StandardCursorType.SizeNorthSouth);
        }

        e.Handled = true;
        ScrollWhileDragging(position);
        ShowDrop(position);
    }

    private void OnRowReleased(object? sender, PointerReleasedEventArgs e)
    {
        var item = _pressed;
        var index = _dropIndex;
        var isDrag = IsDragging;
        EndDrag();
        if (isDrag && item is not null && index is { } target)
        {
            e.Pointer.Capture(null);
            e.Handled = true;
            Move(item, target);
        }
    }

    private void OnMoveKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && IsDragging)
        {
            EndDrag();
            e.Handled = true;
        }
        else if (CanReorder && e.KeyModifiers == KeyModifiers.Alt && e.Key is Key.Up or Key.Down && SelectedItem is { } item)
        {
            var from = _list.Items.IndexOf(item);
            Move(item, e.Key == Key.Up ? from - 1 : from + 2);
            e.Handled = true;
        }
    }

    /// <param name="item">The row.</param>
    /// <param name="gap">The gap between the rows it goes into (0 = above the first).</param>
    private void Move(T item, int gap)
    {
        var from = _list.Items.IndexOf(item);
        var to = Math.Clamp(gap > from ? gap - 1 : gap, 0, _list.ItemCount - 1);
        if (from >= 0 && to != from)
        {
            ItemMoved?.Invoke(this, (item, to));
        }
    }

    private void ShowDrop(Point position)
    {
        var gap = 0;
        double line = 0;
        for (var index = 0; index < _list.ItemCount; index++)
        {
            if (_list.ContainerFromIndex(index) is not { } row || row.TranslatePoint(default, _body) is not { } top)
            {
                continue;
            }

            if (position.Y > top.Y + row.Bounds.Height / 2)
            {
                gap = index + 1;
                line = top.Y + row.Bounds.Height;
            }
            else if (gap == index)
            {
                line = top.Y;
                break;
            }
        }

        _dropIndex = gap;
        _dropLine.RenderTransform = new TranslateTransform(0, Math.Clamp(line - 1.5, 0, Math.Max(0, _body.Bounds.Height - 3)));
        _dropLine.IsVisible = true;
    }

    private void ScrollWhileDragging(Point position)
    {
        if (_list.Scroll is not { } scroll)
        {
            return;
        }

        const double edge = 28;
        var step = position.Y < edge ? -12 : position.Y > _list.Bounds.Height - edge ? 12 : 0;
        if (step != 0)
        {
            scroll.Offset = new Vector(scroll.Offset.X, Math.Clamp(scroll.Offset.Y + step, 0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height)));
        }
    }

    private void EndDrag()
    {
        _pressed = null;
        _pressedAt = null;
        _dropIndex = null;
        _dropLine.IsVisible = false;
        ClearValue(CursorProperty);
    }

    private T? ItemAt(Point position) => Enumerable.Range(0, _list.ItemCount)
        .Where(index => _list.ContainerFromIndex(index) is { } row && row.TranslatePoint(default, _list) is { } top && position.Y >= top.Y && position.Y < top.Y + row.Bounds.Height)
        .Select(index => _list.Items[index] as T).FirstOrDefault();

    private void Activate()
    {
        if (SelectedItem is { } item)
        {
            ItemActivated?.Invoke(this, item);
        }
    }

    /// <summary>A row of the table: MatDesktop's choice row without the gap between rows, aligned with the header.</summary>
    private static ControlTheme RowTheme() => new(typeof(ListBoxItem))
    {
        BasedOn = Ui.Theme("MatChoiceRow"),
        Setters =
        {
            new Setter(MarginProperty, new Thickness(0, 0, 0, 1)),
            new Setter(PaddingProperty, new Thickness(10, 0)),
            new Setter(MinHeightProperty, 40.0),
        },
    };

    private sealed record Column(string Header, GridLength Width, Func<T, Control> Cell, bool AlignRight);
}
