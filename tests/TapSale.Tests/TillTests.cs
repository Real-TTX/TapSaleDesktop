using TapSale.Core.Business;
using TapSale.Core.Infrastructure;
using TapSale.Core.Models;

namespace TapSale.Tests;

/// <summary>Selling on this computer, without any network: the order, the sale on the disk, shifts, cancellations, history, reports and export.</summary>
public sealed class TillTests : IDisposable
{
    private readonly TestData _data = new();
    private readonly Connection _here = ConnectionService.AddLocal("Anna");

    public void Dispose() => _data.Dispose();

    [Fact]
    public void A_sale_is_on_the_disk_with_names_prices_and_change()
    {
        var fest = TestData.NewEvent(_here);
        var cart = new Cart();
        cart.Add(fest.Beer);
        cart.Add(fest.Beer);
        cart.Add(fest.Deposit);
        Assert.Equal(900, cart.TotalCents);

        var sale = SaleService.Complete(cart.Checkout(ListService.Get(fest.Key)), 1000);
        TestData.Restart();

        var kept = SaleService.Find(fest.Key, sale.Id)!;
        Assert.Equal((900, 1000, 100), (kept.Sale.TotalCents, kept.Sale.TenderedCents, kept.Sale.ChangeCents));
        Assert.Equal(["Bier", "Pfand"], kept.Sale.Lines.Select(line => line.Name));
        Assert.Equal(("Anna", "KASSE-1"), (kept.Sale.Seller.Name, kept.Sale.Device));
        Assert.False(kept.IsPending); // nothing is ever sent from this computer
        Assert.Equal(0, TestData.Pending(_here));
    }

    [Fact]
    public void A_double_click_sells_once()
    {
        var fest = TestData.NewEvent(_here);
        var cart = new Cart();
        cart.Add(fest.Beer);
        var draft = cart.Checkout(ListService.Get(fest.Key));

        var ids = new Sale[8];
        Parallel.For(0, ids.Length, index => ids[index] = SaleService.Complete(draft, 500));

        Assert.Single(ids.Select(sale => sale.Id).Distinct());
        Assert.Single(SaleService.History(fest.Key, new SaleFilter()));
    }

    [Fact]
    public void A_crash_while_writing_leaves_nothing_half_and_the_same_order_can_be_booked_again()
    {
        var fest = TestData.NewEvent(_here);
        var cart = new Cart();
        cart.Add(fest.Beer);
        var draft = cart.Checkout(ListService.Get(fest.Key));

        TapSaleStore.BeforeCommitForTests = () => throw new IOException("The power went out.");
        Assert.Throws<IOException>(() => SaleService.Complete(draft, 350));
        TapSaleStore.BeforeCommitForTests = null;
        TestData.Restart();
        Assert.Empty(SaleService.History(fest.Key, new SaleFilter()));

        SaleService.Complete(draft, 350);
        Assert.Single(SaleService.History(fest.Key, new SaleFilter()));
    }

    [Fact]
    public void Too_little_cash_is_refused_and_a_payout_takes_none()
    {
        var fest = TestData.NewEvent(_here);
        var cart = new Cart();
        cart.Add(fest.Sausage);
        var error = Assert.Throws<BusinessException>(() => SaleService.Complete(cart.Checkout(ListService.Get(fest.Key)), 399));
        Assert.Equal(nameof(Sale.TenderedCents), error.Field);

        cart.Clear();
        cart.SetQuantity(fest.DepositReturn, 3);
        var draft = cart.Checkout(ListService.Get(fest.Key));
        Assert.True(draft.IsPayout);
        var payout = SaleService.Complete(draft, null);
        Assert.Equal((-600, null, null), (payout.TotalCents, payout.TenderedCents, payout.ChangeCents));
    }

