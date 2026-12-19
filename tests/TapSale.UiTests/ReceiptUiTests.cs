using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using TapSale.Core.Business;
using TapSale.Core.Models;
using TapSale.Core.Printing;
using TapSale.Pages;
using TapSale.Printing;
using TapSale.Tests;

namespace TapSale.UiTests;

/// <summary>A scanner at the till and in the form of a product, the receipt on paper, the tax in the report.</summary>
public sealed class ReceiptUiTests : IDisposable
{
    private readonly TestData _data = new();
    private readonly SamplePrinterSystem _printers = new();
    private TimeSpan _now = TimeSpan.FromSeconds(5);

    public ReceiptUiTests() => PrintService.System = _printers;

    public void Dispose()
    {
        PrintService.System = null;
        _data.Dispose();
    }

    /// <summary>Types like a scanner: one sign every 5 ms, then Enter.</summary>
    private async Task ScanAsync(MainWindow window, string code)
    {
        window.ScanClock = () => _now;
        _now += TimeSpan.FromSeconds(2);
        foreach (var sign in code)
        {
            _now += TimeSpan.FromMilliseconds(5);
            window.KeyTextInput(sign.ToString());
        }

        _now += TimeSpan.FromMilliseconds(5);
        await TestData.PressAsync(window, Key.Enter);
    }

    [AvaloniaFact]
    public async Task A_scanner_sells_and_never_pays()
    {
        var key = TestData.AddFair();
        var beer = ListService.Get(key).List.Products[0];
        ListService.SaveProduct(key, beer.Id, new ProductInput("Bier", "3,50", ProductKind.Product, beer.CategoryId, beer.Color, beer.Icon, Barcode: "4006381333931"));
        var window = await _data.WindowAsync();
        var till = window.TillPage;
        await ScanAsync(window, "4006381333931");
        await ScanAsync(window, "4006381333931");
        Assert.Equal(("Bier", 2), (till.Cart.Lines[0].Product.Name, till.Cart.ItemCount));
        Assert.Equal("", till.SearchBox.Text ?? "");

        // somebody was looking for something: the words stay, the code does not
        await TestData.TypeAsync(window, "wu");
        await ScanAsync(window, "4006381333931");
        Assert.Equal(("wu", 3), (till.SearchBox.Text, till.Cart.ItemCount));
        till.SearchBox.Text = "";

        // while somebody pays, the digits of a code are no money and its Enter completes nothing
        await TestData.PressAsync(window, Key.F2);
        await TestData.TypeAsync(window, "12,5");
        await ScanAsync(window, "40063813");
        Assert.NotNull(till.Payment);
        Assert.Equal((1250, 3), (till.Payment!.Cash.Cents, till.Cart.ItemCount));
        Assert.Empty(SaleService.History(key, new SaleFilter()));
        till.CloseDialog();

        // a code nobody knows: it says so and offers a product with it
        await ScanAsync(window, "978020137962");
        Assert.Contains("0978020137962", till.Message.Text);
        await TestData.ClickAsync(till.Message.Action!);
        var form = Assert.IsType<ProductForm>(window.CurrentPage);
        Assert.Equal("0978020137962", form.BarcodeBox.Text);
    }

