using TapSale.Core.Business;
using TapSale.Core.Infrastructure;
using TapSale.Core.Models;

namespace TapSale.Tests;

/// <summary>A till at a list with a certified security device (TSE; TapSale docs/APP-API.md "Security device"): the host signs, the till says when, waits a moment and goes on.</summary>
public sealed class FiscalTillTests : IDisposable
{
    private readonly TestData _data = new();

    public FiscalTillTests() => FiscalTill.Forget();

    public void Dispose()
    {
        FiscalTill.Forget();
        _data.Dispose();
    }

    /// <summary>A list of Anna at a server, with the device switched on in the browser.</summary>
    private async Task<(FakeTapSale Host, Connection Anna, Event Fair)> NewAsync()
    {
        var host = _data.AddServer();
        var anna = await TestData.ConnectAsync(host, FakeTapSale.Anna);
        var fair = TestData.NewEvent(anna);
        await TestData.Sync(anna);
        host.Protect(fair.Key.ListId, FakeTapSale.Club);
        await TestData.Sync(anna);
        Assert.True(ListService.Get(fair.Key).IsFiscal);
        return (host, anna, fair);
    }

    /// <summary>Taps products as the till does: every change of the order is followed.</summary>
    private static Cart CartAt(ListKey key)
    {
        var cart = new Cart();
        cart.Changed += (_, _) => FiscalTill.Follow(ListService.Get(key), cart);
        return cart;
    }

    private static async Task<Sale> PayAsync(Connection connection, ListKey key, Cart cart)
    {
        var draft = cart.Checkout(ListService.Get(key));
        var sale = SaleService.Complete(draft, draft.TotalCents);
        var signed = FiscalTill.SignedAsync(key, sale);
        cart.Sold();
        try
        {
            await TestData.Sync(connection);
        }
        catch (ApiException)
        {
            // no network: the till goes on
        }

        return await signed;
    }

    [Fact]
    public async Task An_order_is_begun_sold_and_signed()
    {
        var (host, anna, fair) = await NewAsync();
        var cart = CartAt(fair.Key);
        cart.Add(fair.Beer);
        await FiscalTill.LastStart;
        var order = cart.Order!;
        Assert.Equal([], host.Orders[order.Id]);
        cart.Add(fair.Sausage);
        Assert.Same(order, cart.Order); // one order, however much stands in it

        var sale = await PayAsync(anna, fair.Key, cart);
        Assert.Equal(order.Id, sale.Id);
        Assert.True(sale.Fiscal!.IsSigned());
        Assert.StartsWith("TAPSALE-", sale.Fiscal.Till, StringComparison.Ordinal);
        var sent = Assert.Single(host.Bodies.OfType<SalesInput>().Last().Sales);
        Assert.Equal((SettingsService.TillId, order.StartedAt, null), (sent.TillId, sent.StartedAt, sent.TseError));
        Assert.NotNull(host.Bodies.OfType<SalesInput>().Last().SentAt);
        Assert.Null(cart.Order);

        // kept, on the receipt, and the same after a new start
        TestData.Restart();
        var kept = SaleService.Find(fair.Key, sale.Id)!.Sale;
        Assert.Equal(sale.Fiscal, kept.Fiscal);
        var rows = PrintService.RowsOf(ListService.Get(fair.Key), kept);
        Assert.Equal("TSV Musterstadt e. V.", rows[0].Left);
        Assert.Contains(rows, row => row.Kind == ReceiptRowKind.Code && row.Left.StartsWith("V0;", StringComparison.Ordinal));
        Assert.DoesNotContain(rows, row => row.Left.Contains("Ohne TSE", StringComparison.Ordinal));
        Assert.Equal(sent.TillId, SettingsService.TillId); // the same till for good
        SettingsService.Reset();
        Assert.Equal(sent.TillId, SettingsService.TillId);
    }

