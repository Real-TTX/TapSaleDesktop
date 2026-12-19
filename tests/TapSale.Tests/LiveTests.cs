using System.Text.RegularExpressions;
using TapSale.Core.Business;
using TapSale.Core.Infrastructure;
using TapSale.Core.Models;

namespace TapSale.Tests;

/// <summary>Runs only with <c>TAPSALE_LIVE_URL</c> (a TEST server: TapSale docs/TESTING.md); skipped without it.</summary>
public sealed class LiveFactAttribute : FactAttribute
{
    public static string? Url => Environment.GetEnvironmentVariable("TAPSALE_LIVE_URL") is { Length: > 0 } url ? url : null;

    public LiveFactAttribute()
    {
        if (Url is null)
        {
            Skip = "TAPSALE_LIVE_URL is not set";
        }
    }
}

/// <summary>
/// The whole way against a real TapSale server with its two test accounts: the sign-in with a code that is confirmed in the web, a list made offline, its
/// picture, shifts, sales in batches, a price changed offline, sharing, roles, cancellations, the long poll, a list of this computer that moves, a token that
/// was taken away. Everything it makes it deletes again.
/// </summary>
public sealed class LiveTests : IDisposable
{
    private const string Admin = "admin@example.com";
    private const string Seller = "kasse@example.com";
    private const string Password = "Start12345";

    private readonly TestData _data = new();
    private readonly string _run = $"Live-{Guid.NewGuid():N}"[..13];

    public LiveTests() => AppApiClient.HandlerForTests = null;

    public void Dispose() => _data.Dispose();