    [Fact]
    public void The_order_follows_the_list()
    {
        var fest = TestData.NewEvent(_here);
        var cart = new Cart();
        cart.Add(fest.Beer);
        cart.Add(fest.Sausage);
        cart.Add(fest.Deposit);

        ListService.SetProductArchived(fest.Key, fest.Sausage.Id, archived: true);
        ListService.SaveProduct(fest.Key, fest.Beer.Id, new ProductInput("Bier", "3,80", ProductKind.Product, fest.Drinks.Id, "#C98A1B", "beer"));
        var notes = cart.Follow(ListService.Get(fest.Key).List);

        Assert.Equal(["Bier", "Pfand"], cart.Lines.Select(line => line.Product.Name));
        Assert.Equal(580, cart.TotalCents);
        Assert.Equal(2, notes.Count);
        Assert.Contains("3,80", notes[0]);
        Assert.Contains("Wurst", notes[1]);
        Assert.Empty(cart.Follow(ListService.Get(fest.Key).List));

        // the order can be paid: nothing in it is unknown to the list (REVIEW.md 9)
        Assert.Equal(580, SaleService.Complete(cart.Checkout(ListService.Get(fest.Key)), 600).TotalCents);
    }

    [Fact]
    public void A_price_that_changes_while_the_customer_pays_does_not_change_the_sale()
    {
        var fest = TestData.NewEvent(_here);
        var cart = new Cart();
        cart.Add(fest.Beer);
        var draft = cart.Checkout(ListService.Get(fest.Key));
        ListService.SaveProduct(fest.Key, fest.Beer.Id, new ProductInput("Bier", "5", ProductKind.Product, null, "#C98A1B", "beer"));

        Assert.Equal(350, SaleService.Complete(draft, 350).Lines.Single().PriceCents);
        Assert.Equal(500, TestData.Sell(fest.Key, (ListService.Get(fest.Key).List.Products.Single(product => product.Name == "Bier"), 1)).TotalCents);
    }

    [Fact]
    public void An_order_holds_at_most_999_of_a_product()
    {
        var fest = TestData.NewEvent(_here);
        var cart = new Cart();
        Assert.True(cart.SetQuantity(fest.Beer, 999));
        Assert.False(cart.Add(fest.Beer));
        Assert.Equal(999, cart.ItemCount);
        Assert.True(cart.SetQuantity(fest.Beer, 0));
        Assert.True(cart.IsEmpty);
        Assert.False(cart.Remove(fest.Beer));
    }

    [Fact]
    public void A_shift_counts_its_sales_and_closes_with_the_difference()
    {
        var fest = TestData.NewEvent(_here);
        TestData.Sell(fest.Key, (fest.Beer, 1)); // before the shift: not in it
        var opened = ShiftService.Open(fest.Key, "150");
        Assert.Throws<BusinessException>(() => ShiftService.Open(fest.Key, "10"));

        TestData.Sell(fest.Key, (fest.Beer, 2), (fest.Deposit, 2));
        TestData.Sell(fest.Key, (fest.DepositReturn, 1));
        var current = ShiftService.Current(fest.Key)!;
        Assert.Equal(15000 + 1100 - 200, current.Row.ExpectedCents);

        var closed = ShiftService.Close(_here.Id, opened.Shift.Id, "158,50", "Abend");
        Assert.Equal((-50, "Abend"), (closed.Row.DifferenceCents, closed.Shift.Name));
        Assert.Null(ShiftService.Current(fest.Key));
        Assert.Throws<BusinessException>(() => ShiftService.Close(_here.Id, opened.Shift.Id, "158,50"));

        // the shift as a whole: its row, its sales by filter and by its name, its report
        Assert.Equal(closed.Row, Assert.Single(ShiftService.List(fest.Key)).Row);
        Assert.Equal(3, SaleService.History(fest.Key, new SaleFilter()).Count);
        Assert.Equal(2, SaleService.History(fest.Key, new SaleFilter(ShiftId: opened.Shift.Id)).Count);
        Assert.Equal(2, SaleService.History(fest.Key, new SaleFilter(Text: "abend")).Count);
        Assert.Equal(900, ReportService.Build(fest.Key, shiftId: opened.Shift.Id).RevenueCents);
        Assert.Throws<BusinessException>(() => ShiftService.Open(fest.Key, "1.234"));
        Assert.Throws<BusinessException>(() => ShiftService.Open(fest.Key, "-5"));
    }