    [Fact]
    public async Task An_order_given_up_is_told_with_what_stood_in_it()
    {
        var (host, anna, fair) = await NewAsync();
        var cart = CartAt(fair.Key);
        cart.SetQuantity(fair.Beer, 3);
        await FiscalTill.LastStart;
        var order = cart.Order!.Id;
        host.IsOffline = true;
        cart.Clear();
        Assert.Null(cart.Order);
        Assert.Equal(1, TestData.Pending(anna)); // it waits for the network, as everything does
        cart.Add(fair.Sausage);
        Assert.NotEqual(order, cart.Order!.Id);

        host.IsOffline = false;
        await TestData.Sync(anna);
        Assert.Equal(0, TestData.Pending(anna));
        Assert.Equal([(fair.Beer.Id, 3)], host.Orders[order]!.Select(line => (line.ProductId, line.Quantity)));
        Assert.NotNull(host.Bodies.OfType<FiscalAbortInput>().Single().SentAt);

        // one product after the other taken out again is the same
        cart.Remove(fair.Sausage);
        await TestData.Sync(anna);
        Assert.Equal([1], host.Bodies.OfType<FiscalAbortInput>().Last().Lines.Select(line => line.Quantity));

        // a host that refuses it (the list lost its device) leaves no note and holds up nothing
        cart.Add(fair.Beer);
        await FiscalTill.LastStart;
        host.Protect(fair.Key.ListId, null);
        cart.Clear();
        await TestData.Sync(anna);
        Assert.Equal(0, TestData.Pending(anna));
        Assert.Empty(RefusedService.List());
        cart.Add(fair.Beer);
        Assert.Null(cart.Order);
    }

    [Fact]
    public async Task Without_a_network_the_till_goes_on_and_nothing_is_signed_afterwards()
    {
        var (host, anna, fair) = await NewAsync();
        var outages = new List<bool>();
        void Heard(object? sender, (ListKey List, bool IsOut) outage) => outages.Add(outage.IsOut);
        FiscalTill.OutageChanged += Heard;
        try
        {
            var cart = CartAt(fair.Key);
            cart.Add(fair.Beer);
            await FiscalTill.LastStart;
            var first = await PayAsync(anna, fair.Key, cart);

            host.IsOffline = true;
            FiscalTill.Patience = TimeSpan.FromMilliseconds(200);
            cart.Add(fair.Beer);
            var alone = await PayAsync(anna, fair.Key, cart);
            Assert.Equal((FiscalTill.Alone, first.Fiscal!.Till, true), (alone.Fiscal!.Error, alone.Fiscal.Till, alone.Fiscal.IsTest));
            var rows = PrintService.RowsOf(ListService.Get(fair.Key), alone);
            Assert.Contains(rows, row => row.Left == "TSE ausgefallen");
            Assert.Contains(rows, row => row.Left == FiscalTill.Alone);
            Assert.Equal([true], outages);

            // the app ends, the network comes back: the host records it with the reason, and the till keeps what the host says
            TestData.Restart();
            host.IsOffline = false;
            await TestData.Sync(anna);
            Assert.Equal(FiscalTill.Alone, Assert.Single(host.Bodies.OfType<SalesInput>().Last().Sales).TseError);
            var kept = SaleService.Find(fair.Key, alone.Id)!.Sale.Fiscal!;
            Assert.Equal((FiscalTill.Alone, null, 2L), (kept.Error, kept.Signature, kept.Number));

            cart.Add(fair.Beer);
            await FiscalTill.LastStart;
            Assert.True((await PayAsync(anna, fair.Key, cart)).Fiscal!.IsSigned());
            Assert.Equal([true, false], outages);
        }
        finally
        {
            FiscalTill.OutageChanged -= Heard;
        }
    }

    [Fact]
    public async Task A_device_that_is_away_is_the_hosts_answer_and_a_slow_host_is_not_waited_for()
    {
        var (host, anna, fair) = await NewAsync();
        host.IsDeviceAway = true;
        var cart = CartAt(fair.Key);
        cart.Add(fair.Beer);
        Assert.Equal("Keine Verbindung zur TSE", (await PayAsync(anna, fair.Key, cart)).Fiscal!.Error);
        host.IsDeviceAway = false;

        // the answer comes after the customer went: the receipt said "not reached", the record is the host's
        host.SalesTime = TimeSpan.FromMilliseconds(700);
        FiscalTill.Patience = TimeSpan.FromMilliseconds(150);
        cart.Add(fair.Beer);
        var draft = cart.Checkout(ListService.Get(fair.Key));
        var sale = SaleService.Complete(draft, draft.TotalCents);
        var round = TestData.Sync(anna);
        var signed = await FiscalTill.SignedAsync(fair.Key, sale);
        Assert.Equal(FiscalTill.Alone, signed.Fiscal!.Error);
        await round;
        Assert.True(SaleService.Find(fair.Key, sale.Id)!.Sale.Fiscal!.IsSigned());
        Assert.Equal(0, TestData.Pending(anna));
    }

