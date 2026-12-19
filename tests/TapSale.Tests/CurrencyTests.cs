using System.Text;
using TapSale.Core.Business;
using TapSale.Core.Infrastructure;
using TapSale.Core.Models;

namespace TapSale.Tests;

/// <summary>Every list has one currency (docs/APP-API.md "Currency" of TapSale): here, at the host, and when a list moves.</summary>
public sealed class CurrencyTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    private static ProductInput Tea(string price) => new("Tee", price, ProductKind.Product, null, "#167D6D", "coffee");

    [Fact]
    public void Prices_cash_and_shifts_are_in_the_currency_of_the_list()
    {
        var here = ConnectionService.AddLocal("Anna");
        var key = ListService.Create(here.Id, "Matsuri", currency: "JPY").Key;
        Assert.Throws<BusinessException>(() => ListService.SaveProduct(key, null, Tea("3,50"))); // a yen has no parts
        var tea = ListService.SaveProduct(key, null, Tea("1.350"));
        Assert.Equal(1350, tea.PriceCents);
        Assert.Contains("15", Assert.Throws<BusinessException>(() => ShiftService.Open(key, "1,5")).Message);
        Assert.Equal(20000, ShiftService.Open(key, "20.000").Shift.OpeningCents);

        var sale = TestData.Sell(key, (tea, 2));
        Assert.Equal(2700, sale.TotalCents);
        Assert.Contains("2.700\u00a0¥", SaleService.ReceiptText(key, sale));
        Assert.Contains(";2;1350;2700;JPY", Encoding.UTF8.GetString(SaleService.ExportCsv(key, new SaleFilter())));

        // archiving writes the price again: it is the same one, and the same version
        var archived = ListService.SetProductArchived(key, tea.Id, true);
        Assert.Equal((1350L, tea.VersionId), (archived.PriceCents, archived.VersionId));
        Assert.Equal(22700, ShiftService.Close(here.Id, ShiftService.Current(key)!.Shift.Id, "22.700").Shift.CountedCents);

        var dinar = ListService.Create(here.Id, "Souk", currency: "KWD").Key;
        Assert.Equal(1250, ListService.SaveProduct(dinar, null, Tea("1,250")).PriceCents);
        Assert.Equal(nameof(SaleList.Currency), Assert.Throws<BusinessException>(() => ListService.Create(here.Id, "x", currency: "QQQ")).Field);
    }

    [Fact]
    public void The_currency_stays_once_something_was_sold_or_counted()
    {
        var here = ConnectionService.AddLocal("Anna");
        var fest = TestData.NewEvent(here);
        ListEntry Change(string code) => ListService.Update(fest.Key, "Sommerfest", CategoryDisplayMode.Filter, true, code);

        Assert.Equal("CHF", Change("CHF").List.Currency);
        Assert.Equal(350, ListService.Get(fest.Key).List.Products.Single(product => product.Name == "Bier").PriceCents); // the price keeps its number
        Assert.Throws<BusinessException>(() => Change("JPY")); // 350 would be another price
        Assert.DoesNotContain(ListService.CurrenciesOf(fest.Key), currency => currency.Digits != 2);
        Assert.Equal("CHF", ListService.SetArchived(fest.Key, false).List.Currency); // who says nothing changes nothing

        TestData.Sell(fest.Key, (fest.Beer, 1));
        Assert.Equal(nameof(SaleList.Currency), Assert.Throws<BusinessException>(() => Change("EUR")).Field);
        Assert.Equal(["CHF"], ListService.CurrenciesOf(fest.Key).Select(currency => currency.Code));

        var counted = ListService.Create(here.Id, "Basar").Key;
        Assert.Equal(Currencies.All.Count, ListService.CurrenciesOf(counted).Count);
        ShiftService.Open(counted, "10");
        Assert.Single(ListService.CurrenciesOf(counted));
    }

    [Fact]
    public async Task The_host_gets_the_currency_and_what_it_says_counts()
    {
        var host = _data.AddCloud();
        var anna = await TestData.ConnectAsync(host, FakeTapSale.Anna, ConnectionKind.MatCloud);
        var key = ListService.Create(anna.Id, "Alpfest", currency: "CHF").Key;
        await TestData.Sync(anna);
        Assert.Equal("CHF", Assert.Single(host.Lists).Currency);
        Assert.Equal("CHF", ListService.Get(key).List.Currency);

        // another device chose another one; this computer, which has not heard of it, only writes another name
        host.ChangeCurrency(key.ListId, "USD");
        ListService.Update(key, "Alpenfest", CategoryDisplayMode.Filter, true, "CHF");
        await TestData.Sync(anna);
        Assert.Equal(("Alpenfest", "USD"), (ListService.Get(key).List.Name, ListService.Get(key).List.Currency));
        ListService.Update(key, "Alpfest", CategoryDisplayMode.Filter, true, "CHF");

        // somebody sold there already: the host keeps the currency, and so does this computer
        var tea = ListService.SaveProduct(key, null, Tea("4,50"));
        await TestData.Sync(anna);
        ListService.Update(key, "Alpfest", CategoryDisplayMode.Filter, true, "EUR");
        host.Sell(key.ListId, FakeTapSale.Anna, AppClock.UtcNow, (tea.Id, 1));
        await TestData.Sync(anna);
        await TestData.Sync(anna);
        Assert.Equal("CHF", ListService.Get(key).List.Currency);
        Assert.Equal("currency_fixed", Assert.Single(RefusedService.List()).Error);
    }

    [Fact]
    public async Task A_server_of_before_never_gets_a_list_in_another_currency()
    {
        var host = _data.AddServer();
        host.Features.Remove("currency");
        var anna = await TestData.ConnectAsync(host, FakeTapSale.Anna);
        Assert.Equal(nameof(SaleList.Currency), Assert.Throws<BusinessException>(() => ListService.Create(anna.Id, "Alpfest", currency: "CHF")).Field);
        var euro = ListService.Create(anna.Id, "Sommerfest").Key;
        Assert.Single(ListService.CurrenciesOf(euro));

        var here = ConnectionService.AddLocal("Anna");
        var alps = ListService.Create(here.Id, "Alpfest", currency: "CHF");
        var refused = await Assert.ThrowsAsync<BusinessException>(() => TransferService.MoveAsync(alps.Key, anna.Id));
        Assert.Contains("Euro", refused.Message);
        Assert.NotNull(ListService.Find(alps.Key));
        Assert.DoesNotContain(host.Lists, list => list.Name == "Alpfest");

        // the server got its update: the transfer asks it and goes on
        host.Features.Add("currency");
        var moved = await TransferService.MoveAsync(alps.Key, anna.Id);
        await TestData.Sync(anna);
        Assert.Equal("CHF", host.Lists.Single(list => list.Name == "Alpfest").Currency);
        Assert.Equal("CHF", ListService.Get(moved.Key).List.Currency);
    }

    [Fact]
    public async Task A_refused_sale_keeps_its_currency_also_without_its_list()
    {
        var host = _data.AddServer();
        var ben = await TestData.ConnectAsync(host, FakeTapSale.Ben);
        var list = ListService.Create(ben.Id, "Matsuri", currency: "JPY").Key;
        var tea = ListService.SaveProduct(list, null, Tea("350"));
        await TestData.Sync(ben);
        host.Share(list.ListId, FakeTapSale.Anna, ListRole.Seller);
        var anna = await TestData.ConnectAsync(host, FakeTapSale.Anna);
        await TestData.Sync(anna);
        var key = new ListKey(anna.Id, list.ListId);
        TestData.Sell(key, (tea, 3));
        host.Share(list.ListId, FakeTapSale.Anna, null); // not hers any more
        await TestData.Sync(anna);
        Assert.Null(ListService.Find(key));
        var entry = Assert.Single(RefusedService.List(), refused => refused.IsSale);
        Assert.Equal(("JPY", 1050L), (entry.Currency, entry.Sale!.TotalCents));
        Assert.Contains(";3;350;1050;JPY", Encoding.UTF8.GetString(RefusedService.ExportCsv([entry])));
    }
}
