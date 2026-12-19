using TapSale.Core.Business;
using TapSale.Core.Infrastructure;
using TapSale.Core.Models;
using TapSale.Core.Printing;

namespace TapSale.Tests;

/// <summary>Tax rates, barcodes, the texts of a receipt, the scanner and printing, on this computer and at a host – also one of before.</summary>
public sealed class ReceiptTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose()
    {
        PrintService.System = null;
        PrintService.Drawer = null;
        _data.Dispose();
    }

    private static ProductInput Beer(string? tax = null, string? barcode = null, string price = "3,50") => new("Bier", price, ProductKind.Product, null, "#C98A1B", "beer", true, tax, barcode);

    [Fact]
    public void A_rate_is_typed_kept_with_the_sale_and_never_invented()
    {
        var key = ListService.Create(ConnectionService.AddLocal("Anna").Id, "Fest").Key;
        Assert.Null(ListService.RateForNew(key));
        var beer = ListService.SaveProduct(key, null, Beer("19"));
        Assert.Equal(1900, beer.TaxRate);
        Assert.Equal(1900, ListService.RateForNew(key)); // the one typed last here
        var sale = TestData.Sell(key, (beer, 2));
        Assert.Equal(1900, sale.Lines[0].TaxRate);

        // another rate is another version: what was sold keeps its own
        var changed = ListService.SaveProduct(key, beer.Id, Beer("7,0 %"));
        Assert.Equal(700, changed.TaxRate);
        Assert.NotEqual(beer.VersionId, changed.VersionId);
        Assert.Equal(changed.VersionId, ListService.SaveProduct(key, beer.Id, Beer()).VersionId); // not named: it stays
        TestData.Sell(key, (changed, 1));
        Assert.Equal([700, 1900], ReportService.Build(key).ByTax.Select(row => row.TaxRate ?? 0).Order());
        Assert.Null(ListService.SaveProduct(key, beer.Id, Beer("")).TaxRate);
        Assert.Null(ListService.RateForNew(key));
        Assert.Equal(nameof(Product.TaxRate), Assert.Throws<BusinessException>(() => ListService.SaveProduct(key, beer.Id, Beer("viel"))).Field);
        Assert.Equal(nameof(Product.TaxRate), Assert.Throws<BusinessException>(() => ListService.SaveProduct(key, beer.Id, Beer("101"))).Field);

        var text = SaleService.ReceiptText(key, sale);
        Assert.Contains("MwSt.", text);
        Assert.Contains("Ohne TSE", text);
        Assert.DoesNotContain("MwSt.", SaleService.ReceiptText(key, TestData.Sell(key, (ListService.Get(key).List.Products[0], 1))));
    }

    [Fact]
    public void A_barcode_belongs_to_one_product_on_sale()
    {
        var key = ListService.Create(ConnectionService.AddLocal("Anna").Id, "Fest").Key;
        var beer = ListService.SaveProduct(key, null, Beer(barcode: " 4006381333931 "));
        Assert.Equal("4006381333931", beer.Barcode);
        var other = Beer(barcode: "4006381333931") with { Name = "Pils" };
        var taken = Assert.Throws<BusinessException>(() => ListService.SaveProduct(key, null, other));
        Assert.Equal((nameof(Product.Barcode), true), (taken.Field, taken.Message.Contains("„Bier“")));
        Assert.Equal(nameof(Product.Barcode), Assert.Throws<BusinessException>(() => ListService.SaveProduct(key, null, Beer(barcode: "grün"))).Field);

        // an archived product gives its code free, and cannot come back while another one has it
        ListService.SetProductArchived(key, beer.Id, true);
        var pils = ListService.SaveProduct(key, null, other);
        Assert.Equal([pils.Id], Barcodes.Find(ListService.Get(key).List.Products, "4006381333931").Select(product => product.Id));
        Assert.Throws<BusinessException>(() => ListService.SaveProduct(key, beer.Id, Beer(barcode: "4006381333931")));
        Assert.Null(ListService.SaveProduct(key, pils.Id, other with { Barcode = "" }).Barcode);
    }

    [Fact]
    public async Task The_host_gets_everything_and_what_is_left_out_stays()
    {
        var host = _data.AddServer();
        var anna = await TestData.ConnectAsync(host, FakeTapSale.Anna);
        var key = ListService.Create(anna.Id, "Fest", receipt: new ReceiptTexts("Verein\r\n Festplatz 1 \n", "")).Key;
        var beer = ListService.SaveProduct(key, null, Beer("19", "4006381333931"));
        await TestData.Sync(anna);
        var there = Assert.Single(host.Lists);
        Assert.Equal(("Verein\nFestplatz 1", null), (there.ReceiptHeader, there.ReceiptFooter));
        Assert.Equal((1900, "4006381333931"), (there.Products[0].TaxRate, there.Products[0].Barcode));
        Assert.Equal(1900, ListService.Get(key).List.Products[0].TaxRate);

        // another name touches neither text; taking one away does
        ListService.Update(key, "Fest 2", CategoryDisplayMode.Filter, true, receipt: new ReceiptTexts("Verein\nFestplatz 1", "Danke!"));
        ListService.SaveProduct(key, beer.Id, Beer("", "", "3,60"));
        await TestData.Sync(anna);
        there = Assert.Single(host.Lists);
        Assert.Equal(("Fest 2", "Verein\nFestplatz 1", "Danke!"), (there.Name, there.ReceiptHeader, there.ReceiptFooter));
        Assert.Equal((null, null, 360), (there.Products[0].TaxRate, there.Products[0].Barcode, there.Products[0].PriceCents));
        ListService.Update(key, "Fest 2", CategoryDisplayMode.Filter, true, receipt: new ReceiptTexts("", "Danke!"));
        await TestData.Sync(anna);
        Assert.Equal((null, "Danke!"), (Assert.Single(host.Lists).ReceiptHeader, ListService.Get(key).List.ReceiptFooter));
        Assert.Empty(RefusedService.List());
        Assert.Equal(nameof(SaleList.ReceiptHeader), Assert.Throws<BusinessException>(() =>
            ListService.Update(key, "Fest 2", CategoryDisplayMode.Filter, true, receipt: new ReceiptTexts(string.Join('\n', Enumerable.Range(1, Limits.ReceiptLines + 1)), ""))).Field);
    }

    [Fact]
    public async Task A_server_of_before_is_never_given_what_it_would_forget()
    {
        var host = _data.AddServer();
        foreach (var feature in new[] { "tax", "barcode", "receipt" })
        {
            host.Features.Remove(feature);
        }

        var anna = await TestData.ConnectAsync(host, FakeTapSale.Anna);
        var key = ListService.Create(anna.Id, "Alt").Key;
        Assert.Equal(nameof(Product.TaxRate), Assert.Throws<BusinessException>(() => ListService.SaveProduct(key, null, Beer("19"))).Field);
        Assert.Equal(nameof(Product.Barcode), Assert.Throws<BusinessException>(() => ListService.SaveProduct(key, null, Beer(barcode: "123456"))).Field);
        Assert.Equal(nameof(SaleList.ReceiptFooter), Assert.Throws<BusinessException>(() => ListService.Update(key, "Alt", CategoryDisplayMode.Filter, true, receipt: new ReceiptTexts("", "Danke"))).Field);
        ListService.SaveProduct(key, null, Beer("", ""));
        await TestData.Sync(anna);
        Assert.Empty(RefusedService.List());

        // a list that uses them is not moved or copied there, until the server has its update
        var here = ListService.Create(ConnectionService.AddLocal("Anna").Id, "Neu").Key;
        var beer = ListService.SaveProduct(here, null, Beer("19", "4006381333931"));
        TestData.Sell(here, (beer, 1));
        ListService.SaveProduct(here, beer.Id, Beer("7"));
        Assert.Contains("Update", (await Assert.ThrowsAsync<BusinessException>(() => TransferService.MoveAsync(here, anna.Id))).Message);
        Assert.Contains("Update", Assert.Throws<BusinessException>(() => ListService.Duplicate(here, "Kopie", anna.Id)).Message);
        Assert.NotNull(ListService.Find(here));
        host.Features.AddRange(["tax", "barcode", "receipt"]);
        var moved = await TransferService.MoveAsync(here, anna.Id);
        await TestData.Sync(anna);
        Assert.Empty(RefusedService.List());
        Assert.Equal([700, 1900], host.VersionsOf(moved.List.Id).Select(version => version.TaxRate ?? 0).Order());
        Assert.Equal(1900, Assert.Single(host.SalesOf(moved.List.Id)).Lines[0].TaxRate);
        Assert.Equal((700, "4006381333931"), (ListService.Get(moved.Key).List.Products[0].TaxRate, ListService.Get(moved.Key).List.Products[0].Barcode));
        var copy = ListService.Duplicate(moved.Key, "Kopie").List;
        Assert.Equal((700, "4006381333931"), (copy.Products[0].TaxRate, copy.Products[0].Barcode));
    }

    [Fact]
    public async Task What_the_version_before_dropped_is_read_again_and_never_taken_away()
    {
        var host = _data.AddServer();
        var anna = await TestData.ConnectAsync(host, FakeTapSale.Anna);
        var key = ListService.Create(anna.Id, "Fest", receipt: new ReceiptTexts("Verein", "")).Key;
        var beer = ListService.SaveProduct(key, null, Beer("19", "4006381333931"));
        TestData.Sell(key, (beer, 2));
        await TestData.Sync(anna);
        await TestData.Sync(anna);

        // the store as 0.1.9 left it: the same state of the host, without the fields it did not know
        TapSaleStore.Write(store =>
        {
            var list = store.FindList(key)!;
            store.SaveList(anna.Id, list with { ReceiptHeader = null, Products = [.. list.Products.Select(product => product with { TaxRate = null, Barcode = null })] });
            foreach (var sale in store.Sales(key).ToList())
            {
                store.SaveSale(anna.Id, sale with { Lines = [.. sale.Lines.Select(line => line with { TaxRate = null })] });
            }

            store.SaveConnection(store.FindConnection(anna.Id)! with { Reads = 0, Features = ["share", "images", "wait", "currency"] });
        });
        Assert.NotEqual("", ConnectionService.Get(anna.Id).State);

        // a change before the first sync says nothing about them
        Assert.False(ConnectionService.Get(anna.Id).CanTax);
        ListService.SaveProduct(key, beer.Id, Beer(price: "3,80"));
        ListService.Update(key, "Fest 2", CategoryDisplayMode.Filter, true);
        await TestData.Sync(anna);
        var there = Assert.Single(host.Lists);
        Assert.Equal(("Fest 2", "Verein", 380, 1900, "4006381333931"), (there.Name, there.ReceiptHeader, there.Products[0].PriceCents, there.Products[0].TaxRate, there.Products[0].Barcode));
        var here = ListService.Get(key);
        Assert.True(here.Connection.CanTax);
        Assert.Equal(("Verein", 1900, "4006381333931"), (here.List.ReceiptHeader, here.List.Products[0].TaxRate, here.List.Products[0].Barcode));
        Assert.Equal(1900, Assert.Single(ReportService.Build(key).ByTax).TaxRate);
    }

    [Fact]
    public void A_scanner_types_faster_than_a_person()
    {
        var scanner = new ScanReader();
        var begins = 0;
        scanner.Beginning += (_, _) => begins++;
        var now = TimeSpan.FromSeconds(10);
        string? Type(string text, int pause)
        {
            foreach (var sign in text)
            {
                now += TimeSpan.FromMilliseconds(pause);
                scanner.Type(sign.ToString(), now);
            }

            now += TimeSpan.FromMilliseconds(pause);
            return scanner.End(now);
        }

        Assert.Equal("4006381333931", Type("4006381333931", 8));
        Assert.Equal(1, begins);
        Assert.Null(Type("4006381333931", 120)); // by hand
        Assert.Null(Type("105", 8)); // too short to be one
        Assert.Null(scanner.End(now));
        now += TimeSpan.FromMilliseconds(500);
        scanner.Type("b", now);
        now += TimeSpan.FromMilliseconds(500);
        Assert.Equal("ABC-12", Type("ABC-12", 5)); // what was typed before is not part of it
    }

    [Fact]
    public async Task Printing_takes_the_printer_of_the_settings_and_says_what_went_wrong()
    {
        var printers = new SamplePrinterSystem();
        PrintService.System = printers;
        IReadOnlyList<ReceiptRow>? drawn = null;
        PrintService.Drawer = (rows, width) =>
        {
            drawn = rows;
            return new Sheet(width);
        };
        var fest = TestData.NewEvent(ConnectionService.AddLocal("Anna"));
        var sale = TestData.Sell(fest.Key, (fest.Beer, 2));
        Assert.Equal("Bondrucker Theke", await PrintService.PrintAsync(fest.Key, sale)); // the default one
        Assert.Contains(drawn!, row => row.Left == "Bier");
        Assert.Contains(Receipt.Number(sale.Id), printers.Jobs[^1].Job.Title);
        Assert.Equal(PaperWidths.Points(72), printers.Jobs[^1].Sheet.Width, 3);

        SettingsService.Update(settings => settings with { Printer = "Laserdrucker Büro", Paper = ReceiptPaper.Roll58 });
        Assert.Equal("Laserdrucker Büro", await PrintService.PrintTestAsync());
        Assert.Equal(PaperWidths.Points(48), printers.Jobs[^1].Sheet.Width, 3);
        Assert.Contains(drawn!, row => row.Left == "Nichts verkauft" || row.Right is not null);
        Assert.Equal(PaperWidths.OnASheet, PaperWidths.For(ReceiptPaper.Automatic, PaperWidths.Points(190)));

        printers.Failure = "Kein Papier.";
        var failed = await Assert.ThrowsAsync<BusinessException>(() => PrintService.PrintAsync(fest.Key, sale));
        Assert.Contains("Kein Papier.", failed.Message);
        Assert.Contains("gebucht", failed.Message);
        printers.Printers.RemoveAt(1);
        Assert.Contains("Büro", (await Assert.ThrowsAsync<BusinessException>(() => PrintService.PrintAsync(fest.Key, sale))).Message); // never on another one unasked
        SettingsService.Update(settings => settings with { Printer = "" });
        printers.Printers.Clear();
        Assert.Contains("kein Drucker", (await Assert.ThrowsAsync<BusinessException>(() => PrintService.PrintAsync(fest.Key, sale))).Message);
        Assert.Equal(sale.Id, SaleService.Last(fest.Key)!.Id);
    }

    [Fact]
    public void The_paper_of_a_mac_is_the_printers_or_a_piece_of_a_roll()
    {
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsWindows())
        {
            return;
        }

#pragma warning disable CA1416 // only numbers: nothing of CUPS is called
        var roll = CupsPrinterSystem.Roll(ReceiptPaper.Roll80);
        Assert.Equal(PaperWidths.Points(72), roll.Width - roll.Left - roll.Right, 3);
        Assert.True(roll.IsRoll);
        Assert.Equal("Custom.226.77x400", (roll with { Height = 400 }).Media(ReceiptPaper.Roll80));
        Assert.Null(CupsPrinterSystem.Of(21000, 29700, 600, 600, 600, 600).Media(ReceiptPaper.Automatic));
        Assert.True(CupsPrinterSystem.Of(8000, 20000, 400, 300, 400, 300).IsRoll);
#pragma warning restore CA1416
    }

    private sealed class Sheet(double width) : IPrintSheet
    {
        public double Width => width;

        public double Height => 100;

        public IReadOnlyList<PrintSlice> Slices(double pageHeight) => [new(0, 100)];

        public PrintRaster Render(PrintSlice slice, double dotsPerInch, int top, int height) => new(1, 1, new byte[4]);

        public void WritePdf(Stream output, IReadOnlyList<PrintSlice> slices, double pageWidth, double pageHeight, double left, double top)
        {
        }
    }
}