    [Fact]
    public async Task An_answer_that_got_lost_comes_with_the_next_try()
    {
        var (host, anna, fair) = await NewAsync();
        var cart = CartAt(fair.Key);
        cart.Add(fair.Beer);
        var sale = SaleService.Complete(cart.Checkout(ListService.Get(fair.Key)), 350);
        host.LosesAnswerOf = "POST sales";
        await Assert.ThrowsAsync<ApiException>(() => TestData.Sync(anna));
        Assert.True(FiscalTill.IsWaiting(SaleService.Find(fair.Key, sale.Id)!.Sale));
        await TestData.Sync(anna);
        Assert.Equal((1, true), (host.SalesOf(fair.Key.ListId).Count, SaleService.Find(fair.Key, sale.Id)!.Sale.Fiscal!.IsSigned()));
    }

    [Fact]
    public async Task Cash_and_cancellations_name_the_till_and_the_list_keeps_to_the_rules()
    {
        var (host, anna, fair) = await NewAsync();
        var shift = ShiftService.Open(fair.Key, "50");
        var cart = CartAt(fair.Key);
        cart.Add(fair.Beer);
        var sale = await PayAsync(anna, fair.Key, cart);
        SaleService.Cancel(fair.Key, sale.Id);
        ShiftService.Close(anna.Id, shift.Shift.Id, "50");
        await TestData.Sync(anna);
        Assert.Equal((SettingsService.TillId, true), (host.Bodies.OfType<ShiftInput>().Single().TillId, host.Bodies.OfType<ShiftInput>().Single().SentAt is not null));
        Assert.Equal(SettingsService.TillId, host.Bodies.OfType<CancelInput>().Single().TillId);
        Assert.Equal(SettingsService.TillId, host.Bodies.OfType<ShiftCloseInput>().Single().TillId);
        Assert.True(SaleService.History(fair.Key, new SaleFilter()).Single(row => row.IsCancellation).Sale.Fiscal!.IsSigned());

        // the euro, and the rates the device knows
        Assert.Equal(["EUR"], ListService.CurrenciesOf(fair.Key).Select(currency => currency.Code));
        var input = new ProductInput("Kaffee", "2,50", ProductKind.Product, null, "#C98A1B", "coffee", true, "8,1");
        Assert.Equal(nameof(Product.TaxRate), Assert.Throws<BusinessException>(() => ListService.SaveProduct(fair.Key, null, input)).Field);
        Assert.Equal(1900, ListService.SaveProduct(fair.Key, null, input with { Tax = "19" }).TaxRate);
        host.Protect(fair.Key.ListId, FakeTapSale.Club with { ExemptNote = null });
        await TestData.Sync(anna);
        Assert.Equal(nameof(Product.TaxRate), Assert.Throws<BusinessException>(() => ListService.SaveProduct(fair.Key, null, input with { Name = "Tee", Tax = "" })).Field);
        Assert.Equal("https://kasse.example.com/Tse", ConnectionService.FiscalPageOf(anna));
    }

    [Fact]
    public async Task A_list_without_a_device_sells_as_ever()
    {
        var host = _data.AddServer();
        var anna = await TestData.ConnectAsync(host, FakeTapSale.Anna);
        var fair = TestData.NewEvent(anna);
        var cart = CartAt(fair.Key);
        cart.Add(fair.Beer);
        Assert.Null(cart.Order);
        cart.Clear();
        cart.Add(fair.Beer);
        var sale = SaleService.Complete(cart.Checkout(ListService.Get(fair.Key)), 350);
        Assert.Null(sale.Fiscal);
        Assert.Same(sale, await FiscalTill.SignedAsync(fair.Key, sale));
        await TestData.Sync(anna);
        Assert.DoesNotContain(host.Requests, request => request.Contains(" tse/", StringComparison.Ordinal));
        Assert.Null(host.Bodies.OfType<SalesInput>().Single().Sales[0].TillId);
        Assert.Equal(Guid.Empty, SettingsService.Get().TillId);
    }

    [Fact]
    public async Task After_the_update_every_list_is_read_again_before_it_sells_without_a_device()
    {
        var (host, anna, fair) = await NewAsync();

        // the version before dropped the field, and the host says "nothing new" to its state
        TapSaleStore.Write(store =>
        {
            store.SaveConnection(store.FindConnection(anna.Id)! with { Reads = 3 });
            store.SaveList(anna.Id, store.FindList(fair.Key)! with { Fiscal = null });
        });
        Assert.False(ListService.Get(fair.Key).IsFiscal);
        await TestData.Sync(anna);
        Assert.True(ListService.Get(fair.Key).IsFiscal);
        Assert.Empty(host.Bodies);
    }
}