    [AvaloniaFact]
    public async Task The_form_of_a_product_takes_a_rate_and_a_scan()
    {
        var key = TestData.AddFair();
        var window = await _data.WindowAsync();
        window.ShowProductForm(key, null);
        await TestData.SettleAsync();
        var form = Assert.IsType<ProductForm>(window.CurrentPage);
        Assert.Equal("", form.TaxBox.Text);
        form.NameBox.Text = "Limo";
        form.PriceBox.Text = "2,50";
        form.TaxBox.Text = "viel";
        form.ScanClock = () => _now;
        form.BarcodeBox.Focus();
        await ScanAsync(window, "4006381333931"); // its Enter does not save
        Assert.Same(form, window.CurrentPage);
        Assert.Equal("4006381333931", form.BarcodeBox.Text);
        await TestData.ClickAsync(form.SaveAndNewButton);
        Assert.Contains("19", form.Fields.Find(nameof(Product.TaxRate))!.Error);
        form.TaxBox.Text = "8,1";
        await TestData.ClickAsync(form.SaveAndNewButton);
        var made = ListService.Get(key).List.Products.Single(product => product.Name == "Limo");
        Assert.Equal((810, "4006381333931"), (made.TaxRate, made.Barcode));
        Assert.Equal(("8,1", ""), (form.TaxBox.Text, form.BarcodeBox.Text)); // the next one begins with the rate of this one
        form.NameBox.Text = "Saft";
        form.PriceBox.Text = "3";
        form.BarcodeBox.Text = "4006381333931";
        await TestData.ClickAsync(form.SaveButton);
        Assert.Contains("„Limo“", form.Fields.Find(nameof(Product.Barcode))!.Error);
    }

    [AvaloniaFact]
    public async Task The_receipt_comes_by_button_key_or_itself()
    {
        var key = TestData.AddFair();
        var window = await _data.WindowAsync();
        var till = window.TillPage;
        await TestData.PressAsync(window, Key.P, Ui.CommandKey.Modifier == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control);
        Assert.Contains("noch nichts verkauft", till.Message.Text);
        async Task SellAsync()
        {
            await TestData.ClickAsync(till.Tiles[0].AddButton);
            await TestData.PressAsync(window, Key.F2);
            await TestData.PressAsync(window, Key.Enter);
            await TestData.SettleAsync();
        }

        await SellAsync();
        Assert.Empty(_printers.Jobs);
        await till.PrintLastAsync();
        Assert.Contains("Bondrucker Theke", till.Message.Text);
        Assert.Single(_printers.Jobs);
        Assert.True(_printers.Jobs[0].Sheet.Height > 60);

        window.ShowSettings(SettingsPage.ReceiptsTab);
        await TestData.SettleAsync();
        Assert.Equal(SettingsPage.ReceiptsTab, window.SettingsPage.CurrentTab);
        SettingsService.Update(settings => settings with { PrintEveryReceipt = true });
        window.ShowTill();
        await TestData.SettleAsync();
        await SellAsync();
        Assert.Equal(2, _printers.Jobs.Count);

        // no paper: the sale is booked, the till says what happened and goes on
        _printers.Failure = "Kein Papier.";
        await SellAsync();
        Assert.Contains("Kein Papier.", till.Message.Text);
        Assert.Equal(3, SaleService.History(key, new SaleFilter()).Count);
        _printers.Failure = null;
        window.ShowSale(key, SaleService.History(key, new SaleFilter())[0].Sale.Id);
        await TestData.SettleAsync();
        await TestData.ClickAsync(Assert.IsType<SalePage>(window.CurrentPage).PrintButton);
        Assert.Equal(3, _printers.Jobs.Count);
    }

    [AvaloniaFact]
    public async Task The_head_and_the_foot_are_typed_at_the_list()
    {
        var key = TestData.AddFair();
        var window = await _data.WindowAsync();
        window.ShowListForm(key, ListForm.ReceiptTab);
        await TestData.SettleAsync();
        var form = window.ListForm;
        form.HeaderBox.Text = "Musikverein\r\nFestplatz 1";
        form.FooterBox.Text = "Danke!";
        await TestData.ClickAsync(form.SaveButton);
        var list = ListService.Get(key).List;
        Assert.Equal(("Musikverein\nFestplatz 1", "Danke!"), (list.ReceiptHeader, list.ReceiptFooter));
        form.HeaderBox.Text = string.Join('\n', Enumerable.Range(1, 9));
        await TestData.ClickAsync(form.SaveButton);
        Assert.Contains("8", form.Fields.Find(nameof(SaleList.ReceiptHeader))!.Error);
    }

