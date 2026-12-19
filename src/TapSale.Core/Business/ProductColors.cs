namespace TapSale.Core.Business;

/// <summary>A colour offered for products and categories, with its name.</summary>
public sealed record ProductColor(string Hex, string German, string English)
{
    public string Name => T(German, English);
}

/// <summary>The colours a person chooses from. They are data of the list, not of the program: any other <c>#RRGGBB</c> of another app is kept and shown.</summary>
public static class ProductColors
{
    public static IReadOnlyList<ProductColor> All { get; } =
    [
        new("#167D6D", "Petrol", "Teal"),
        new("#3F8F4F", "Grün", "Green"),
        new("#7D8F1E", "Oliv", "Olive"),
        new("#C98A1B", "Gold", "Gold"),
        new("#D9682B", "Orange", "Orange"),
        new("#BC3C3C", "Rot", "Red"),
        new("#B04A8B", "Beere", "Berry"),
        new("#7A5BC8", "Violett", "Violet"),
        new("#4C6FD1", "Blau", "Blue"),
        new("#2F9BBF", "Himmelblau", "Sky blue"),
        new("#8A5A3C", "Braun", "Brown"),
        new("#6B7280", "Grau", "Gray"),
    ];
}
