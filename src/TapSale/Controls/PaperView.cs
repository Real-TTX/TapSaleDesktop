using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using MatDesktop;
using TapSale.Core.Printing;
using TapSale.Printing;

namespace TapSale.Controls;

/// <summary>A receipt on the screen as it comes out of the printer: a strip of white paper, also in the dark look.</summary>
internal sealed class PaperView : Border
{
    private readonly Image _image = new() { Stretch = Stretch.None, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };

    public PaperView()
    {
        Background = Brushes.White;
        Padding = new Thickness(16, 18);
        BorderThickness = new Thickness(1);
        this.Use(BorderBrushProperty, "Mat.Border");
        this.Use(CornerRadiusProperty, "Mat.Radius");
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
        AutomationProperties.SetName(this, T("So sieht der Beleg aus", "How the receipt looks"));
        Child = _image;
    }

    public void Show(IReadOnlyList<ReceiptRow> rows)
    {
        using var sheet = new ReceiptSheet(rows, PaperWidths.Points(72));
        var old = _image.Source as Bitmap;
        _image.Source = sheet.ToBitmap(TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
        old?.Dispose();
        AutomationProperties.SetHelpText(this, Receipt.Share(rows));
    }
}
