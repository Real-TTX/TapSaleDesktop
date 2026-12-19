using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using TapSale.Core.Business;
using TapSale.Core.Models;
using TapSale.Dialogs;
using TapSale.Pages;

namespace TapSale.UiTests;

/// <summary>The till as a person uses it: by finger (the buttons) and by keyboard, in the window and in full screen.</summary>
public sealed class TillUiTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [AvaloniaFact]
    public async Task Tapping_products_paying_with_a_note_and_the_change()
    {
        var key = TestData.AddFair();
        var window = await _data.WindowAsync();
        var till = window.TillPage;
        Assert.Equal(["Bier", "Wurst", "Pfand", "Pfand zurück"], till.Tiles.Select(tile => tile.Product.Name));
        Assert.False(till.PayButton.IsEnabled);

        await TestData.ClickAsync(till.Tiles[0].AddButton);
        await TestData.ClickAsync(till.Tiles[0].AddButton);
        await TestData.ClickAsync(till.Tiles[2].AddButton);
        await TestData.ClickAsync(till.Tiles[2].AddButton);
        await TestData.ClickAsync(till.Tiles[2].RemoveButton);
        Assert.Equal((2, 1), (till.Tiles[0].Count, till.Tiles[2].Count));
        Assert.Equal(Money.Format(900, Currencies.Of("EUR"), "de"), till.TotalText);

        await TestData.ClickAsync(till.PayButton);
        var payment = till.Payment!;
        await TestData.ClickAsync(payment.Quick["5\u00a0€"]);
        Assert.False(payment.Confirm.IsEnabled);
        Assert.Contains("4,00", payment.ChangeText); // what is still missing
        await TestData.ClickAsync(payment.Quick["20\u00a0€"]);
        Assert.Contains("11,00", payment.ChangeText);
        await TestData.ClickAsync(payment.Confirm);

        Assert.Null(till.Payment);
        Assert.True(till.Cart.IsEmpty);
        var sale = Assert.Single(SaleService.History(key, new SaleFilter())).Sale;
        Assert.Equal((900, 2000, 1100), (sale.TotalCents, sale.TenderedCents, sale.ChangeCents));
        Assert.Equal(sale.Id, till.LastSale!.Id);
        await TestData.ClickAsync(till.Tiles[1].AddButton);
        Assert.Null(till.LastSale); // the next customer
    }

    [AvaloniaFact]
    public async Task The_keyboard_alone_sells()
    {
        var key = TestData.AddFair();
        var window = await _data.WindowAsync();
        var till = window.TillPage;

        // just start typing, Enter takes the first product found
        await TestData.TypeAsync(window, "wu");
        Assert.True(till.SearchBox.IsFocused);
        Assert.Equal("wu", till.SearchBox.Text);
        Assert.Equal("Wurst", Assert.Single(till.Tiles).Product.Name);
        await TestData.PressAsync(window, Key.Enter);
        Assert.Equal("", till.SearchBox.Text);
        Assert.Equal(1, till.Cart.ItemCount);
        till.PayButton.Focus();
        await TestData.PressAsync(window, Key.Add);
        Assert.Equal(2, till.Cart.ItemCount);
        await TestData.PressAsync(window, Key.Subtract);
        await TestData.PressAsync(window, Key.Add);

        await TestData.PressAsync(window, Key.F2);
        Assert.NotNull(till.Payment);
        await TestData.TypeAsync(window, "1");
        await TestData.TypeAsync(window, "05");
        await TestData.PressAsync(window, Key.Back);
        await TestData.TypeAsync(window, ",5");
        Assert.Equal(1050, till.Payment!.Cash.Cents);
        await TestData.PressAsync(window, Key.Enter);
        Assert.Equal((800, 1050), (till.LastSale!.TotalCents, till.LastSale.TenderedCents));

        // F2, Enter: exact cash
        await TestData.TypeAsync(window, "bier");
        await TestData.PressAsync(window, Key.Enter);
        await TestData.PressAsync(window, Key.F2);
        await TestData.PressAsync(window, Key.Enter);
        Assert.Equal((350, 350, 0), (till.LastSale.TotalCents, till.LastSale.TenderedCents, till.LastSale.ChangeCents));
        Assert.Equal(2, SaleService.History(key, new SaleFilter()).Count);
    }

    [AvaloniaFact]
    public async Task A_double_tap_on_complete_books_once()
    {
        var key = TestData.AddFair();
        var window = await _data.WindowAsync();
        var till = window.TillPage;
        till.Add(till.Tiles[0].Product);
        till.Pay();
        await TestData.SettleAsync();
        var payment = till.Payment!;
        payment.Book();
        payment.Book();
        await TestData.SettleAsync();
        Assert.Single(SaleService.History(key, new SaleFilter()));
    }

    [AvaloniaFact]
    public async Task More_deposit_back_than_bought_is_paid_out()
    {
        var key = TestData.AddFair();
        var window = await _data.WindowAsync();
        var till = window.TillPage;
        till.Cart.SetQuantity(till.Tiles[3].Product, 2);
        await TestData.PressAsync(window, Key.F2);
        Assert.True(till.Payment!.Confirm.IsEnabled);
        Assert.Empty(till.Payment.Quick);
        await TestData.PressAsync(window, Key.Enter);
        Assert.Equal(-400, Assert.Single(SaleService.History(key, new SaleFilter())).Sale.TotalCents);
    }

    [AvaloniaFact]
    public async Task Resetting_asks_first_unless_it_is_turned_off()
    {
        TestData.AddFair();
        var window = await _data.WindowAsync();
        var till = window.TillPage;
        till.Add(till.Tiles[0].Product);
        var reset = till.ResetAsync();
        await TestData.AnswerAsync(false);
        await reset;
        Assert.Equal(1, till.Cart.ItemCount);
        await TestData.PressAsync(window, Key.Delete, Ui.CommandKey.Modifier == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control);
        await TestData.AnswerAsync(true);
        Assert.True(till.Cart.IsEmpty);

        SettingsService.Update(settings => settings with { ConfirmReset = false });
        till.Add(till.Tiles[0].Product);
        await TestData.ClickAsync(till.ResetButton);
        Assert.Null(ConfirmDialog.Current);
        Assert.True(till.Cart.IsEmpty);
    }

    [AvaloniaFact]
    public async Task A_shift_is_opened_and_closed_with_the_difference()
    {
        TestData.AddFair();
        var window = await _data.WindowAsync();
        var till = window.TillPage;
        Assert.False(window.IsSelling);
        await TestData.PressAsync(window, Key.F4);
        await TestData.TypeAsync(window, "100");
        await TestData.PressAsync(window, Key.Enter);
        Assert.Null(till.Shift);
        Assert.True(window.IsSelling); // an update waits from now on

        till.Add(till.Tiles[0].Product);
        till.Pay();
        till.Payment!.Book();
        await TestData.ClickAsync(till.ShiftButton);
        Assert.Equal(10350, till.Shift!.ExpectedCents);
        till.Shift.NameBox.Text = "Abend";
        foreach (var digit in "104")
        {
            await TestData.ClickAsync(till.Shift.Keypad.KeyButton(digit.ToString()));
        }

        Assert.Contains("+0,50", till.Shift.DifferenceText);
        await TestData.ClickAsync(till.Shift.Confirm);
        var shift = Assert.Single(ReportService.Build(till.List!.Key).ByShift);
        Assert.Equal((10400, 50, "Abend"), (shift.CountedCents, shift.DifferenceCents, shift.Name));
        Assert.False(window.IsSelling);
    }

    [AvaloniaFact]
    public async Task Categories_filter_stand_as_sections_or_come_one_after_the_other()
    {
        var key = TestData.AddFair();
        var window = await _data.WindowAsync();
        var till = window.TillPage;
        Assert.Equal(4, till.CategoryButtons.Count); // Alle, Getränke, Essen, Weitere
        await TestData.ClickAsync(till.CategoryButtons[2]);
        Assert.Equal(["Wurst"], till.Tiles.Select(tile => tile.Product.Name));
        await TestData.ClickAsync(till.CategoryButtons[3]);
        Assert.Equal(["Pfand", "Pfand zurück"], till.Tiles.Select(tile => tile.Product.Name));

        till.ChooseCategory(null);
        ListService.Update(key, "Sommerfest", CategoryDisplayMode.Sections, true);
        await TestData.SettleAsync();
        Assert.Empty(till.CategoryButtons);
        Assert.Equal(4, till.Tiles.Count);

        ListService.Update(key, "Sommerfest", CategoryDisplayMode.Drilldown, true);
        await TestData.SettleAsync();
        Assert.Empty(till.Tiles);
        await TestData.ClickAsync(till.CategoryButtons[0]);
        Assert.Equal(["Bier"], till.Tiles.Select(tile => tile.Product.Name));
        await TestData.ClickAsync(till.CategoryButtons[0]); // back
        Assert.Equal(3, till.CategoryButtons.Count);

        SettingsService.Remember(settings => settings with { TillView = TillView.List });
        ListService.Update(key, "Sommerfest", CategoryDisplayMode.Filter, true);
        await TestData.SettleAsync();
        Assert.True(till.Tiles[0].Bounds.Width > 500); // one line per product
    }

    [AvaloniaFact]
    public async Task The_till_says_when_the_list_changed_under_an_order()
    {
        var key = TestData.AddFair();
        var window = await _data.WindowAsync();
        var till = window.TillPage;
        till.Add(till.Tiles[0].Product);
        till.Add(till.Tiles[1].Product);
        ListService.SetProductArchived(key, till.Tiles[1].Product.Id, archived: true);
        await TestData.SettleAsync();
        Assert.Contains("Wurst", till.Message.Text);
        Assert.Equal(1, till.Cart.ItemCount);

        // the price the customer was told stays while they pay
        till.Pay();
        await TestData.SettleAsync();
        var beer = till.Cart.Lines[0].Product;
        ListService.SaveProduct(key, beer.Id, new ProductInput("Bier", "5", ProductKind.Product, beer.CategoryId, beer.Color, beer.Icon));
        await TestData.SettleAsync();
        till.Payment!.Book();
        await TestData.SettleAsync();
        Assert.Equal(350, till.LastSale!.TotalCents);
        Assert.Equal(500, till.Tiles[0].Product.PriceCents);
    }

    [AvaloniaFact]
    public async Task A_finger_on_a_tile_is_not_disturbed_by_the_sales_of_other_tills()
    {
        var key = TestData.AddFair();
        var window = await _data.WindowAsync();
        var till = window.TillPage;
        till.Add(till.Tiles[1].Product);
        var tile = till.Tiles[0];
        var middle = tile.AddButton.TranslatePoint(new Point(40, 40), window)!.Value;
        window.MouseDown(middle, MouseButton.Left);
        DataEvents.Raise(DataChange.Sales);
        DataEvents.Raise(DataChange.Lists);
        await TestData.SettleAsync();
        Assert.Same(tile, till.Tiles[0]);
        window.MouseUp(middle, MouseButton.Left);
        await TestData.SettleAsync();
        Assert.Equal((2, 1), (till.Cart.ItemCount, tile.Count));

        // a change of the list itself makes them again
        ListService.SaveCategory(key, null, new CategoryInput("Neu", "#4C6FD1", "tag"));
        await TestData.SettleAsync();
        Assert.NotSame(tile, till.Tiles[0]);
        Assert.Equal(1, till.Tiles[0].Count);
    }

    [AvaloniaFact]
    public async Task A_shift_at_a_list_that_somebody_archived_can_still_be_closed()
    {
        var key = TestData.AddFair();
        var window = await _data.WindowAsync();
        ShiftService.Open(key, "50");
        Assert.Throws<BusinessException>(() => ListService.SetArchived(key, archived: true));
        TapSale.Core.Infrastructure.TapSaleStore.Write(store => store.SaveList(key.ConnectionId, store.FindList(key)! with { IsActive = false }));
        DataEvents.Raise(DataChange.Lists);
        await TestData.SettleAsync();
        var till = window.TillPage;
        Assert.Contains("archiviert", till.Message.Text);
        till.Add(till.Tiles[0].Product);
        Assert.False(till.PayButton.IsEnabled);
        till.ShowShift();
        till.Shift!.Cash.Set(5000);
        till.Shift.Save();
        await TestData.SettleAsync();
        Assert.Null(till.List);
    }

    [AvaloniaFact]
    public async Task Each_list_has_an_order_of_its_own()
    {
        var first = TestData.AddFair("A-Fest");
        var second = TestData.AddFair("B-Fest");
        var window = await _data.WindowAsync();
        var till = window.TillPage;
        Assert.Equal("B-Fest", window.ListTitle);
        till.Add(till.Tiles[0].Product);
        ListService.Open(first);
        await TestData.SettleAsync();
        Assert.Equal("A-Fest", window.ListTitle);
        Assert.True(till.Cart.IsEmpty);
        ListService.Open(second);
        await TestData.SettleAsync();
        Assert.Equal(1, till.Cart.ItemCount);
    }

    [AvaloniaFact]
    public async Task Full_screen_leaves_only_the_till_and_esc_ends_it()
    {
        TestData.AddFair();
        var window = await _data.WindowAsync();
        await TestData.PressAsync(window, Key.F11);
        Assert.True(window.IsFullScreen);
        Assert.False(window.Menu.IsVisible);
        Assert.Equal(WindowState.FullScreen, window.WindowState);

        // Esc closes the dialog first, then leaves full screen
        window.TillPage.Add(window.TillPage.Tiles[0].Product);
        await TestData.PressAsync(window, Key.F2);
        await TestData.PressAsync(window, Key.Escape);
        Assert.Null(window.TillPage.Payment);
        Assert.True(window.IsFullScreen);
        await TestData.PressAsync(window, Key.Escape);
        Assert.False(window.IsFullScreen);
        Assert.True(window.Menu.IsVisible);

        // "Vollbild beim Start": with a list, at the first showing only
        SettingsService.Update(settings => settings with { StartInFullScreen = true });
        var next = await _data.WindowAsync();
        next.ShowFromTray();
        Assert.True(next.IsFullScreen);
        next.ToggleFullScreen();
        next.ShowFromTray();
        Assert.False(next.IsFullScreen);
    }

    [AvaloniaFact]
    public async Task Closing_the_window_hides_it_or_ends_the_app()
    {
        TestData.AddFair();
        var window = await _data.WindowAsync();
        var ended = 0;
        window.ExitRequested += (_, _) => ended++;
        window.Close();
        Assert.False(window.IsVisible);
        Assert.Equal(0, ended);
        window.ShowFromTray();
        SettingsService.Update(settings => settings with { MinimizeToTray = false });
        window.Close();
        Assert.Equal(1, ended);
    }
}
