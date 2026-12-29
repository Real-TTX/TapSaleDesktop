using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using MatDesktop;
using TapSale.Core.Business;
using TapSale.Core.Models;

namespace TapSale.Controls;

/// <summary>
/// The small parts of a product or category as every page shows them: its mark (the picture, else the symbol of its icon on a tint of its colour), its price, a
/// dot in its colour. The colour of a product is the person's own choice (data, not chrome: <see cref="DataBrush"/>); everything else comes from the theme.
/// </summary>
internal static class ProductParts
{
    private const int KeptPictures = 400;

    private static readonly Dictionary<Guid, Bitmap?> Pictures = [];

    /// <summary>The colour a person chose, <paramref name="opacity"/> strong; TapSale's accent for anything that is no colour.</summary>
    public static IBrush DataBrush(string? hex, double opacity = 1) =>
        new SolidColorBrush(Color.Parse(Limits.IsColor(hex) ? hex! : Limits.DefaultColor), opacity).ToImmutable();

    /// <summary>A dot in the colour of a category or product.</summary>
    public static Ellipse Dot(string? hex, double size = 10) => new() { Width = size, Height = size, Fill = DataBrush(hex), VerticalAlignment = VerticalAlignment.Center };

    /// <summary>The symbol of an icon of the set (an unknown one is the tag).</summary>
    public static TextBlock Symbol(string icon, double size) => new()
    {
        Text = ProductIcons.SymbolOf(icon),
        FontSize = size,
        // never bold: an emboldened glyph loses its colours
        FontWeight = FontWeight.Normal,
        FontFamily = new FontFamily(OperatingSystem.IsMacOS() ? "Apple Color Emoji" : OperatingSystem.IsLinux() ? "Noto Color Emoji" : "Segoe UI Emoji"),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        TextAlignment = TextAlignment.Center,
    };

    /// <summary>The mark of a product: its picture, when it is on this computer, else its symbol on a tint of its colour.</summary>
    public static Border Mark(ListKey key, Product product, double size) => Mark(product.Color, product.Icon, size, PictureOf(key, product));

    /// <summary>The mark of a category, or of a product that is being written.</summary>
    public static Border Mark(string color, string icon, double size, Bitmap? picture = null) => new()
    {
        Width = size,
        Height = size,
        CornerRadius = new CornerRadius(Math.Min(MatTokens.Size.RadiusXl, size / 4)),
        ClipToBounds = true,
        Background = DataBrush(color, 0.18),
        Child = picture is null
            ? Symbol(icon, size * 0.5)
            : new Image { Source = picture, Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
    };

    /// <summary>The picture of a product from the store, decoded once at a size that is enough for every page.</summary>
    public static Bitmap? PictureOf(ListKey key, Product product)
    {
        if (product.ImageId is not { } id)
        {
            return null;
        }

        if (Pictures.TryGetValue(id, out var known))
        {
            return known;
        }

        var bytes = ListService.ImageOf(key, product);
        if (bytes is null)
        {
            return null; // not fetched yet: the sync says when it is here
        }

        if (Pictures.Count >= KeptPictures)
        {
            Pictures.Clear();
        }

        return Pictures[id] = Decode(bytes);
    }

    /// <summary>The picture in at most 320 px; null when the system cannot read it.</summary>
    public static Bitmap? Decode(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes);
            return Bitmap.DecodeToWidth(stream, 320);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IOException or NullReferenceException)
        {
            return null;
        }
    }

    /// <summary>The price as the till reads it: a deposit that comes back counts against the sale.</summary>
    public static string Price(Product product, Currency currency) => Formats.Amount(product.Kind == ProductKind.DepositReturn ? -product.PriceCents : product.PriceCents, currency);

    /// <summary>A button with an icon alone, its name as tooltip (with the key) and for a screen reader.</summary>
    public static Button IconButton(string icon, string name, string? key = null, double size = 16, string theme = "MatButton.Icon")
    {
        var button = new Button { Content = new MatIcon { Icon = icon, Size = size } }.Themed(theme);
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, key is null ? name : $"{name} ({key})");
        return button;
    }
}
