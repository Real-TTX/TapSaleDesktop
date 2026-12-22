using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using MatDesktop;
using TapSale.Core.Business;
using TapSale.Core.Infrastructure;
using TapSale.Core.Models;
using TapSale.Dialogs;
using TapSale.Pages;
using TapSale.Tests;

namespace TapSale.UiTests;

/// <summary>The pages beside the till: the first start, connections, lists with their products and people, the history, the report, what was refused, the settings.</summary>
public sealed class PageTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [AvaloniaFact]
    public async Task The_first_start_needs_one_click_for_this_computer_and_leads_to_the_first_product()
    {
        var window = await _data.WindowAsync();
        Assert.IsType<ConnectPage>(window.CurrentPage);
        await TestData.ClickAsync(window.ConnectPage.LocalCard);
        Assert.True(Assert.Single(ConnectionService.List()).IsLocal);

        var form = Assert.IsType<ListForm>(window.CurrentPage);
        await TestData.ClickAsync(form.SaveButton);
        Assert.NotNull(form.Fields.Find(nameof(SaleList.Name))!.Error);
        form.NameBox.Text = "Basar";
        form.ModeCards.SelectedKey = "sections";
        await TestData.ClickAsync(form.SaveButton);
        Assert.Equal(("Basar", CategoryDisplayMode.Sections), (ListService.Current!.Name, ListService.Current.List.CategoryDisplayMode));

        await TestData.ClickAsync(form.AddProductButton);
        var product = Assert.IsType<ProductForm>(window.CurrentPage);
        product.NameBox.Text = "Kuchen";
        product.PriceBox.Text = "zwei";
        await TestData.ClickAsync(product.SaveButton);
        Assert.Contains("kein Preis", product.Fields.Find(nameof(Product.PriceCents))!.Error);
        product.PriceBox.Text = "2.20";
        await TestData.ClickAsync(product.Colors.ButtonOf("#B04A8B"));
        await TestData.ClickAsync(product.Icons.ButtonOf("dessert"));
        await TestData.ClickAsync(product.SaveAndNewButton);
        product.NameBox.Text = "Becher";
        product.PriceBox.Text = "1";
        product.KindCards.SelectedKey = "1";
        await TestData.ClickAsync(product.SaveButton);

        Assert.IsType<ListForm>(window.CurrentPage);
        Assert.Equal([("Kuchen", 220, ProductKind.Product, "#B04A8B", "dessert"), ("Becher", 100, ProductKind.DepositCharge, "#167D6D", "tag")],
            ListService.ProductsOf(ListService.Current!.List).Select(item => (item.Name, (int)item.PriceCents, item.Kind, item.Color, item.Icon)));
        window.ShowTill();
        await TestData.SettleAsync();
        Assert.Equal(2, window.TillPage.Tiles.Count);
    }

    [AvaloniaFact]
    public async Task Signing_in_at_a_server_shows_the_code_opens_the_browser_and_loads_the_lists()
    {
        var host = _data.Network.Add(new FakeTapSale("https://kasse.example.com"));
        var window = await _data.WindowAsync();
        var page = window.ConnectPage;
        await TestData.ClickAsync(page.ServerCard);
        await TestData.ClickAsync(page.SignInButton);
        await TestData.UntilAsync(() => page.Fields.Find(nameof(Connection.ServerUrl))!.Error is not null, "the error at the address");

        page.AddressBox.Text = "kasse.example.com";
        await TestData.ClickAsync(page.SignInButton);
        await TestData.UntilAsync(() => page.IsWaiting, "the code");
        Assert.Equal(host.LastCode, page.CodeText);
        Assert.EndsWith($"code={page.CodeText}", Assert.Single(_data.Opened));
        await TestData.ClickAsync(page.CancelButton);
        await TestData.UntilAsync(() => !page.IsWaiting, "the end of the sign-in");

        await TestData.ClickAsync(page.SignInButton);
        await TestData.UntilAsync(() => page.IsWaiting, "the second code");
        host.Allow(host.LastCode!, FakeTapSale.Anna);
        await TestData.UntilAsync(() => window.CurrentPage is TillPage, "the till");
        Assert.Contains("Anna Berger", window.TillPage.Message.Text);
        Assert.Equal("kasse.example.com", ConnectionService.NameOf(Assert.Single(ConnectionService.List())));
    }

    [AvaloniaFact]
    public async Task A_signed_out_connection_offers_the_sign_in_and_keeps_everything()
    {
        var host = _data.Network.Add(new FakeTapSale(Connection.DefaultCloudUrl, ConnectionKind.MatCloud));
        var pending = await ConnectionService.StartSignInAsync(ConnectionKind.MatCloud, null);
        host.Allow(pending.UserCode, FakeTapSale.Anna);
        var connection = await ConnectionService.CompleteSignInAsync(pending);
        var key = ListService.Create(connection.Id, "Markt").Key;
        TestData.Fill(key);
        ConnectionService.SignedOut(connection.Id);

        var window = await _data.WindowAsync();
        Assert.Contains("abgemeldet", window.ConnectionText.Text);
        await TestData.ClickAsync(window.ConnectionButton);
        Assert.Equal(SettingsPage.ConnectionsTab, window.SettingsPage.CurrentTab);
        await TestData.ClickAsync(ButtonOf(window.SettingsPage.ConnectionCards, "Neu anmelden"));
        var page = Assert.IsType<ConnectPage>(window.CurrentPage);
        Assert.False(page.AddressBox.IsEnabled);
        await TestData.ClickAsync(page.SignInButton);
        await TestData.UntilAsync(() => page.IsWaiting, "the code");
        host.Allow(host.LastCode!, FakeTapSale.Anna);
        await TestData.UntilAsync(() => window.CurrentPage is SettingsPage, "the settings");
        Assert.False(ConnectionService.Get(connection.Id).IsSignedOut);
        Assert.Equal(7, TapSaleStore.Read(store => store.PendingCount(connection.Id)));
        await SyncService.RoundAsync(connection.Id);
        Assert.Equal(4, host.Lists.Single().Products.Count);

        // Trennen says what is at the host and removes it here
        await TestData.SettleAsync();
        ButtonOf(window.SettingsPage.ConnectionCards, "Trennen").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await TestData.AnswerAsync(true);
        await TestData.UntilAsync(() => ConnectionService.List().Count == 0, "the disconnection");
        Assert.Single(host.Lists);
    }

    [AvaloniaFact]
    public async Task Products_are_dragged_into_their_order()
    {
        var key = TestData.AddFair();
        var window = await _data.WindowAsync();
        window.ShowListForm(key, ListForm.ProductsTab);
        await TestData.SettleAsync();
        var table = window.ListForm.ProductTable;
        Point Middle(int index) => table.List.ContainerFromIndex(index)!.TranslatePoint(new Point(120, 20), window)!.Value;
        window.MouseDown(Middle(0), MouseButton.Left);
        window.MouseMove(Middle(1));
        Assert.True(table.IsDragging);
        window.MouseMove(Middle(2) + new Point(0, 14));
        window.MouseUp(Middle(2) + new Point(0, 14), MouseButton.Left);
        await TestData.SettleAsync();
        string[] Names() => [.. ListService.ProductsOf(ListService.Get(key).List).Select(product => product.Name)];
        Assert.Equal(["Wurst", "Pfand", "Bier", "Pfand zurück"], Names());

        // Esc puts it back, Alt+arrows move it
        window.MouseDown(Middle(0), MouseButton.Left);
        window.MouseMove(Middle(3));
        table.List.Focus();
        await TestData.PressAsync(window, Key.Escape);
        window.MouseUp(Middle(3), MouseButton.Left);
        Assert.Equal(["Wurst", "Pfand", "Bier", "Pfand zurück"], Names());
        Assert.IsType<ListForm>(window.CurrentPage); // Esc ended the drag, not the page
        await TestData.SettleAsync();
        table.SelectedItem = table.List.Items.OfType<Product>().First(product => product.Name == "Bier");
        table.List.ContainerFromItem(table.SelectedItem!)!.Focus();
        await TestData.PressAsync(window, Key.Up, RawInputModifiers.Alt);
        Assert.Equal(["Wurst", "Bier", "Pfand", "Pfand zurück"], Names());
    }

    [AvaloniaFact]
    public async Task A_sold_product_is_archived_and_a_picture_is_made_smaller()
    {
        var key = TestData.AddFair();
        var window = await _data.WindowAsync();
        window.TillPage.Add(window.TillPage.Tiles[0].Product);
        window.TillPage.Pay();
        window.TillPage.Payment!.Book();

        window.ShowListForm(key, ListForm.ProductsTab);
        await TestData.SettleAsync();
        var beer = window.ListForm.ProductTable.List.Items.OfType<Product>().First();
        window.ShowProductForm(key, beer.Id);
        await TestData.SettleAsync();
        Assert.False(window.ProductForm.DeleteButton.IsVisible);
        _data.OpenedFiles.Add(Path.Combine(Repository.Root, "branding", "png", "tapsale-1024.png"));
        await TestData.ClickAsync(window.ProductForm.ChoosePictureButton);
        await TestData.ClickAsync(window.ProductForm.SaveButton);
        var product = ListService.Get(key).List.Products.First(item => item.Id == beer.Id);
        using (var picture = new Avalonia.Media.Imaging.Bitmap(new MemoryStream(ListService.ImageOf(key, product)!)))
        {
            Assert.Equal(640, picture.PixelSize.Width);
        }

        _data.OpenedFiles[0] = Path.Combine(Repository.Root, "TapSale.slnx");
        window.ShowProductForm(key, beer.Id);
        await TestData.SettleAsync();
        await TestData.ClickAsync(window.ProductForm.ChoosePictureButton);
        Assert.NotNull(window.ProductForm.Fields.Find(nameof(Product.ImageId))!.Error);
        window.GoBack();
        await TestData.SettleAsync();

        window.ListForm.ProductTable.SelectedItem = window.ListForm.ProductTable.List.Items.OfType<Product>().First(item => item.Id == beer.Id);
        await TestData.ClickAsync(window.ListForm.ArchiveProductButton);
        Assert.Equal(3, window.ListForm.ProductTable.ItemCount);
    }

    [AvaloniaFact]
    public async Task Lists_are_copied_archived_and_deleted_by_their_name()
    {
        var key = TestData.AddFair();
        var window = await _data.WindowAsync();
        window.TillPage.Add(window.TillPage.Tiles[0].Product);
        window.TillPage.Pay();
        window.TillPage.Payment!.Book();
        window.ShowLists(key);
        await TestData.SettleAsync();
        var page = window.ListsPage;
        Assert.True(page.MoveButton.IsVisible);
        Assert.False(page.LeaveButton.IsVisible);

        page.DuplicateButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => AskTextDialog.Current is not null, "the question for the name");
        AskTextDialog.Current!.Answer("Winterfest");
        await TestData.UntilAsync(() => page.Table.ItemCount == 2, "the copy");
        Assert.Equal("Winterfest", page.Table.SelectedItem!.Name);
        await TestData.ClickAsync(page.ArchiveButton);
        Assert.Equal(1, page.Table.ItemCount);
        page.ArchivedSwitch.IsChecked = true;
        await TestData.SettleAsync();
        Assert.Equal(2, page.Table.ItemCount);

        page.Choose(key);
        page.DeleteButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => AskTextDialog.Current is not null, "the question for the name of the list");
        AskTextDialog.Current!.Answer("falsch");
        await TestData.SettleAsync();
        Assert.NotNull(ListService.Find(key));
        Assert.Contains("Namen", page.Message.Text);
        page.DeleteButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await TestData.UntilAsync(() => AskTextDialog.Current is not null, "the question again");
        AskTextDialog.Current!.Answer("Sommerfest");
        await TestData.UntilAsync(() => ListService.Find(key) is null, "the deletion");
    }

    [AvaloniaFact]
    public async Task A_list_moves_to_a_server_and_is_shared_there()
    {
        var key = TestData.AddFair();
        var host = _data.Network.Add(new FakeTapSale("https://kasse.example.com"));
        var pending = await ConnectionService.StartSignInAsync(ConnectionKind.Server, host.Url);
        host.Allow(pending.UserCode, FakeTapSale.Anna);
        var server = await ConnectionService.CompleteSignInAsync(pending);
        var window = await _data.WindowAsync();
        window.ShowListForm(key, ListForm.ShareTab);
        await TestData.SettleAsync();
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), button => button == window.ListForm.Members.AddButton && button.IsEffectivelyVisible);
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Nur auf diesem Computer" && text.IsEffectivelyVisible); // it says where to

        window.ShowLists(key);
        var moving = window.ListsPage.MoveAsync(ListService.Get(key), server);
        await TestData.AnswerAsync(true);
        await moving;
        var moved = ListService.List().Single();
        Assert.Equal(server.Id, moved.Connection.Id);
        await SyncService.RoundAsync(server.Id);

        window.ShowListForm(moved.Key, ListForm.ShareTab);
        var members = window.ListForm.Members;
        await TestData.UntilAsync(() => members.Table.ItemCount == 1, "the owner");
        members.PersonBox.Text = "nobody@example.com";
        await TestData.ClickAsync(members.AddButton);
        await TestData.UntilAsync(() => members.Fields.Find(nameof(MemberInput.Person))!.Error is not null, "the error at the person");
        members.PersonBox.Text = "ben@example.com";
        await TestData.ClickAsync(members.AddButton);
        await TestData.UntilAsync(() => members.Table.ItemCount == 2, "Ben");
        members.Table.SelectedItem = members.Table.List.Items.OfType<ListMember>().First(member => member.Name == "Ben Koch");
        await TestData.ClickAsync(members.ChangeRoleButton);
        await TestData.UntilAsync(() => members.Table.List.Items.OfType<ListMember>().Any(member => member is { Name: "Ben Koch", Role: ListRole.Manager }), "the role");
        members.Table.SelectedItem = members.Table.List.Items.OfType<ListMember>().First(member => member.Name == "Ben Koch");
        members.RemoveButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await TestData.AnswerAsync(true);
        await TestData.UntilAsync(() => members.Table.ItemCount == 1, "Ben gone");
    }

    [AvaloniaFact]
    public async Task What_a_seller_may_not_do_is_not_offered()
    {
        var host = _data.Network.Add(new FakeTapSale("https://kasse.example.com"));
        async Task<Connection> ConnectAsync(FakeTapSale.Person person)
        {
            var pending = await ConnectionService.StartSignInAsync(ConnectionKind.Server, host.Url);
            host.Allow(pending.UserCode, person);
            return await ConnectionService.CompleteSignInAsync(pending);
        }

        var anna = await ConnectAsync(FakeTapSale.Anna);
        var list = ListService.Create(anna.Id, "Sommerfest").Key;
        TestData.Fill(list);
        await SyncService.RoundAsync(anna.Id);
        host.Share(list.ListId, FakeTapSale.Ben, ListRole.Seller);
        await ConnectionService.DisconnectAsync(anna.Id);
        var ben = await ConnectAsync(FakeTapSale.Ben);
        await SyncService.RoundAsync(ben.Id);
        var key = new ListKey(ben.Id, list.ListId);
        ListService.Open(key);

        var window = await _data.WindowAsync();
        window.TillPage.Add(window.TillPage.Tiles[0].Product);
        window.TillPage.Pay();
        window.TillPage.Payment!.Book();
        window.ShowSales();
        await TestData.SettleAsync();
        Assert.Equal(1, window.SalesPage.Table.ItemCount);
        Assert.False(window.SalesPage.CancelButton.IsVisible);
        window.ShowSale(key, window.SalesPage.Table.SelectedItem!.Sale.Id);
        await TestData.SettleAsync();
        Assert.False(window.SalePage.CancelButton.IsVisible);
        window.ShowLists(key);
        await TestData.SettleAsync();
        Assert.False(window.ListsPage.ArchiveButton.IsVisible || window.ListsPage.DeleteButton.IsVisible || window.ListsPage.MoveButton.IsVisible);
        Assert.True(window.ListsPage.LeaveButton.IsVisible);
        window.ShowListForm(key, ListForm.ProductsTab);
        await TestData.SettleAsync();
        Assert.False(window.ListForm.AddProductButton.IsVisible || window.ListForm.AddCategoryButton.IsVisible || window.ListForm.SaveButton.IsEnabled || window.ListForm.ProductTable.CanReorder);
    }

    [AvaloniaFact]
    public async Task The_history_filters_exports_copies_and_cancels()
    {
        var sample = SampleData.Create();
        var window = await _data.WindowAsync();
        window.ShowSales();
        await TestData.SettleAsync();
        var page = window.SalesPage;
        page.Period.Choice.SelectedIndex = 4;
        await TestData.SettleAsync();
        Assert.Equal(50, page.Table.ItemCount); // a page
        page.ProductBox.SelectedIndex = 1;
        page.SellerBox.SelectedIndex = 2;
        await TestData.SettleAsync();
        var filter = page.Filter();
        Assert.Equal(("p-ben", true), (filter.SellerId, filter.ProductId is not null));
        Assert.All(page.Table.List.Items.OfType<SaleEntry>(), entry => Assert.Equal("Ben Koch", entry.Sale.Seller.Name));

        await TestData.ClickAsync(page.ExportButton);
        await TestData.UntilAsync(() => File.Exists(_data.SavedFile), "the file");
        Assert.Equal(SaleService.ExportCsv(sample.Fair, filter), await File.ReadAllBytesAsync(_data.SavedFile!));

        page.SellerBox.SelectedIndex = page.ProductBox.SelectedIndex = 0;
        await TestData.SettleAsync();
        await TestData.ClickAsync(page.CopyButton);
        Assert.Contains("Summe", await ClipboardExtensions.TryGetTextAsync(window.Clipboard!));
        var sale = page.Table.SelectedItem!.Sale;
        page.CancelButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await TestData.AnswerAsync(true);
        Assert.True(SaleService.Find(sample.Fair, sale.Id)!.IsCancelled);

        window.ShowSale(sample.Fair, sale.Id);
        await TestData.SettleAsync();
        await TestData.ClickAsync(window.SalePage.OtherButton); // to the cancellation
        Assert.False(window.SalePage.CancelButton.IsVisible);
        await TestData.PressAsync(window, Key.Escape);
        Assert.IsType<SalesPage>(window.CurrentPage);
    }

    [AvaloniaFact]
    public async Task The_shifts_have_a_page_a_report_and_their_sales()
    {
        var sample = SampleData.Create();
        var window = await _data.WindowAsync();
        window.ShowShifts();
        await TestData.SettleAsync();
        var page = window.ShiftsPage;
        var shifts = ShiftService.List(sample.Fair);
        Assert.Equal(shifts.Count, page.Table.ItemCount);
        Assert.Equal(ShiftService.Current(sample.Fair) is not null, page.ExpectedText is not null);

        var shift = shifts.First(entry => !entry.IsOpen);
        page.Table.SelectedItem = page.Table.List.Items.OfType<ShiftState>().Single(entry => entry.Shift.Id == shift.Shift.Id);
        await TestData.ClickAsync(page.ExportButton);
        await TestData.UntilAsync(() => File.Exists(_data.SavedFile), "the file");
        Assert.Equal(SaleService.ExportCsv(sample.Fair, new SaleFilter(ShiftId: shift.Shift.Id)), await File.ReadAllBytesAsync(_data.SavedFile!));

        await TestData.ClickAsync(page.ViewButton);
        await TestData.SettleAsync();
        Assert.Same(window.ShiftPage, window.CurrentPage);
        Assert.Equal(shift.Row.RevenueCents, window.ShiftPage.Report.RevenueCents);
        Assert.Equal(shift.Row.SaleCount, window.ShiftPage.Report.SaleCount);
        Assert.Equal(ShiftService.NameOf(shift.Shift.Name), window.ShiftPage.TitleText);

        await TestData.ClickAsync(window.ShiftPage.ShiftSalesButton);
        await TestData.SettleAsync();
        Assert.IsType<SalesPage>(window.CurrentPage);
        Assert.Equal(shift.Shift.Id, window.SalesPage.Filter().ShiftId);
        Assert.All(window.SalesPage.Table.List.Items.OfType<SaleEntry>(), entry => Assert.Equal(shift.Shift.Id, entry.Sale.ShiftId));
        DataEvents.Raise(DataChange.Sales); // what comes in meanwhile does not take the choice away
        await TestData.SettleAsync();
        Assert.Equal(shift.Shift.Id, window.SalesPage.Filter().ShiftId);
    }

    [AvaloniaFact]
    public async Task The_page_of_the_shifts_opens_one_at_the_till_and_a_closed_one_is_shown_whole()
    {
        var key = TestData.AddFair();
        var window = await _data.WindowAsync();
        var command = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
        await TestData.PressAsync(window, Key.D5, command);
        Assert.IsType<ShiftsPage>(window.CurrentPage);
        Assert.Null(window.ShiftsPage.ExpectedText);
        Assert.False(window.ShiftsPage.ViewButton.IsEnabled || window.ShiftsPage.SalesButton.IsEnabled);
        await TestData.ClickAsync(window.ShiftsPage.ToggleButton);
        Assert.IsType<TillPage>(window.CurrentPage);
        window.TillPage.Shift!.Cash.Set(10000);
        window.TillPage.Shift.Save();
        await TestData.SettleAsync();
        Assert.IsType<TillPage>(window.CurrentPage); // one goes on selling
        window.TillPage.Add(window.TillPage.Tiles[0].Product);
        window.TillPage.Pay();
        window.TillPage.Payment!.Book();
        window.ShowShifts();
        await TestData.SettleAsync();
        Assert.Contains("103,50", window.ShiftsPage.ExpectedText);

        await TestData.ClickAsync(window.ShiftsPage.ToggleButton);
        window.TillPage.Shift!.Cash.Set(10300);
        window.TillPage.Shift.Save();
        await TestData.SettleAsync();
        Assert.Same(window.ShiftPage, window.CurrentPage);
        Assert.Equal((350, 1), (window.ShiftPage.Report.RevenueCents, window.ShiftPage.Report.SaleCount));
        Assert.Equal(-50, Assert.Single(ShiftService.List(key)).Row.DifferenceCents);
        window.GoBack();
        Assert.IsType<TillPage>(window.CurrentPage);

        window.ToggleFullScreen(); // a counter stays at its till
        window.TillPage.ShowShift();
        window.TillPage.Shift!.Cash.Set(0);
        window.TillPage.Shift.Save();
        window.TillPage.ShowShift();
        window.TillPage.Shift!.Cash.Set(0);
        window.TillPage.Shift.Save();
        await TestData.SettleAsync();
        Assert.IsType<TillPage>(window.CurrentPage);
        Assert.True(window.IsFullScreen);
        Assert.Contains("auf den Cent", window.TillPage.Message.Text);
    }

    [AvaloniaFact]
    public async Task The_report_counts_what_the_domain_counts()
    {
        var sample = SampleData.Create();
        var window = await _data.WindowAsync();
        window.ShowReport();
        window.ReportPage.Period.Choice.SelectedIndex = 4;
        await TestData.SettleAsync();
        var expected = ReportService.Build(sample.Fair);
        Assert.Equal(expected.RevenueCents, window.ReportPage.Report.RevenueCents);
        Assert.Equal(Money.Format(expected.RevenueCents, Currencies.Of("EUR"), "de"), window.ReportPage.RevenueText);
        var own = window.ReportPage.Period;
        own.Choice.SelectedIndex = 5;
        own.FromBox.SelectedDate = DateTime.Today.AddDays(1);
        own.ToBox.SelectedDate = DateTime.Today.AddDays(2);
        await TestData.SettleAsync();
        Assert.Equal("0", window.ReportPage.SalesText);
    }

    [AvaloniaFact]
    public async Task What_was_refused_stands_in_the_menu_until_it_is_settled()
    {
        var sample = SampleData.Create();
        var sale = SaleService.History(sample.Fair, new SaleFilter())[0].Sale with { Id = Guid.NewGuid() };
        TapSaleStore.Write(store => store.SaveRefused(new RefusedEntry
        {
            ConnectionId = sample.Cloud.Id, Id = sale.Id, Kind = OutboxKind.Sale, ListId = sale.ListId, ListName = "Sommerfest", Error = SaleErrors.ShiftUnknown, Message = "Die Schicht gibt es nicht.", RefusedAt = DateTimeOffset.UtcNow, Sale = sale,
        }));
        var window = await _data.WindowAsync();
        Assert.Contains(window.RefusedItem, window.Menu.Items);
        Assert.Contains("(1)", window.RefusedItem.Label);
        Assert.Equal("1 nicht übertragen", window.ConnectionText.Text);
        await TestData.ClickAsync(window.ConnectionButton);
        Assert.IsType<RefusedPage>(window.CurrentPage);
        Assert.Same(window.RefusedItem, window.Menu.Current);
        var page = window.RefusedPage;
        Assert.True(page.SendWithoutShiftButton.IsVisible);
        await TestData.ClickAsync(page.ExportButton);
        await TestData.UntilAsync(() => File.Exists(_data.SavedFile), "the file");

        page.RemoveButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await TestData.AnswerAsync(false);
        Assert.Equal(1, RefusedService.Count);
        await TestData.ClickAsync(page.SendWithoutShiftButton);
        Assert.Equal(0, RefusedService.Count);
        Assert.Null(TapSaleStore.Read(store => store.FindSale(sample.Cloud.Id, sale.Id))!.ShiftId);
        window.ShowTill();
        ListService.Open(sample.Club);
        await TestData.SettleAsync();
        Assert.DoesNotContain(window.RefusedItem, window.Menu.Items);
    }

    [AvaloniaFact]
    public async Task Settings_apply_at_once_and_a_lock_shows_them_read_only()
    {
        TestData.AddFair();
        var window = await _data.WindowAsync();
        window.ShowSettings(SettingsPage.TillTab);
        await TestData.SettleAsync();
        var page = window.SettingsPage;
        page.TillViewChoice.SelectedIndex = 1;
        page.ConfirmResetSwitch.IsChecked = false;
        page.DeviceNameBox.Text = "Kasse Eingang";
        await TestData.ClickAsync(page.DeviceNameButton);
        Assert.Equal((TillView.List, false, "Kasse Eingang"), (SettingsService.Get().TillView, SettingsService.Get().ConfirmReset, SettingsService.DeviceName));
        page.AutostartSwitch.IsChecked = true;
        Assert.True(AutostartService.IsEnabled());
        page.ThemeChoice.SelectedIndex = 2;
        Assert.Equal(ThemeChoice.Dark, SettingsService.Get().Theme);

        window.ShowTill();
        AccessPolicy.UsePolicyReaderForTests(name => name == "LockConfiguration");
        window.ShowSettings();
        await TestData.SettleAsync();
        Assert.False(page.ThemeChoice.IsEnabled || page.DeviceNameBox.IsEnabled || page.AddConnectionButton.IsEnabled);
        Assert.True(page.PolicyNote.IsVisible);
    }

    [AvaloniaFact]
    public async Task The_keys_of_the_window_open_the_pages_and_the_version_opens_about()
    {
        TestData.AddFair();
        var window = await _data.WindowAsync();
        var command = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
        await TestData.PressAsync(window, Key.D2, command);
        Assert.IsType<SalesPage>(window.CurrentPage);
        await TestData.PressAsync(window, Key.D3, command);
        Assert.IsType<ReportPage>(window.CurrentPage);
        await TestData.PressAsync(window, Key.D4, command);
        Assert.IsType<ListsPage>(window.CurrentPage);
        await TestData.PressAsync(window, Key.F1);
        Assert.Equal(SettingsPage.TillTab, window.SettingsPage.CurrentTab);
        await TestData.PressAsync(window, Key.D1, command);
        Assert.IsType<TillPage>(window.CurrentPage);
        await TestData.ClickAsync(window.VersionButton);
        var about = Assert.IsType<AboutPage>(window.CurrentPage);
        Assert.Contains(about.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains("TSE", StringComparison.Ordinal) == true && text.IsEffectivelyVisible);
        Assert.Contains(about.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.StartsWith("TapSale Desktop", StringComparison.Ordinal) == true);
    }

    [AvaloniaFact]
    public async Task The_sign_in_of_matlauncher_replaces_the_welcome()
    {
        var host = _data.Network.Add(new FakeTapSale(Connection.DefaultCloudUrl, ConnectionKind.MatCloud));
        var window = await _data.WindowAsync();
        Assert.IsType<ConnectPage>(window.CurrentPage);
        MatCloud.Contract.CloudHandoff.Write(MatCloud.Contract.CloudApps.TapSale, new MatCloud.Contract.DeviceHandoff(host.Url, host.LeaveHandoff(FakeTapSale.Anna), "anna", DateTimeOffset.UtcNow.AddHours(1)));
        Assert.NotNull(await ConnectionService.ConnectFromLauncherAsync());
        await TestData.UntilAsync(() => window.CurrentPage is TillPage, "the till");
    }

    private static Button ButtonOf(Panel cards, string text) => cards.GetVisualDescendants().OfType<Button>().First(button => AutomationProperties.GetName(button)?.StartsWith(text, StringComparison.Ordinal) == true);
}