    [LiveFact]
    public async Task Two_people_sell_at_one_list()
    {
        var admin = await ConnectAsync(Admin, "a");
        Assert.True(admin.Can("share") && admin.Can("images") && admin.Can("wait"));

        // ---- a list made here goes up with everything ----
        var fest = TestData.NewEvent(admin, _run);
        var picture = await File.ReadAllBytesAsync(PictureFile());
        ListService.SetImage(fest.Key, fest.Beer.Id, picture);
        ListService.Reorder(fest.Key, null, [fest.Sausage.Id, fest.Beer.Id]);
        var shift = ShiftService.Open(fest.Key, "100").Shift;
        var first = TestData.Sell(fest.Key, (fest.Beer, 2), (fest.Deposit, 2));
        TestData.Sell(fest.Key, (fest.DepositReturn, 3));
        Assert.Equal(10, TestData.Pending(admin) - 1); // list, category, 4 products, picture, order, shift, 2 sales
        await TestData.Sync(admin);
        Assert.Equal((0, 0), (TestData.Pending(admin), RefusedService.Count));
        Assert.True(SaleService.Find(fest.Key, first.Id)!.Sale.Revision > 0);
        Assert.Equal(["Wurst", "Bier", "Pfand", "Pfand zurück"], ListService.ProductsOf(ListService.Get(fest.Key).List).Select(product => product.Name));
        Assert.Equal(picture, ListService.ImageOf(fest.Key, ListService.Get(fest.Key).List.Products.Single(product => product.Name == "Bier")));

        // ---- more than a batch, and a price that changed in between ----
        for (var index = 0; index < 120; index++)
        {
            TestData.Sell(fest.Key, (fest.Sausage, 1));
        }

        var dearer = ListService.SaveProduct(fest.Key, fest.Beer.Id, new ProductInput("Bier", "3,80", ProductKind.Product, fest.Drinks.Id, "#C98A1B", "beer"));
        TestData.Sell(fest.Key, (dearer, 1));
        await TestData.Sync(admin);
        Assert.Equal((0, 0), (TestData.Pending(admin), RefusedService.Count));
        var expected = 1100 - 600 + (120 * 400) + 380;
        Assert.Equal(expected, ReportService.Build(fest.Key).RevenueCents);
        Assert.Equal(10000 + expected, ShiftService.Current(fest.Key)!.Row.ExpectedCents);
        TestData.Restart();
        await TestData.Sync(admin);
        Assert.Equal(expected, ReportService.Build(fest.Key).RevenueCents);

        // ---- shared with a seller, who sees the list and only their own sales ----
        Assert.Equal(nameof(MemberInput.Person), (await Assert.ThrowsAsync<BusinessException>(() => MemberService.AddAsync(fest.Key, "nobody@example.com", ListRole.Seller))).Field);
        await MemberService.AddAsync(fest.Key, Seller, ListRole.Seller);
        Assert.Equal(2, (await MemberService.ListAsync(fest.Key)).Count);

        _data.UseComputer("b");
        var seller = await ConnectAsync(Seller, "b");
        await TestData.Sync(seller);
        var shared = new ListKey(seller.Id, fest.Key.ListId);
        Assert.Equal((ListRole.Seller, SaleScope.Own), (ListService.Get(shared).List.Role, ListService.Get(shared).List.Scope));
        Assert.Empty(SaleService.History(shared, new SaleFilter()));
        var beer = ListService.Get(shared).List.Products.Single(product => product.Name == "Bier");
        Assert.Equal(picture, ListService.ImageOf(shared, beer));
        Assert.Throws<BusinessException>(() => ListService.DeleteCategory(shared, fest.Drinks.Id));
        await Assert.ThrowsAsync<BusinessException>(() => MemberService.ListAsync(shared));
        ShiftService.Open(shared, "50");
        var theirs = TestData.Sell(shared, (beer, 3));
        await TestData.Sync(seller);
        Assert.Equal((0, 0), (TestData.Pending(seller), RefusedService.Count));
        var sellerToken = ConnectionService.ReadToken(seller)!;

        // ---- the owner hears of it by the long poll and cancels it ----
        _data.UseComputer("kasse-1");
        SyncService.RunsInBackground = true;
        SyncService.Start(admin.Id);
        await Until(() => SaleService.Find(fest.Key, theirs.Id) is not null, "the sale of the other person");
        SaleService.Cancel(fest.Key, theirs.Id);
        await Until(() => TestData.Pending(admin) == 0 && SyncService.StatusOf(ConnectionService.Get(admin.Id)).State == ConnectionState.Online, "the cancellation is sent");
        await Task.Delay(500); // the loop waits at the server now
        var late = new SaleInput { Id = Guid.NewGuid(), ListId = fest.Key.ListId, SoldAt = DateTimeOffset.UtcNow, TotalCents = 400, TenderedCents = 500, Lines = [new SaleLineInput { ProductId = fest.Sausage.Id, VersionId = fest.Sausage.VersionId, Quantity = 1 }] };
        var watch = System.Diagnostics.Stopwatch.StartNew();
        using (var other = AppApiClient.Create(seller.Kind, seller.ServerUrl, sellerToken))
        {
            Assert.Equal(SaleState.Accepted, (await other.PostSalesAsync(new SalesInput { Sales = [late] }, CancellationToken.None)).Results.Single().State);
            Assert.Equal(SaleState.Duplicate, (await other.PostSalesAsync(new SalesInput { Sales = [late] }, CancellationToken.None)).Results.Single().State);
        }

        await Until(() => SaleService.Find(fest.Key, late.Id) is not null, "the sale of the long poll");
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"the long poll took {watch.Elapsed}");
        expected += 400;
        await MemberService.SetRoleAsync(fest.Key, (await MemberService.ListAsync(fest.Key)).Single(member => !member.IsYou).Id, ListRole.Manager);
        SyncService.StopAll();
        SyncService.RunsInBackground = false;

        // ---- as a manager the other person sees everything, the cancellation in their shift included ----
        _data.UseComputer("b");
        await TestData.Sync(seller);
        Assert.Equal(expected, ReportService.Build(shared).RevenueCents);
        Assert.True(SaleService.Find(shared, theirs.Id)!.IsCancelled);
        Assert.Equal(5000, ShiftService.Current(shared)!.Row.ExpectedCents);
        var closed = ShiftService.Close(seller.Id, ShiftService.Current(shared)!.Shift.Id, "49,50", "Live");
        Assert.Equal(-50, closed.Row.DifferenceCents);
        SaleService.Cancel(shared, first.Id);
        await TestData.Sync(seller);
        Assert.Equal((0, 0), (TestData.Pending(seller), RefusedService.Count));

        // ---- another till of the owner knows the open shift ----
        _data.UseComputer("a2");
        var second = await ConnectAsync(Admin, "a2");
        var known = new ListKey(second.Id, fest.Key.ListId);
        await TestData.Sync(second);
        Assert.Equal(shift.Id, ShiftService.Current(known)!.Shift.Id);

        // ---- leaving, and what is left ----
        _data.UseComputer("b");
        await MemberService.LeaveAsync(shared);
        await TestData.Sync(seller);
        Assert.Null(ListService.Find(shared));
        await ConnectionService.DisconnectAsync(seller.Id);