    [Fact]
    public void A_cancellation_is_the_opposite_sale_once_and_leaves_a_closed_shift_alone()
    {
        var fest = TestData.NewEvent(_here);
        var shift = ShiftService.Open(fest.Key, "100").Shift;
        var sale = TestData.Sell(fest.Key, (fest.Beer, 2));
        ShiftService.Close(_here.Id, shift.Id, "107");

        var cancellation = SaleService.Cancel(fest.Key, sale.Id);
        Assert.Equal((-700, null), (cancellation.TotalCents, cancellation.ShiftId));
        Assert.Equal(0, ShiftService.Find(_here.Id, shift.Id)!.Row.DifferenceCents);
        Assert.Throws<BusinessException>(() => SaleService.Cancel(fest.Key, sale.Id));
        Assert.Throws<BusinessException>(() => SaleService.Cancel(fest.Key, cancellation.Id));

        var history = SaleService.History(fest.Key, new SaleFilter());
        Assert.Equal(2, history.Count);
        Assert.True(history.Single(entry => !entry.IsCancellation).IsCancelled);
    }

    [Fact]
    public void The_history_filters_by_day_seller_product_and_text()
    {
        var fest = TestData.NewEvent(_here);
        AppClock.Pin(new DateTimeOffset(2026, 12, 18, 23, 30, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 18, 23, 30, 0))));
        TestData.Sell(fest.Key, (fest.Beer, 1));
        AppClock.Pin(new DateTimeOffset(2026, 12, 19, 0, 30, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 19, 0, 30, 0))));
        var sausage = TestData.Sell(fest.Key, (fest.Sausage, 2));

        // a day ends at midnight here, not in UTC (REVIEW.md 10)
        Assert.Equal(350, Assert.Single(SaleService.History(fest.Key, new SaleFilter(To: new DateOnly(2026, 12, 18)))).Sale.TotalCents);
        Assert.Equal(800, Assert.Single(SaleService.History(fest.Key, new SaleFilter(From: new DateOnly(2026, 12, 19)))).Sale.TotalCents);
        Assert.Single(SaleService.History(fest.Key, new SaleFilter(ProductId: fest.Beer.Id)));
        Assert.Single(SaleService.History(fest.Key, new SaleFilter(Text: "wurst")));
        Assert.Single(SaleService.History(fest.Key, new SaleFilter(Text: SaleService.NumberOf(sausage.Id))));
        Assert.Empty(SaleService.History(fest.Key, new SaleFilter(SellerId: "somebody")));
        Assert.Equal(["Anna"], SaleService.Sellers(fest.Key).Select(person => person.Name));
        Assert.Equal(new DateOnly(2026, 12, 19), ReportService.Today(fest.Key));
    }

    [Fact]
    public void Reports_the_export_and_the_receipt_say_the_same()
    {
        var fest = TestData.NewEvent(_here);
        ListService.SaveProduct(fest.Key, fest.Sausage.Id, new ProductInput("=SUMME(A1)", "4", ProductKind.Product, null, "#B4532A", "sausage"));
        var sale = TestData.Sell(fest.Key, (fest.Beer, 3), (fest.Deposit, 3));
        TestData.Sell(fest.Key, (ListService.Get(fest.Key).List.Products.Single(product => product.Name.StartsWith('=')), 1));

        var report = ReportService.Build(fest.Key);
        Assert.Equal((2050, 2, 1025), (report.RevenueCents, report.SaleCount, ReportService.AverageCents(report)));
        Assert.Equal("Bier", report.ByProduct[0].Name);

        var bytes = SaleService.ExportCsv(fest.Key, new SaleFilter());
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        var csv = System.Text.Encoding.UTF8.GetString(bytes);
        Assert.Contains(";3;3,50;10,50", csv);
        Assert.Contains("\"'=SUMME(A1)\"", csv); // never a formula (REVIEW.md 15)

        var receipt = SaleService.ReceiptText(fest.Key, sale);
        Assert.Contains("Sommerfest", receipt);
        Assert.Contains("Bier", receipt);
        Assert.Contains("3 × 3,50\u00a0€: 10,50", receipt);
        Assert.Contains("Summe: 16,50", receipt);
        Assert.Contains("Ohne TSE", receipt);
    }
}
