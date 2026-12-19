using Avalonia.Headless.XUnit;
using Avalonia.Input;
using TapSale.Core.Business;
using TapSale.Core.Models;
using TapSale.Core.Printing;
using TapSale.Controls;
using TapSale.Pages;
using TapSale.Printing;
using TapSale.Tests;

namespace TapSale.UiTests;

/// <summary>The till at a list with a certified security device (TSE): the payment waits for the signature, the receipt opens by itself and carries it.</summary>
public sealed class FiscalUiTests : IDisposable
{
    private readonly TestData _data = new();
    private readonly SamplePrinterSystem _printers = new();

    public FiscalUiTests()
    {
        FiscalTill.Forget();
        PrintService.System = _printers;
        SyncService.RunsInBackground = true;
    }

    public void Dispose()
    {
        PrintService.System = null;
        _data.Dispose();
        FiscalTill.Forget();
    }

    private async Task<(FakeTapSale Host, ListKey Key, MainWindow Window)> NewAsync()
    {
        var host = _data.Network.Add(new FakeTapSale("https://kasse.example.com"));
        var pending = await ConnectionService.StartSignInAsync(ConnectionKind.Server, host.Url);
        host.Allow(pending.UserCode, FakeTapSale.Anna);
        var anna = await ConnectionService.CompleteSignInAsync(pending);
        var key = ListService.Create(anna.Id, "Sommerfest").Key;
        TestData.Fill(key);
        ListService.Open(key);
        var window = await _data.WindowAsync();
        await TestData.UntilAsync(() => host.Lists.Count == 1 && SyncService.StatusOf(anna).Pending == 0, "the list is at the host");
        host.Protect(key.ListId, FakeTapSale.Club);
        await TestData.UntilAsync(() => ListService.Get(key).IsFiscal, "the list has its device");
        await TestData.SettleAsync();
        return (host, key, window);
    }

    [AvaloniaFact]
    public async Task The_receipt_opens_by_itself_with_the_signature()
    {
        var (host, key, window) = await NewAsync();
        var till = window.TillPage;
        await TestData.ClickAsync(till.Tiles[0].AddButton);
        var order = till.Cart.Order!.Id;
        await TestData.UntilAsync(() => host.Orders.ContainsKey(order), "the device knows the order");
        await TestData.PressAsync(window, Key.F2);
        await TestData.PressAsync(window, Key.Enter);
        await TestData.UntilAsync(() => till.ReceiptPaper is not null, "the receipt");
        var sale = Assert.Single(SaleService.History(key, new SaleFilter())).Sale;
        Assert.Equal((order, true), (sale.Id, sale.Fiscal!.IsSigned()));
        Assert.True(till.Cart.IsEmpty);
        Assert.True(till.ReceiptPaper!.Always.IsChecked);

        // it is printed from there, with the code
        await TestData.ClickAsync(till.ReceiptPaper.Print);
        await TestData.UntilAsync(() => _printers.Jobs.Count == 1, "the paper");
        Assert.Null(till.ReceiptPaper);

        // the next one: Enter closes the receipt, and whoever does not want it says so there
        await SellAsync(window);
        await TestData.PressAsync(window, Key.Enter);
        Assert.Null(till.ReceiptPaper);
        await SellAsync(window);
        till.ReceiptPaper!.Always.IsChecked = false;
        await TestData.PressAsync(window, Key.Escape);
        await TestData.ClickAsync(till.Tiles[0].AddButton);
        await TestData.PressAsync(window, Key.F2);
        await TestData.PressAsync(window, Key.Enter);
        await TestData.UntilAsync(() => till.Payment is null, "the sale");
        Assert.Null(till.ReceiptPaper);
        Assert.Equal(4, SaleService.History(key, new SaleFilter()).Count);
    }

    private static async Task SellAsync(MainWindow window)
    {
        await TestData.ClickAsync(window.TillPage.Tiles[0].AddButton);
        await TestData.PressAsync(window, Key.F2);
        await TestData.PressAsync(window, Key.Enter);
        await TestData.UntilAsync(() => window.TillPage.ReceiptPaper is not null, "the receipt");
    }