    [AvaloniaFact]
    public void A_receipt_fits_its_paper_and_is_cut_between_rows()
    {
        var list = new SaleList { Name = "Sommerfest", ReceiptHeader = "Musikverein Harmonie Musterstadt-Oberfeld e. V.\nAm Festplatz 1", ReceiptFooter = "Danke 谢谢 ধন্যবাদ!" };
        var rows = PrintService.SampleRows(null, new ReceiptTexts(list.ReceiptHeader, list.ReceiptFooter));
        rows.Add(new ReceiptRow(ReceiptRowKind.Pair, "Donaudampfschifffahrtselektrizitätenhauptbetriebswerkbauunterbeamtengesellschaft", "1.234.567,00 €", true));
        rows.RemoveAll(row => row.Kind == ReceiptRowKind.Line); // a rule does reach the edge
        foreach (var width in new[] { PaperWidths.Points(72), PaperWidths.Points(48) })
        {
            using var sheet = new ReceiptSheet(rows, width);
            var all = sheet.Render(new PrintSlice(0, sheet.Height), 203, 0, (int)(sheet.Height / 72 * 203));
            Assert.True(IsWhite(all, all.Width - 1), "ink at the right edge");
            var slices = sheet.Slices(120);
            Assert.All(slices, slice => Assert.True(slice.Height <= 120));
            Assert.Equal(sheet.Height, slices.Sum(slice => slice.Height), 3);

            // in bands it is the same picture
            var band = sheet.Render(new PrintSlice(0, sheet.Height), 203, 100, 50);
            Assert.Equal(all.Pixels.AsSpan(100 * all.Width * 4, 50 * all.Width * 4).ToArray(), band.Pixels);
        }
    }

    [AvaloniaFact]
    public void The_pdf_for_a_mac_is_one_piece_of_the_roll()
    {
        var folder = Environment.GetEnvironmentVariable("TAPSALE_PRINTS") ?? _data.Folder;
        var rows = PrintService.SampleRows(null, new ReceiptTexts("Musikverein Harmonie e. V.", "Danke!"));
        foreach (var paper in Enum.GetValues<ReceiptPaper>())
        {
            var file = Path.Combine(folder, $"receipt-{paper}.pdf");
#pragma warning disable CA1416 // into a file nothing of CUPS is called
            new CupsPrinterSystem().Print(new PrintJob("Test", "keiner", paper, width => new ReceiptSheet(rows, width), file));
#pragma warning restore CA1416
            Assert.True(File.ReadAllBytes(file).AsSpan().StartsWith("%PDF"u8));
        }
    }

    /// <summary>TAPSALE_PRINTS=&lt;folder&gt; prints through GDI for real, into a file of "Microsoft Print to PDF".</summary>
    [AvaloniaFact]
    public void Windows_prints_into_a_file()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("TAPSALE_PRINTS") is not { } folder)
        {
            return;
        }

        var gdi = new GdiPrinterSystem();
        Assert.Contains(gdi.GetPrinters(), printer => printer.Name == "Microsoft Print to PDF");
        var rows = PrintService.SampleRows(null, new ReceiptTexts("Musikverein Harmonie e. V.", "Danke!"));
        var file = Path.Combine(folder, "gdi.pdf");
        gdi.Print(new PrintJob("TapSale", "Microsoft Print to PDF", ReceiptPaper.Automatic, width => new ReceiptSheet(rows, width), file));
        Assert.True(new FileInfo(file).Length > 1000);
        Assert.Throws<PrintFailedException>(() => gdi.Print(new PrintJob("TapSale", "Gibt es nicht", ReceiptPaper.Automatic, width => new ReceiptSheet(rows, width))));
    }

    private static bool IsWhite(PrintRaster raster, int column) => Enumerable.Range(0, raster.Height).All(row => raster.Pixels[((row * raster.Width) + column) * 4] > 128);
}
