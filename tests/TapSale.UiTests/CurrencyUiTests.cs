using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using TapSale.Core.Business;
using TapSale.Core.Infrastructure;
using TapSale.Core.Models;
using TapSale.Pages;
using TapSale.Tests;

namespace TapSale.UiTests;

/// <summary>The windows in the currency of the list: the till, the payment with its notes, the shift, the numbers and the form of a list.</summary>
public sealed class CurrencyUiTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    private static ListKey Make(Guid connection, string name, string currency, string price)
    {
        var key = ListService.Create(connection, name, currency: currency).Key;
        ListService.SaveProduct(key, null, new ProductInput("Tee", price, ProductKind.Product, null, "#167D6D", "coffee"));
        return key;
    }

    /// <summary>No text of the button is wider than the button.</summary>
    private static bool Fits(Button button) =>
        button.GetVisualDescendants().OfType<TextBlock>().All(text => text.TextLayout.Width <= button.Bounds.Width - button.Padding.Left - button.Padding.Right + 0.5);

    [AvaloniaFact]
    public async Task Paying_in_dong_and_then_at_a_list_in_francs()
    {
        var here = ConnectionService.AddLocal("Anna").Id;
        var alps = Make(here, "Alpfest", "CHF", "4,50");
        var dong = Make(here, "Cho", "VND", "45.000");
        ListService.Open(dong);
        var window = await _data.WindowAsync();
        var till = window.TillPage;
        await TestData.ClickAsync(till.Tiles[0].AddButton);
        await TestData.ClickAsync(till.Tiles[0].AddButton);
        Assert.Equal("90.000\u00a0₫", till.TotalText);

        await TestData.ClickAsync(till.PayButton);
        var payment = till.Payment!;
        Assert.Equal(["Passend", "50.000\u00a0₫", "100.000\u00a0₫", "200.000\u00a0₫", "500.000\u00a0₫"], payment.Quick.Keys);
        Assert.All(payment.Quick.Values, button => Assert.True(Fits(button)));
        await TestData.ClickAsync(payment.Quick["200.000\u00a0₫"]);
        Assert.Contains("110.000", payment.ChangeText);

        // no comma among the keys: two noughts stand there
        payment.Cash.Clear();
        await TestData.ClickAsync(payment.Keypad.KeyButton("9"));
        await TestData.ClickAsync(payment.Keypad.KeyButton("00"));
        await TestData.ClickAsync(payment.Keypad.KeyButton("00"));
        Assert.Equal("90000\u00a0₫", payment.Keypad.Shown);
        await TestData.ClickAsync(payment.Confirm);
        var sale = Assert.Single(SaleService.History(dong, new SaleFilter())).Sale;
        Assert.Equal((90000, 90000, 0), (sale.TotalCents, sale.TenderedCents, sale.ChangeCents));
        window.ShowReport();
        await TestData.SettleAsync();
        Assert.Equal("90.000\u00a0₫", window.ReportPage.RevenueText);

        ListService.Open(alps);
        window.ShowTill();
        await TestData.SettleAsync();
        await TestData.ClickAsync(till.Tiles[0].AddButton);
        Assert.Equal("4,50\u00a0CHF", till.TotalText);
        await TestData.ClickAsync(till.PayButton);
        Assert.All(till.Payment!.Quick.Values, button => Assert.True(Fits(button)));
        await TestData.ClickAsync(till.Payment!.Quick["10\u00a0CHF"]);
        Assert.Contains("5,50", till.Payment!.ChangeText);
    }

    [AvaloniaFact]
    public async Task The_form_of_a_list_offers_what_it_can_have()
    {
        var host = _data.Network.Add(new FakeTapSale("https://kasse.example.com"));
        host.Features.Remove("currency");
        var pending = await ConnectionService.StartSignInAsync(ConnectionKind.Server, host.Url);
        host.Allow(pending.UserCode, FakeTapSale.Anna);
        await ConnectionService.CompleteSignInAsync(pending);
        var here = ConnectionService.AddLocal("Anna").Id;
        ListService.Open(Make(here, "Alpfest", "CHF", "4,50"));
        var window = await _data.WindowAsync();
        window.ShowListForm(null);
        await TestData.SettleAsync();
        var form = window.ListForm;
        form.ConnectionBox.SelectedIndex = ConnectionService.List().ToList().FindIndex(connection => connection.IsLocal);
        Assert.StartsWith("CHF – ", (string)form.CurrencyBox.SelectedItem!); // as the list that is open
        Assert.Equal(Currencies.All.Count, form.CurrencyBox.ItemCount);

        // a server of before knows only euros, and says so; back at this computer the choice is there again
        form.ConnectionBox.SelectedIndex = ConnectionService.List().ToList().FindIndex(connection => !connection.IsLocal);
        Assert.Equal((1, false), (form.CurrencyBox.ItemCount, form.CurrencyBox.IsEnabled));
        Assert.Contains("Update", form.CurrencyNote);
        form.ConnectionBox.SelectedIndex = ConnectionService.List().ToList().FindIndex(connection => connection.IsLocal);
        Assert.StartsWith("CHF – ", (string)form.CurrencyBox.SelectedItem!);

        form.CurrencyBox.SelectedIndex = form.CurrencyBox.Items.Cast<string>().ToList().FindIndex(text => text.StartsWith("HUF", StringComparison.Ordinal));
        form.NameBox.Text = "Falunap";
        await TestData.ClickAsync(form.SaveButton);
        var made = ListService.List().Single(entry => entry.Name == "Falunap");
        Assert.Equal("HUF", made.List.Currency);

        // once something was sold it stays, and the form says why
        var product = ListService.SaveProduct(made.Key, null, new ProductInput("Lángos", "2500", ProductKind.Product, null, "#167D6D", "food"));
        var cart = new Cart();
        cart.Add(product);
        SaleService.Complete(cart.Checkout(ListService.Get(made.Key)), 5000);
        window.ShowListForm(made.Key);
        await TestData.SettleAsync();
        Assert.Equal((1, false), (form.CurrencyBox.ItemCount, form.CurrencyBox.IsEnabled));
        Assert.Contains("eigene Liste", form.CurrencyNote);
        form.NameBox.Text = "Falunap 2";
        await TestData.ClickAsync(form.SaveButton);
        Assert.Equal(("Falunap 2", "HUF"), (ListService.Get(made.Key).Name, ListService.Get(made.Key).List.Currency));
    }
}