    [AvaloniaFact]
    public async Task While_it_is_signed_nothing_changes_and_without_an_answer_it_goes_on()
    {
        var (host, key, window) = await NewAsync();
        var till = window.TillPage;
        host.SalesTime = TimeSpan.FromSeconds(3);
        FiscalTill.Patience = TimeSpan.FromMilliseconds(900);
        await TestData.ClickAsync(till.Tiles[0].AddButton);
        await TestData.PressAsync(window, Key.F2);
        await TestData.TypeAsync(window, "5");
        await TestData.PressAsync(window, Key.Enter);
        var payment = till.Payment!;
        Assert.True(payment.IsBooking);
        await TestData.TypeAsync(window, "77");
        await TestData.PressAsync(window, Key.Enter);
        await TestData.PressAsync(window, Key.Escape);
        Assert.Same(payment, till.Payment);
        Assert.Equal(Formats.Amount(150, payment.Cash.Currency), payment.ChangeText);
        Assert.False(payment.Confirm.IsEnabled);

        await TestData.UntilAsync(() => till.ReceiptPaper is not null, "the till goes on");
        Assert.Equal(FiscalTill.Alone, till.LastSale!.Fiscal!.Error);
        await TestData.UntilAsync(() => till.Message.Text?.Contains("TSE ist nicht erreichbar", StringComparison.Ordinal) == true, "the notice");

        // the answer came after all: the record is the host's, sold once
        await TestData.UntilAsync(() => SaleService.History(key, new SaleFilter()).Single().Sale.Fiscal!.IsSigned(), "what the host has");
        Assert.Single(host.SalesOf(key.ListId));
    }

    [AvaloniaFact]
    public async Task The_form_of_the_list_says_where_the_device_is_set_up()
    {
        var (host, key, window) = await NewAsync();
        window.ShowListForm(key);
        await TestData.SettleAsync();
        Assert.Contains("Mit TSE", window.ListForm.FiscalNote);
        Assert.False(window.ListForm.CurrencyBox.IsEnabled);
        Assert.Equal("Mit TSE geht nur der Euro.", window.ListForm.CurrencyNote);
        await TestData.ClickAsync(window.ListForm.FiscalButton);
        Assert.Equal("https://kasse.example.com/Tse", Assert.Single(_data.Opened));

        host.Protect(key.ListId, null);
        await TestData.UntilAsync(() => !ListService.Get(key).IsFiscal, "the device is off");
        await TestData.SettleAsync();
        Assert.Contains("kann die Liste eine zertifizierte TSE nutzen", window.ListForm.FiscalNote);
    }

    /// <summary>The code on the paper: black on white, with its light border, at least 30 mm wide, and every module where it belongs (203 dots to the inch, the smallest receipt printer).</summary>
    [AvaloniaTheory]
    [InlineData(72)]
    [InlineData(48)]
    public void The_code_is_printed_to_be_read(int millimetres)
    {
        var sale = SampleData.Signed(new Sale { Id = Guid.NewGuid(), Seller = new PersonName { Name = "Anna" }, SoldAt = DateTimeOffset.UnixEpoch, TotalCents = 350, Lines = [new SaleLine { Name = "Bier", PriceCents = 350, Quantity = 1, TotalCents = 350, TaxRate = 1900 }] });
        var row = Receipt.Rows(sale, new SaleList { Name = "Fest", Fiscal = SampleData.Seller }, TimeZoneInfo.Utc, "de").Single(one => one.Kind == ReceiptRowKind.Code);
        using var sheet = new ReceiptSheet([row], PaperWidths.Points(millimetres));
        var raster = sheet.Render(new PrintSlice(0, sheet.Height), 203, 0, (int)Math.Ceiling(sheet.Height / 72 * 203));
        bool Dark(int x, int y) => raster.Pixels[((y * raster.Width) + x) * 4] < 128;
        var dark = Enumerable.Range(0, raster.Width).Where(x => Enumerable.Range(0, raster.Height).Any(y => Dark(x, y))).ToList();
        var code = QrCode.Of(row.Left);
        var module = (dark[^1] - dark[0] + 1) / (double)code.Size;
        Assert.InRange((dark[^1] - dark[0] + 1) / 203d * 25.4, 30, 40);
        Assert.True(dark[0] >= 4 * module - 1 && raster.Width - dark[^1] >= 4 * module - 2, "the light border");
        var top = Enumerable.Range(0, raster.Height).First(y => Dark(dark[0] + 1, y));
        for (var y = 0; y < code.Size; y++)
        {
            for (var x = 0; x < code.Size; x++)
            {
                Assert.Equal(code[x, y], Dark((int)(dark[0] + ((x + 0.5) * module)), (int)(top + ((y + 0.5) * module))));
            }
        }
    }
}