        _data.UseComputer("kasse-1");
        await TestData.Sync(admin);
        Assert.Equal(expected - first.TotalCents, ReportService.Build(fest.Key).RevenueCents);
        ShiftService.Close(admin.Id, shift.Id, "1", null);
        ListService.Duplicate(fest.Key, $"{_run} Kopie");
        await TestData.Sync(admin);
        Assert.Equal((0, 0), (TestData.Pending(admin), RefusedService.Count));

        // ---- both tills open a shift, one without knowing of the other: the server refuses it, its sales are booked without a shift ----
        _data.UseComputer("a2");
        await TestData.Sync(second);
        Assert.Null(ShiftService.Current(known));
        _data.UseComputer("kasse-1");
        var there = ShiftService.Open(fest.Key, "20").Shift;
        await TestData.Sync(admin);
        _data.UseComputer("a2");
        var here = ShiftService.Open(known, "10").Shift;
        var sold = TestData.Sell(known, (fest.Sausage, 1));
        ShiftService.Close(second.Id, here.Id, "14");
        await TestData.Sync(second);
        var note = Assert.Single(RefusedService.List());
        Assert.Equal((OutboxKind.ShiftOpen, "shift_open", here.Id), (note.Kind, note.Error, note.Id));
        Assert.Equal(0, TestData.Pending(second));
        var booked = SaleService.Find(known, sold.Id)!.Sale;
        Assert.True(booked.Revision > 0);
        Assert.Null(booked.ShiftId);
        Assert.Equal(there.Id, ShiftService.Current(known)!.Shift.Id);
        _data.UseComputer("kasse-1");
        await TestData.Sync(admin);
        Assert.Null(SaleService.Find(fest.Key, sold.Id)!.Sale.ShiftId);
        await CleanAsync(admin);
        _data.UseComputer("a2");
        await ConnectionService.DisconnectAsync(second.Id);
    }

    [LiveFact]
    public async Task A_list_of_this_computer_moves_and_a_token_that_is_taken_away_loses_nothing()
    {
        var here = ConnectionService.AddLocal("Kasse");
        var fest = TestData.NewEvent(here, _run);
        var start = DateTimeOffset.UtcNow.AddHours(-3);
        AppClock.Pin(start);
        var shift = ShiftService.Open(fest.Key, "100").Shift;
        AppClock.Pin(start.AddMinutes(5));
        TestData.Sell(fest.Key, (fest.Beer, 2), (fest.Deposit, 1));
        AppClock.Pin(start.AddMinutes(10));
        var dearer = ListService.SaveProduct(fest.Key, fest.Beer.Id, new ProductInput("Helles", "3,80", ProductKind.Product, null, "#C98A1B", "beer"));
        var wrong = TestData.Sell(fest.Key, (dearer, 4));
        AppClock.Pin(start.AddMinutes(12));
        SaleService.Cancel(fest.Key, wrong.Id);
        AppClock.Pin(start.AddMinutes(60));
        ShiftService.Close(here.Id, shift.Id, "109,50", "Nachmittag");
        AppClock.Pin(null);
        var before = ReportService.Build(fest.Key);

        var admin = await ConnectAsync(Admin, "m");
        var moved = await TransferService.MoveAsync(fest.Key, admin.Id);
        await TestData.Sync(admin);
        Assert.Equal((0, 0), (TestData.Pending(admin), RefusedService.Count));
        var after = ReportService.Build(moved.Key);
        Assert.Equal((before.RevenueCents, before.SaleCount, before.CancellationCount), (after.RevenueCents, after.SaleCount, after.CancellationCount));
        Assert.Equal((50, "Nachmittag"), (after.ByShift.Single().DifferenceCents, after.ByShift.Single().Name));

        // the same device signs in again: the token of before is worth nothing any more
        var token = ConnectionService.ReadToken(admin)!;
        TestData.Sell(moved.Key, (fest.Sausage, 1));
        using (var client = AppApiClient.Create(admin.Kind, admin.ServerUrl, token))
        {
            await client.SignOutAsync(CancellationToken.None);
        }

        Assert.Equal(ApiFailure.SignedOut, (await Assert.ThrowsAsync<ApiException>(() => TestData.Sync(admin))).Failure);
        ConnectionService.SignedOut(admin.Id);
        Assert.Equal(1, TestData.Pending(admin));
        var again = await ConnectAsync(Admin, "m");
        Assert.Equal(admin.Id, again.Id);
        await TestData.Sync(again);
        Assert.Equal((0, before.RevenueCents + 400), (TestData.Pending(again), ReportService.Build(moved.Key).RevenueCents));
        await CleanAsync(again);
    }

    /// <summary>Deletes the lists of this run with their sales and signs out.</summary>
    private async Task CleanAsync(Connection connection)
    {
        foreach (var entry in ListService.List().Where(entry => entry.Connection.Id == connection.Id && entry.Name.StartsWith(_run, StringComparison.Ordinal)))
        {
            ListService.Delete(entry.Key, entry.Name);
        }

        await TestData.Sync(connection);
        Assert.DoesNotContain(ListService.List(), entry => entry.Name.StartsWith(_run, StringComparison.Ordinal));
        await ConnectionService.DisconnectAsync(connection.Id);
    }

    [LiveFact]
    public async Task A_list_in_yen_and_one_in_francs()
    {
        var admin = await ConnectAsync(Admin, "c");
        Assert.True(admin.CanCurrency);
        var yen = ListService.Create(admin.Id, _run + "-JPY", currency: "JPY").Key;
        var tea = ListService.SaveProduct(yen, null, new ProductInput("Tee", "1.350", ProductKind.Product, null, "#167D6D", "coffee"));
        await TestData.Sync(admin);
        Assert.Equal("JPY", ListService.Get(yen).List.Currency);
        ListService.Update(yen, _run + "-KRW", CategoryDisplayMode.Filter, true, "KRW"); // nothing was sold yet, and a won has no parts either
        ShiftService.Open(yen, "20.000");
        TestData.Sell(yen, (tea, 2));
        await TestData.Sync(admin);
        Assert.Equal((0, 0, "KRW"), (TestData.Pending(admin), RefusedService.Count, ListService.Get(yen).List.Currency));
        Assert.Equal((2700, 22700), (ReportService.Build(yen).RevenueCents, ShiftService.Current(yen)!.Row.ExpectedCents));

        // the server has the last word about the currency too
        using (var client = AppApiClient.Create(admin.Kind, admin.ServerUrl, ConnectionService.ReadToken(admin)!))
        {
            Assert.Equal("currency_fixed", (await Assert.ThrowsAsync<ApiException>(() => client.PutListAsync(yen.ListId, new ListInput { Currency = "JPY" }, CancellationToken.None))).Code);
        }

        var here = ConnectionService.AddLocal("Anna");
        var alps = ListService.Create(here.Id, _run + "-CHF", currency: "CHF").Key;
        TestData.Sell(alps, (ListService.SaveProduct(alps, null, new ProductInput("Rivella", "4,50", ProductKind.Product, null, "#167D6D", "drink")), 3));
        var moved = await TransferService.MoveAsync(alps, admin.Id);
        await TestData.Sync(admin);
        Assert.Equal(("CHF", 1350L), (ListService.Get(moved.Key).List.Currency, ReportService.Build(moved.Key).RevenueCents));

        ListService.Delete(moved.Key, _run + "-CHF");
        ShiftService.Close(admin.Id, ShiftService.Current(yen)!.Shift.Id, "22700");
        await TestData.Sync(admin);
        ListService.Delete(yen, _run + "-KRW");
        await TestData.Sync(admin);
        Assert.Equal((0, 0), (TestData.Pending(admin), RefusedService.Count));
    }

    [LiveFact]
    public async Task Tax_rates_barcodes_and_the_texts_of_a_receipt()
    {
        var admin = await ConnectAsync(Admin, "d");
        Assert.True(admin is { CanTax: true, CanBarcode: true, CanReceipt: true });
        var key = ListService.Create(admin.Id, _run + "-Beleg", receipt: new ReceiptTexts("Verein\nFestplatz 1", "Danke!")).Key;
        ProductInput Cola(string price, string? tax, string? code) => new("Cola", price, ProductKind.Product, null, "#167D6D", "drink", true, tax, code);
        var cola = ListService.SaveProduct(key, null, Cola("2,50", "19", "4006381333931"));
        TestData.Sell(key, (cola, 2));
        await TestData.Sync(admin);
        var there = ListService.Get(key).List;
        Assert.Equal(("Verein\nFestplatz 1", "Danke!", 1900, "4006381333931"), (there.ReceiptHeader, there.ReceiptFooter, there.Products[0].TaxRate, there.Products[0].Barcode));

        // another rate is a version of its own, and what is taken away is gone there too; the sale keeps its rate
        ListService.SaveProduct(key, cola.Id, Cola("2,50", "7", ""));
        ListService.Update(key, _run + "-Beleg", CategoryDisplayMode.Filter, true, receipt: new ReceiptTexts("", "Danke!"));
        await TestData.Sync(admin);
        TestData.Sell(key, (ListService.Get(key).List.Products[0], 1));
        await TestData.Sync(admin);
        there = ListService.Get(key).List;
        Assert.Equal((null, "Danke!", 700, null), (there.ReceiptHeader, there.ReceiptFooter, there.Products[0].TaxRate, there.Products[0].Barcode));

        // a fresh computer reads the same from the server
        _data.UseComputer("d2");
        var second = await ConnectAsync(Admin, "d2");
        await TestData.Sync(second);
        Assert.Equal([(700, 250L), (1900, 500L)], ReportService.Build(new ListKey(second.Id, key.ListId)).ByTax.Select(row => (row.TaxRate ?? 0, row.GrossCents)).Order());
        _data.UseComputer("kasse-1");

        // a list of this computer moves with every rate a product was sold at
        var here = ConnectionService.AddLocal("Anna");
        var fair = ListService.Create(here.Id, _run + "-Umzug").Key;
        var tea = ListService.SaveProduct(fair, null, Cola("3", "19", "12345670"));
        TestData.Sell(fair, (tea, 1));
        TestData.Sell(fair, (ListService.SaveProduct(fair, tea.Id, Cola("3", "", "12345670")), 1));
        var moved = await TransferService.MoveAsync(fair, admin.Id);
        await TestData.Sync(admin);
        Assert.Equal([0, 1900], ReportService.Build(moved.Key).ByTax.Select(row => row.TaxRate ?? 0).Order());
        ListService.Delete(moved.Key, _run + "-Umzug");
        ListService.Delete(key, _run + "-Beleg");
        await TestData.Sync(admin);
        Assert.Equal((0, 0), (TestData.Pending(admin), RefusedService.Count));
    }

    /// <summary>A server whose security device is TapSale's tests/FakeTse (TapSale docs/TESTING.md): <c>TAPSALE_LIVE_TSE=1</c> says so.</summary>
    [LiveFact]
    public async Task A_list_with_a_security_device()
    {
        if (Environment.GetEnvironmentVariable("TAPSALE_LIVE_TSE") != "1")
        {
            return;
        }

        FiscalTill.Forget();
        var admin = await ConnectAsync(Admin, "e");
        Assert.True(admin.Can("tse"));
        var key = ListService.Create(admin.Id, _run + "-TSE").Key;
        var cola = ListService.SaveProduct(key, null, new ProductInput("Cola", "2,50", ProductKind.Product, null, "#167D6D", "drink", true, "19"));
        await TestData.Sync(admin);
        using (var browser = new Browser())
        {
            await browser.SignInAsync(Admin);
            await browser.SubmitAsync("/Tse", "/Tse?handler=Business", new() { ["Name"] = "TSV Musterstadt e. V.", ["Street"] = "Am Sportplatz 1", ["PostalCode"] = "12345", ["City"] = "Musterstadt", ["TaxNumber"] = "12/345/67890", ["ExemptNote"] = "Steuerfrei nach § 19 UStG" });
            await browser.SubmitAsync("/Tse", "/Tse?handler=Key", new() { ["ApiKey"] = "test_key", ["ApiSecret"] = "test_secret" });
            await browser.SubmitAsync("/Tse", "/Tse?handler=Device", []);
            await browser.SubmitAsync("/Tse", "/Tse?handler=Use", new() { ["ListId"] = key.ListId.ToString(), ["On"] = "true" });
        }

        await TestData.Sync(admin);
        Assert.Equal("TSV Musterstadt e. V.", ListService.Get(key).List.Fiscal?.Name);

        var cart = new Cart();
        cart.Changed += (_, _) => FiscalTill.Follow(ListService.Get(key), cart);
        async Task<Sale> SellAsync()
        {
            cart.SetQuantity(cola, 2);
            await FiscalTill.LastStart;
            var sale = SaleService.Complete(cart.Checkout(ListService.Get(key)), 500);
            cart.Sold();
            var signed = FiscalTill.SignedAsync(key, sale);
            await TestData.Sync(admin);
            return await signed;
        }

        var shift = ShiftService.Open(key, "20").Shift;
        var first = await SellAsync();
        Assert.True(first.Fiscal!.IsSigned(), first.Fiscal.Error);
        Assert.Contains(";Beleg^5.00_0.00_0.00_0.00_0.00^5.00:Bar;", first.Fiscal.Code);
        Assert.Contains("TESTBETRIEB", SaleService.ReceiptText(key, first));

        // given up, sold alone, cancelled, counted: every one is taken
        cart.Add(cola);
        await FiscalTill.LastStart;
        cart.Clear();
        FiscalTill.Patience = TimeSpan.Zero;
        cart.SetQuantity(cola, 1);
        await FiscalTill.LastStart;
        var draft = cart.Checkout(ListService.Get(key));
        var alone = await FiscalTill.SignedAsync(key, SaleService.Complete(draft, 250));
        cart.Sold();
        Assert.Equal(FiscalTill.Alone, alone.Fiscal!.Error);
        SaleService.Cancel(key, first.Id);
        ShiftService.Close(admin.Id, shift.Id, "22,50");
        await TestData.Sync(admin);
        Assert.Equal((0, 0), (TestData.Pending(admin), RefusedService.Count));
        var stamps = SaleService.History(key, new SaleFilter()).OrderBy(row => row.Sale.Fiscal!.Number).Select(row => row.Sale.Fiscal!).ToList();
        Assert.Equal([null, FiscalTill.Alone, null], stamps.Select(stamp => stamp.Error));
        Assert.Single(stamps.Select(stamp => stamp.Till).Distinct());
        ListService.Delete(key, _run + "-TSE");
        await TestData.Sync(admin);
        Assert.Equal((0, 0), (TestData.Pending(admin), RefusedService.Count));
        FiscalTill.Forget();
    }

    /// <summary>The sign-in as the window does it; a browser over HTTP is the person who confirms the code.</summary>
    private async Task<Connection> ConnectAsync(string email, string computer)
    {
        // a name of its own: another token for the same person and device name would replace the one of somebody else's test
        SettingsService.Update(settings => settings with { DeviceName = $"{_run}-{computer}" });
        var pending = await ConnectionService.StartSignInAsync(ConnectionKind.Server, LiveFactAttribute.Url);
        Assert.Matches("^[A-Z0-9]{4}-[A-Z0-9]{4}$", pending.UserCode);
        Assert.Contains("/Account/Apps/Link?code=", pending.VerificationUrl);
        using var browser = new Browser();
        await browser.SignInAsync(email);
        await browser.AllowAsync(pending.UserCode);
        return await ConnectionService.CompleteSignInAsync(pending);
    }

    private static string PictureFile()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (Path.Combine(folder.FullName, "branding", "png", "tapsale-128.png") is var file && File.Exists(file))
            {
                return file;
            }
        }

        throw new FileNotFoundException("branding/png/tapsale-128.png");
    }

    private static async Task Until(Func<bool> condition, string what)
    {
        for (var attempt = 0; attempt < 400; attempt++)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(100);
        }

        Assert.Fail($"Waited in vain: {what}");
    }

    /// <summary>The web pages of the test server as a person uses them: cookies, the forms with their token.</summary>
    private sealed class Browser : IDisposable
    {
        private readonly HttpClient _http = new(new HttpClientHandler { UseCookies = true, AllowAutoRedirect = false }) { BaseAddress = new Uri(LiveFactAttribute.Url!) };

        public void Dispose() => _http.Dispose();

        public async Task SignInAsync(string email)
        {
            await SubmitAsync("/Account/Login?local=1", "/Account/Login?local=1", new() { ["Email"] = email, ["Password"] = Password, ["Remember"] = "true" });
            using var account = await _http.GetAsync("/Account");
            Assert.True(account.IsSuccessStatusCode, $"The test account {email} cannot sign in (TapSale docs/TESTING.md)");
        }

        public Task AllowAsync(string code) => SubmitAsync($"/Account/Apps/Link?code={code}", $"/Account/Apps/Link?code={code}&handler=Allow", new() { ["Code"] = code });

        public async Task SubmitAsync(string page, string target, Dictionary<string, string> fields)
        {
            var html = await _http.GetStringAsync(page);
            fields["__RequestVerificationToken"] = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
            using var response = await _http.PostAsync(target, new FormUrlEncodedContent(fields));
            Assert.True((int)response.StatusCode < 400, $"{target}: {(int)response.StatusCode}");
        }
    }
}
