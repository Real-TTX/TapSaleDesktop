using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using TapSale.Core.Business;
using TapSale.Core.Models;

namespace TapSale.Controls;

/// <summary>
/// A product at the till: the whole tile adds one; with something in the order it carries the count and a button that takes one away. The line around it has the
/// colour the person chose for the product. As a line (<see cref="TillView.List"/>) it is the same thing in one row.
/// </summary>
internal sealed class ProductTile : Panel
{
    private readonly Button _add;
    private readonly Button _remove;
    private readonly Border _badge;
    private readonly TextBlock _count = new() { FontSize = MatTokens.Type.FsSm, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly string _color;
    private readonly string _price;

    public ProductTile(ListEntry list, Product product, bool isRow, Action<Product> add, Action<Product> remove)
    {
        Product = product;
        _price = ProductParts.Price(product, list.Currency);
        _color = product.Color;
        var name = new TextBlock { Text = product.Name, FontSize = 15, FontWeight = FontWeight.SemiBold, TextWrapping = isRow ? TextWrapping.NoWrap : TextWrapping.Wrap, MaxLines = isRow ? 1 : 2, TextTrimming = TextTrimming.CharacterEllipsis };
        var price = new TextBlock { Text = _price, FontSize = isRow ? 15 : MatTokens.Type.FsMd, FontWeight = isRow ? FontWeight.SemiBold : FontWeight.Normal, VerticalAlignment = VerticalAlignment.Center };
        price.Use(TextBlock.ForegroundProperty, isRow ? "Mat.Text" : "Mat.TextMuted");
        var mark = ProductParts.Mark(list.Key, product, isRow ? 40 : 56);
        mark.Margin = new Thickness(0, 0, 12, 0);
        Control content;
        if (isRow)
        {
            name.VerticalAlignment = VerticalAlignment.Center;
            price.Margin = new Thickness(12, 0, 108, 0); // the room of the count and the minus
            content = new DockPanel { Children = { Ui.Docked(mark, Dock.Left), Ui.Docked(price, Dock.Right), name } };
        }
        else
        {
            content = new DockPanel
            {
                Children =
                {
                    Ui.Docked(mark, Dock.Left),
                    new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 30, 0), Children = { name, price } },
                },
            };
        }

        _add = new Button
        {
            Content = content,
            Height = isRow ? 58 : 108,
            Padding = new Thickness(isRow ? 10 : 14, 8),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(MatTokens.Size.RadiusXl),
        };
        ToolTip.SetTip(_add, product.Name.Length > 26 ? product.Name : null);
        _add.Click += (_, _) => add(Product);

        _badge = new Border
        {
            MinWidth = 30,
            Height = 26,
            CornerRadius = new CornerRadius(13),
            Padding = new Thickness(8, 0),
            Child = _count,
            IsVisible = false,
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = isRow ? VerticalAlignment.Center : VerticalAlignment.Top,
            Margin = isRow ? new Thickness(0, 0, 62, 0) : new Thickness(0, 10, 10, 0),
        };
        _count.VerticalAlignment = VerticalAlignment.Center;
        _badge.Use(Border.BackgroundProperty, "Mat.Accent");
        _count.Use(TextBlock.ForegroundProperty, "Mat.OnAccent");

        _remove = new Button
        {
            Content = new MatIcon { Icon = "minus", Size = 18 },
            Width = 42,
            Height = 42,
            Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = isRow ? VerticalAlignment.Center : VerticalAlignment.Bottom,
            Margin = isRow ? new Thickness(0, 0, 10, 0) : new Thickness(0, 0, 8, 8),
            IsVisible = false,
        };
        AutomationProperties.SetName(_remove, F("Ein „{0}“ weniger", "One “{0}” less", product.Name));
        ToolTip.SetTip(_remove, T("Eins weniger", "One less"));
        _remove.Click += (_, _) => remove(Product);

        Children.Add(_add);
        Children.Add(_badge);
        Children.Add(_remove);
        Show(0);
    }

    public Product Product { get; }

    public Button AddButton => _add;

    public Button RemoveButton => _remove;

    /// <summary>The count the tile shows (tests).</summary>
    public int Count { get; private set; }

    /// <summary>Shows how many are in the order.</summary>
    public void Show(int count)
    {
        Count = count;
        _count.Text = F("{0}×", "{0}×", count);
        _badge.IsVisible = _remove.IsVisible = count > 0;
        AutomationProperties.SetName(_add, count > 0
            ? F("{0}, {1}, {2} in der Bestellung", "{0}, {1}, {2} in the order", Product.Name, _price, count)
            : $"{Product.Name}, {_price}");
        // the person's colour as the line around the tile, stronger while it is in the order
        _add.BorderBrush = ProductParts.DataBrush(_color, count > 0 ? 1 : 0.45);
        _add.BorderThickness = new Thickness(count > 0 ? 2 : 1);
    }
}
