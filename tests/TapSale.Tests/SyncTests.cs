using System.Net;
using TapSale.Core.Business;
using TapSale.Core.Infrastructure;
using TapSale.Core.Models;

namespace TapSale.Tests;

/// <summary>
/// The outbox and the sync against the app API in memory, at an own server and in MatCloud: nothing is lost, nothing is booked twice, one bad record holds
/// up nobody, and another role sees other sales.
/// </summary>
public sealed class SyncTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [Theory]
    [InlineData(ConnectionKind.Server)]
    [InlineData(ConnectionKind.MatCloud)]
    public async Task A_list_a_shift_and_sales_made_offline_arrive_in_their_order(ConnectionKind kind)
    {
        var host = kind == ConnectionKind.MatCloud ? _data.AddCloud() : _data.AddServer();
        var connection = await TestData.ConnectAsync(host, FakeTapSale.Anna, kind);
        host.IsOffline = true;
        host.Requests.Clear();

        var fest = TestData.NewEvent(connection);
        ListService.SetImage(fest.Key, fest.Beer.Id, ListTests.Png);
        var shift = ShiftService.Open(fest.Key, "100").Shift;
        var sale = TestData.Sell(fest.Key, (fest.Beer, 2), (fest.Deposit, 2));
        TestData.Sell(fest.Key, (fest.DepositReturn, 1));
        SaleService.Cancel(fest.Key, sale.Id);
        ShiftService.Close(connection.Id, shift.Id, "98");
        await Assert.ThrowsAsync<ApiException>(() => TestData.Sync(connection));
        Assert.True(TestData.Pending(connection) > 0);
        Assert.True(SaleService.Find(fest.Key, sale.Id)!.IsPending);

        host.IsOffline = false;
        await TestData.Sync(connection);

        Assert.Equal(0, TestData.Pending(connection));
        var writes = host.Requests.Where(call => !call.StartsWith("GET", StringComparison.Ordinal)).Select(call => string.Join('/', call.Split('?')[0].Split('/').Where((_, index) => index is 0 or 2))).ToList();
        Assert.Equal(["PUT lists", "PUT lists/categories", "PUT lists/products", "PUT lists/products", "PUT lists/products", "PUT lists/products", "PUT lists/products", "PUT shifts", "POST sales", "POST sales/cancel", "POST shifts/close"], writes);
        Assert.Equal(3, host.SalesOf(fest.Key.ListId).Count);
        Assert.Equal(9800, Assert.Single(host.ShiftsOf(fest.Key.ListId)).CountedCents);
        Assert.All(host.SalesOf(fest.Key.ListId), booked => Assert.Equal(shift.Id, booked.ShiftId));
        Assert.Equal(1, host.ImageCount);

        // what is here now is the host's: its revisions, its id of the picture
        var kept = ListService.Get(fest.Key);
        Assert.True(SaleService.Find(fest.Key, sale.Id)!.Sale.Revision > 0);
        Assert.Equal(ListTests.Png, ListService.ImageOf(fest.Key, kept.List.Products.Single(product => product.Name == "Bier")));
        Assert.Equal(0, ShiftService.Find(connection.Id, shift.Id)!.Row.DifferenceCents);
        Assert.Contains(host.UserAgents, agent => agent.StartsWith("TapSale/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Two_hundred_and_fifty_waiting_sales_go_in_batches_of_a_hundred()
    {
        var host = _data.AddServer();
        var connection = await TestData.ConnectAsync(host, FakeTapSale.Anna);
        var fest = TestData.NewEvent(connection);
        await TestData.Sync(connection);

        for (var index = 0; index < 250; index++)
        {
            TestData.Sell(fest.Key, (fest.Beer, 1));
        }

        TestData.Restart();
        await TestData.Sync(connection);
        Assert.Equal([100, 100, 50], host.Batches); // REVIEW.md 1
        Assert.Equal(250, host.SalesOf(fest.Key.ListId).Count);
        Assert.Equal(87500, ReportService.Build(fest.Key).RevenueCents);
        Assert.Equal(0, TestData.Pending(connection));
    }

    [Fact]
    public async Task A_lost_answer_or_a_crash_between_sending_and_noting_books_nothing_twice()
    {
        var host = _data.AddServer();
        var connection = await TestData.ConnectAsync(host, FakeTapSale.Anna);
        var fest = TestData.NewEvent(connection);
        await TestData.Sync(connection);
        TestData.Sell(fest.Key, (fest.Beer, 1));
        var cancelled = TestData.Sell(fest.Key, (fest.Sausage, 1));
        SaleService.Cancel(fest.Key, cancelled.Id);

        foreach (var lost in new[] { "POST sales", $"POST sales/{cancelled.Id}" })
        {
            host.LosesAnswerOf = lost;
            await Assert.ThrowsAsync<ApiException>(() => TestData.Sync(connection));
            TestData.Restart();
        }

        await TestData.Sync(connection);
        Assert.Equal(3, host.SalesOf(fest.Key.ListId).Count);
        Assert.Equal(3, SaleService.History(fest.Key, new SaleFilter()).Count);
        Assert.Equal(0, TestData.Pending(connection));
        Assert.Equal(0, RefusedService.Count);
    }

    [Fact]
    public async Task A_refused_sale_does_not_hold_up_the_others_and_stays_until_the_person_decides()
    {
        var host = _data.AddServer();
        var connection = await TestData.ConnectAsync(host, FakeTapSale.Anna);
        var fest = TestData.NewEvent(connection);
        await TestData.Sync(connection);

        TestData.Sell(fest.Key, (fest.Beer, 1));
        // a shift the host does not know: somebody else opened one with this account
        var bad = TestData.Sell(fest.Key, (fest.Sausage, 1));
        TapSaleStore.Write(store =>
        {
            var call = store.Outbox(connection.Id).Last();
            store.RemoveOutbox(call.Sequence);
            store.Enqueue(connection.Id, OutboxKind.Sale, call.ListId, call.RecordId, System.Text.Json.JsonSerializer.Serialize(bad with { ShiftId = Guid.NewGuid() }, RecordFormat.Options));
        });
        TestData.Sell(fest.Key, (fest.Beer, 2));

        await TestData.Sync(connection);
        Assert.Equal(2, host.SalesOf(fest.Key.ListId).Count); // REVIEW.md 3
        var refused = Assert.Single(RefusedService.List());
        Assert.Equal((SaleErrors.ShiftUnknown, "Sommerfest", 400), (refused.Error, refused.ListName, refused.Sale!.TotalCents));
        Assert.Contains("Schicht", refused.Message);
        Assert.Equal((1, 400), RefusedService.Of(fest.Key));
        Assert.Equal(1050, ReportService.Build(fest.Key).RevenueCents);
        Assert.Contains("Wurst", System.Text.Encoding.UTF8.GetString(RefusedService.ExportCsv([refused])));

        RefusedService.SendAgain(refused);
        await TestData.Sync(connection);
        refused = Assert.Single(RefusedService.List()); // still the same reason: still here

        RefusedService.SendAgain(refused, withoutShift: true);
        await TestData.Sync(connection);
        Assert.Empty(RefusedService.List());
        Assert.Equal(1450, ReportService.Build(fest.Key).RevenueCents);
    }

    [Fact]
    public async Task A_batch_the_host_cannot_read_is_sent_one_by_one()
    {
        var host = _data.AddServer();
        var connection = await TestData.ConnectAsync(host, FakeTapSale.Anna);
        var fest = TestData.NewEvent(connection);
        await TestData.Sync(connection);
        TestData.Sell(fest.Key, (fest.Beer, 1));
        TestData.Sell(fest.Key, (fest.Beer, 2));
        host.Refuses = ("POST sales", HttpStatusCode.RequestEntityTooLarge, "too_large");
        await TestData.Sync(connection);
        Assert.Equal(2, host.SalesOf(fest.Key.ListId).Count);
        Assert.Equal(0, RefusedService.Count);
    }

    [Fact]
    public async Task Signed_out_keeps_the_data_and_the_outbox_and_signing_in_again_sends_it()
    {
        var host = _data.AddServer();
        var connection = await TestData.ConnectAsync(host, FakeTapSale.Anna);
        var fest = TestData.NewEvent(connection);
        await TestData.Sync(connection);
        TestData.Sell(fest.Key, (fest.Beer, 1));
        host.ForgetTokens();
        Assert.Equal(ApiFailure.SignedOut, (await Assert.ThrowsAsync<ApiException>(() => TestData.Sync(connection))).Failure);
        ConnectionService.SignedOut(connection.Id);

        // selling goes on
        TestData.Sell(fest.Key, (fest.Sausage, 1));
        Assert.True(ConnectionService.Get(connection.Id).IsSignedOut);
        Assert.Equal(2, TestData.Pending(connection));
        Assert.Equal(ConnectionState.SignedOut, SyncService.StatusOf(ConnectionService.Get(connection.Id)).State);

        // somebody else signs in: a connection of their own, Anna's outbox is not sent in their name
        var ben = await TestData.ConnectAsync(host, FakeTapSale.Ben);
        Assert.NotEqual(connection.Id, ben.Id);
        await TestData.Sync(ben);
        Assert.Empty(host.SalesOf(fest.Key.ListId));

        var again = await TestData.ConnectAsync(host, FakeTapSale.Anna);
        Assert.Equal(connection.Id, again.Id);
        await TestData.Sync(again);
        Assert.Equal(2, host.SalesOf(fest.Key.ListId).Count);
        Assert.Equal(0, TestData.Pending(connection));
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.RequestTimeout)]
    [InlineData(HttpStatusCode.InsufficientStorage)]
    public async Task The_outbox_waits_for_a_host_that_cannot_now(HttpStatusCode status)
    {
        var host = _data.AddServer();
        var connection = await TestData.ConnectAsync(host, FakeTapSale.Anna);
        var fest = TestData.NewEvent(connection);
        host.Fails = status;
        await Assert.ThrowsAsync<ApiException>(() => TestData.Sync(connection));
        Assert.Equal(6, TestData.Pending(connection));
        host.Fails = null;
        await TestData.Sync(connection);
        Assert.Equal(4, host.VersionsOf(fest.Key.ListId).Count);
    }

    // ---- A 4xx without a code is not yet an answer of TapSale ----------------------------------------------------------

    [Theory]
    [InlineData(ConnectionKind.MatCloud, HttpStatusCode.Forbidden)] // MatCloud's guard: the app is switched off
    [InlineData(ConnectionKind.Server, HttpStatusCode.NotFound)] // another site at that address
    [InlineData(ConnectionKind.Server, HttpStatusCode.BadRequest)]
    [InlineData(ConnectionKind.Server, HttpStatusCode.RequestEntityTooLarge)] // a proxy
    public async Task A_host_where_tapsale_does_not_answer_refuses_nothing(ConnectionKind kind, HttpStatusCode status)
    {
        var host = kind == ConnectionKind.MatCloud ? _data.AddCloud() : _data.AddServer();
        var connection = await TestData.ConnectAsync(host, FakeTapSale.Anna, kind);
        var fest = TestData.NewEvent(connection);
        await TestData.Sync(connection);
        ShiftService.Open(fest.Key, "50");
        var first = TestData.Sell(fest.Key, (fest.Beer, 1));
        TestData.Sell(fest.Key, (fest.Beer, 2));

        // switched off in the middle of a run: the person was asked for already, the calls of the outbox meet the guard
        host.Meanwhile = _ => host.FailsWithoutBody = status;
        host.Requests.Clear();
        var exception = await Assert.ThrowsAsync<ApiException>(() => TestData.Sync(connection));
        Assert.Equal((ApiFailure.NotAvailable, status), (exception.Failure, exception.Status));
        Assert.Equal(["GET me", "PUT shifts", "GET me"], host.Requests.Select(Short)); // asked once, then the run ended
        Assert.Equal((3, 0), (TestData.Pending(connection), RefusedService.Count));

        // the same with the sales in front
        host.Meanwhile = null;
        host.FailsWithoutBody = null;
        host.Blocks = ("^POST sales", status);
        host.Meanwhile = call => host.FailsWithoutBody = call.StartsWith("PUT shifts/", StringComparison.Ordinal) ? status : null;
        host.Requests.Clear();
        await Assert.ThrowsAsync<ApiException>(() => TestData.Sync(connection));
        Assert.Equal(["GET me", "PUT shifts", "POST sales", "GET me"], host.Requests.Select(Short));
        Assert.Equal((2, 0), (TestData.Pending(connection), RefusedService.Count));
        Assert.True(SaleService.Find(fest.Key, first.Id)!.IsPending);
        Assert.Equal(1050, ReportService.Build(fest.Key).RevenueCents);

        host.Meanwhile = null;
        host.FailsWithoutBody = null;
        host.Blocks = null;
        await TestData.Sync(connection);
        Assert.Equal((0, 2), (TestData.Pending(connection), host.SalesOf(fest.Key.ListId).Count));
    }

    [Fact]
    public async Task A_refusal_without_a_code_counts_when_tapsale_answers_there()
    {
        var host = _data.AddServer();
        var connection = await TestData.ConnectAsync(host, FakeTapSale.Anna);
        var fest = TestData.NewEvent(connection);
        await TestData.Sync(connection);
        TestData.Sell(fest.Key, (fest.Beer, 1));
        TestData.Sell(fest.Key, (fest.Sausage, 1));
        ListService.Update(fest.Key, "Herbstfest", CategoryDisplayMode.Filter, true);
        ListService.DeleteProduct(fest.Key, fest.Deposit.Id);
        host.Blocks = ("^POST sales|^PUT lists/[^/]+$", HttpStatusCode.RequestEntityTooLarge);
        host.Requests.Clear();
        await TestData.Sync(connection);

        // the batch, then one by one; each time TapSale is asked whether it is there
        Assert.Equal(["GET me", "POST sales", "GET me", "POST sales", "GET me", "POST sales", "GET me", "PUT lists", "GET me", "DELETE lists/products"], host.Requests.Take(10).Select(Short));
        Assert.Equal(0, TestData.Pending(connection));
        Assert.Equal((2, 750), RefusedService.Of(fest.Key));
        Assert.Contains(RefusedService.List(), entry => entry is { Kind: OutboxKind.ListPut, IsSale: false } && entry.Message.Contains("413", StringComparison.Ordinal));
        Assert.Equal("Sommerfest", ListService.Get(fest.Key).Name);
    }

    [Fact]
    public async Task Deleting_what_is_gone_already_is_done_also_without_a_code()
    {
        var host = _data.AddServer();
        var connection = await TestData.ConnectAsync(host, FakeTapSale.Anna);
        var fest = TestData.NewEvent(connection);
        await TestData.Sync(connection);
        ListService.DeleteProduct(fest.Key, fest.Sausage.Id);
        host.Blocks = ("^DELETE ", HttpStatusCode.NotFound);
        await TestData.Sync(connection);
        Assert.Equal((0, 0), (TestData.Pending(connection), RefusedService.Count));
    }

    [Fact]
    public async Task Signed_out_behind_an_answer_without_a_code_is_signed_out_and_keeps_everything()
    {
        var host = _data.AddCloud();
        var connection = await TestData.ConnectAsync(host, FakeTapSale.Anna, ConnectionKind.MatCloud);
        var fest = TestData.NewEvent(connection);
        await TestData.Sync(connection);
        TestData.Sell(fest.Key, (fest.Beer, 1));
        TestData.Sell(fest.Key, (fest.Beer, 1));
        host.Blocks = ("^POST sales", HttpStatusCode.Forbidden);
        host.Meanwhile = _ => host.ForgetTokens(); // between GET me at the start and the sales

        SyncService.RunsInBackground = true;
        SyncService.Start(connection.Id);
        await Until(() => ConnectionService.Get(connection.Id).IsSignedOut);
        Assert.Equal((2, 0), (TestData.Pending(connection), RefusedService.Count));
        Assert.Equal(2, SaleService.History(fest.Key, new SaleFilter()).Count);
    }

    [Fact]
    public async Task The_status_says_what_the_host_said_and_the_sales_go_when_it_is_back()
    {
        var host = _data.AddCloud();
        var connection = await TestData.ConnectAsync(host, FakeTapSale.Anna, ConnectionKind.MatCloud);
        var fest = TestData.NewEvent(connection);
        SyncService.RunsInBackground = true;
        SyncService.Start(connection.Id);
        await Until(() => TestData.Pending(connection) == 0 && SyncService.StatusOf(ConnectionService.Get(connection.Id)).State == ConnectionState.Online);

        host.FailsWithoutBody = HttpStatusCode.Forbidden;
        TestData.Sell(fest.Key, (fest.Beer, 1));
        await Until(() => SyncService.StatusOf(ConnectionService.Get(connection.Id)).State == ConnectionState.Offline);
        Assert.Equal(FakeTapSale.GuardMessage, SyncService.StatusOf(ConnectionService.Get(connection.Id)).Message);
        Assert.Equal((1, 0), (TestData.Pending(connection), RefusedService.Count));

        host.FailsWithoutBody = null;
        SyncService.Kick(connection.Id);
        await Until(() => host.SalesOf(fest.Key.ListId).Count == 1 && TestData.Pending(connection) == 0);
    }

    // ---- A 2xx that is not what the API promises -----------------------------------------------------------------------

    public static TheoryData<string, HttpStatusCode, string> PagesOfOthers()
    {
        var data = new TheoryData<string, HttpStatusCode, string>();
        foreach (var call in new[]
                 {
                     "^PUT lists/[^/]+$", "^PUT lists/[^/]+/categories/", "^PUT lists/[^/]+/products/[^/]+$", "^PUT lists/[^/]+/order", "^PUT lists/[^/]+/products/[^/]+/image", "^PUT shifts/",
                     "^POST sales$", "^POST sales/[^/]+/cancel", "^POST shifts/[^/]+/close", "^POST tse/[^/]+/abort", "^DELETE lists/[^/]+/products/[^/]+/image", "^DELETE lists/[^/]+/products/[^/]+$",
                     "^DELETE lists/[^/]+/categories/", "^DELETE lists/[^/]+$",
                 })
        {
            data.Add(call, HttpStatusCode.OK, "<html>Willkommen im Hotel</html>");
            data.Add(call, HttpStatusCode.Found, "<html>Weiter zur Anmeldung</html>");
            if (!call.Contains("order", StringComparison.Ordinal) && (!call.StartsWith("^DELETE", StringComparison.Ordinal) || call.EndsWith("image", StringComparison.Ordinal)))
            {
                data.Add(call, HttpStatusCode.OK, """{"status":"login"}"""); // where a record is promised
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(PagesOfOthers))]
    public async Task The_page_of_a_hotels_network_takes_no_call_out_of_the_outbox(string call, HttpStatusCode status, string body)
    {
        var host = _data.AddServer();
        var connection = await TestData.ConnectAsync(host, FakeTapSale.Anna);
        var old = TestData.NewEvent(connection, "Altes Fest");
        await TestData.Sync(connection);

        // one of every kind
        var fest = TestData.NewEvent(connection);
        ListService.SetImage(fest.Key, fest.Beer.Id, ListTests.Png);
        ListService.Reorder(fest.Key, null, [fest.Sausage.Id, fest.Beer.Id]);
        var shift = ShiftService.Open(fest.Key, "100").Shift;
        var sale = TestData.Sell(fest.Key, (fest.Beer, 1));
        TestData.Sell(fest.Key, (fest.Beer, 2));
        SaleService.Cancel(fest.Key, sale.Id);
        ShiftService.Close(connection.Id, shift.Id, "107");
        TapSaleStore.Write(store => ListService.Enqueue(store, connection, OutboxKind.OrderAbort, fest.Key.ListId, Guid.NewGuid(), new FiscalAbortInput { ListId = fest.Key.ListId, TillId = SettingsService.TillId }));
        ListService.RemoveImage(fest.Key, fest.Beer.Id);
        ListService.DeleteProduct(fest.Key, fest.DepositReturn.Id);
        ListService.DeleteCategory(fest.Key, fest.Drinks.Id);
        ListService.Delete(old.Key, "Altes Fest");
        var kinds = TapSaleStore.Read(store => store.Outbox(connection.Id)).Select(entry => entry.Kind).ToList();
        Assert.Equal(Enum.GetValues<OutboxKind>().Order(), kinds.Distinct().Order());

        host.Answers = (call, status, body);
        Assert.True((await Assert.ThrowsAsync<ApiException>(() => TestData.Sync(connection))).KeepsCall);
        var left = TapSaleStore.Read(store => store.Outbox(connection.Id)).Select(entry => entry.Kind).ToList();
        Assert.NotEmpty(left);
        Assert.Equal(kinds.TakeLast(left.Count), left); // what was answered by TapSale went, the rest waits in its order
        Assert.Equal(0, RefusedService.Count);

        host.Answers = null;
        await TestData.Sync(connection);
        Assert.Equal((0, 0), (TestData.Pending(connection), RefusedService.Count));
        var there = host.Lists.Single();
        Assert.Equal(("Sommerfest", 3, 0), (there.Name, there.Products.Count, there.Categories.Count));
        Assert.Equal(3, host.SalesOf(fest.Key.ListId).Count);
        Assert.Equal(10700, Assert.Single(host.ShiftsOf(fest.Key.ListId)).CountedCents);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("<html>Willkommen im Hotel</html>")]
    public async Task No_lists_from_somebody_else_remove_nothing_here(string body)
    {
        var host = _data.AddServer();
        var connection = await TestData.ConnectAsync(host, FakeTapSale.Anna);
        var fest = TestData.NewEvent(connection);
        await TestData.Sync(connection);
        TestData.Sell(fest.Key, (fest.Beer, 1));
        host.Share(fest.Key.ListId, FakeTapSale.Ben, ListRole.Seller); // something new: the lists are read
        host.Answers = ("^GET lists$", HttpStatusCode.OK, body);
        // a sale that is made while the lists are read still waits when they are taken
        host.Meanwhile = call =>
        {
            if (call == "GET lists")
            {
                host.Meanwhile = null;
                TestData.Sell(fest.Key, (fest.Beer, 1));
            }
        };
        await Assert.ThrowsAsync<ApiException>(() => TestData.Sync(connection));
        Assert.Equal("Sommerfest", ListService.Get(fest.Key).Name);
        Assert.Equal(2, SaleService.History(fest.Key, new SaleFilter()).Count);
        Assert.Equal((1, 0), (TestData.Pending(connection), RefusedService.Count));
    }

    [Fact]
    public async Task A_price_changed_offline_and_the_sales_after_it_arrive_right()
    {
        var host = _data.AddServer();
        var connection = await TestData.ConnectAsync(host, FakeTapSale.Anna);
        var fest = TestData.NewEvent(connection);
        await TestData.Sync(connection);
        host.IsOffline = true;

        TestData.Sell(fest.Key, (fest.Beer, 1));
        var dearer = ListService.SaveProduct(fest.Key, fest.Beer.Id, new ProductInput("Bier", "3,80", ProductKind.Product, fest.Drinks.Id, "#C98A1B", "beer"));
        TestData.Sell(fest.Key, (dearer, 1));
        host.IsOffline = false;

        await TestData.Sync(connection);
        Assert.Equal([350, 380], host.SalesOf(fest.Key.ListId).Select(sale => sale.TotalCents));
        Assert.Equal(0, RefusedService.Count);
        Assert.Equal(380, ListService.Get(fest.Key).List.Products.Single(product => product.Id == fest.Beer.Id).PriceCents);
    }

    [Fact]
    public async Task A_change_that_waits_here_is_not_overwritten_by_the_lists_of_the_host()
    {
        var host = _data.AddServer();
        var connection = await TestData.ConnectAsync(host, FakeTapSale.Anna);
        var fest = TestData.NewEvent(connection);
        await TestData.Sync(connection);
        host.ChangeProduct(fest.Key.ListId, fest.Sausage.Id, product => product with { Name = "Bratwurst", VersionId = Guid.NewGuid() });
        ListService.Update(fest.Key, "Sommerfest 2026", CategoryDisplayMode.Sections, true);
        Assert.Equal("Wurst", ListService.Get(fest.Key).List.Products.Single(product => product.Id == fest.Sausage.Id).Name);

        await TestData.Sync(connection);
        var list = ListService.Get(fest.Key).List;
        Assert.Equal(("Sommerfest 2026", CategoryDisplayMode.Sections), (list.Name, list.CategoryDisplayMode));
        Assert.Equal("Bratwurst", list.Products.Single(product => product.Id == fest.Sausage.Id).Name);
    }

    [Fact]
    public async Task What_the_person_does_while_the_host_answers_is_not_lost()
    {
        var host = _data.AddServer();
        var connection = await TestData.ConnectAsync(host, FakeTapSale.Anna);
        var fest = TestData.NewEvent(connection);
        await TestData.Sync(connection);
        host.Share(fest.Key.ListId, FakeTapSale.Ben, ListRole.Seller);
        Sale? sale = null;
        host.Meanwhile = call =>
        {
            if (call == "GET lists")
            {
                host.Meanwhile = null;
                // the answer is on its way and knows nothing of this
                ListService.Update(fest.Key, "Herbstfest", CategoryDisplayMode.Filter, true);
                ListService.DeleteProduct(fest.Key, fest.Sausage.Id);
                sale = TestData.Sell(fest.Key, (fest.Beer, 1));
            }
        };

        await TestData.Sync(connection);
        Assert.Equal("Herbstfest", ListService.Get(fest.Key).Name);
        Assert.DoesNotContain(ListService.Get(fest.Key).List.Products, product => product.Name == "Wurst");
        Assert.True(SaleService.Find(fest.Key, sale!.Id)!.IsPending);

        await TestData.Sync(connection);
        Assert.Equal((0, "Herbstfest", 3), (TestData.Pending(connection), host.Lists.Single().Name, host.Lists.Single().Products.Count));
        Assert.Equal(1, ListService.Get(fest.Key).List.MemberCount); // and the host's news came too
        Assert.Single(host.SalesOf(fest.Key.ListId));

        // the feed starts again (another role) while a sale is made here: it stays, and is booked once
        host.Share(fest.Key.ListId, FakeTapSale.Ben, ListRole.Manager);
        TapSaleStore.Write(store => store.SaveFeed(fest.Key, FeedPosition.Start));
        host.Meanwhile = call =>
        {
            if (call.Contains("/feed", StringComparison.Ordinal))
            {
                host.Meanwhile = null;
                sale = TestData.Sell(fest.Key, (fest.Beer, 2));
            }
        };
        await TestData.Sync(connection);
        Assert.True(SaleService.Find(fest.Key, sale.Id)!.IsPending);
        await TestData.Sync(connection);
        Assert.Equal((2, 2), (host.SalesOf(fest.Key.ListId).Count, SaleService.History(fest.Key, new SaleFilter()).Count));
    }

    [Fact]
    public async Task Another_call_the_host_refuses_leaves_a_note_and_the_state_of_the_host()
    {
        var host = _data.AddServer();
        var connection = await TestData.ConnectAsync(host, FakeTapSale.Anna);
        var fest = TestData.NewEvent(connection);
        await TestData.Sync(connection);
        host.Share(fest.Key.ListId, FakeTapSale.Ben, ListRole.Seller);
        host.Sell(fest.Key.ListId, FakeTapSale.Ben, DateTimeOffset.UtcNow, (fest.Sausage.Id, 1));

        // Ben sold it meanwhile; here nobody knows yet
        ListService.DeleteProduct(fest.Key, fest.Sausage.Id);
        TestData.Sell(fest.Key, (fest.Beer, 1));
        await TestData.Sync(connection);

        var note = Assert.Single(RefusedService.List());
        Assert.Equal(("has_sales", OutboxKind.ProductDelete, false), (note.Error, note.Kind, note.IsSale));
        Assert.Contains(ListService.Get(fest.Key).List.Products, product => product.Name == "Wurst");
        Assert.Equal(2, SaleService.History(fest.Key, new SaleFilter()).Count);
        RefusedService.Remove(note);
        Assert.Equal(0, RefusedService.Count);
    }

    // ---- A shift the host does not open ------------------------------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // closed here as well before anything was sent
    public async Task A_shift_that_is_open_elsewhere_already_lets_its_sales_go_without_it(bool closed)
    {
        var host = _data.AddServer();
        var (connection, fest, there) = await WithAShiftAtAnotherTill(host);
        var here = ShiftService.Open(fest.Key, "100").Shift;
        var first = TestData.Sell(fest.Key, (fest.Beer, 1));
        TestData.Sell(fest.Key, (fest.Sausage, 1));
        SaleService.Cancel(fest.Key, first.Id);
        if (closed)
        {
            ShiftService.Close(connection.Id, here.Id, "104");
        }

        host.Requests.Clear();
        await TestData.Sync(connection);

        Assert.Equal(["PUT shifts", "POST sales", "POST sales/cancel"], host.Requests.Where(call => !call.StartsWith("GET", StringComparison.Ordinal)).Select(Short)); // no closing
        Assert.Equal(0, TestData.Pending(connection));
        var note = Assert.Single(RefusedService.List()); // and none of the sales
        Assert.Equal((OutboxKind.ShiftOpen, "shift_open", here.Id, false), (note.Kind, note.Error, note.Id, note.IsSale));
        Assert.StartsWith("Du hast hier schon eine offene Schicht.", note.Message);
        Assert.Contains("ohne Schicht übertragen", note.Message);

        Assert.Equal(3, host.SalesOf(fest.Key.ListId).Count);
        Assert.All(host.SalesOf(fest.Key.ListId).Where(sale => sale.Kind == SaleKind.Sale), sale => Assert.Null(sale.ShiftId));
        Assert.Equal((there.Id, null), (Assert.Single(host.ShiftsOf(fest.Key.ListId)).Id, host.ShiftsOf(fest.Key.ListId)[0].ClosedAt));
        Assert.Null(ShiftService.Find(connection.Id, here.Id));
        Assert.Equal(there.Id, ShiftService.Current(fest.Key)!.Shift.Id);
        Assert.Equal((400, 3), (ReportService.Build(fest.Key).RevenueCents, SaleService.History(fest.Key, new SaleFilter()).Count));

        // the next sale goes into the shift the host knows
        Assert.Equal(there.Id, TestData.Sell(fest.Key, (fest.Beer, 1)).ShiftId);
        await TestData.Sync(connection);
        Assert.Equal((0, 1), (TestData.Pending(connection), RefusedService.Count));
    }

    [Fact]
    public async Task The_sales_lose_the_refused_shift_in_one_step_with_it()
    {
        var host = _data.AddServer();
        var (connection, fest, _) = await WithAShiftAtAnotherTill(host);
        var here = ShiftService.Open(fest.Key, "100").Shift;
        var before = TestData.Sell(fest.Key, (fest.Beer, 1));
        Sale? meanwhile = null;
        host.Meanwhile = call =>
        {
            if (call.StartsWith("PUT shifts/", StringComparison.Ordinal))
            {
                host.Meanwhile = null;
                meanwhile = TestData.Sell(fest.Key, (fest.Sausage, 1)); // sold while the refusal is on its way
                TapSaleStore.BeforeCommitForTests = () => throw new IOException("the power went off");
            }
        };
        await Assert.ThrowsAsync<IOException>(() => TestData.Sync(connection));
        TapSaleStore.BeforeCommitForTests = null;
        TestData.Restart();

        // nothing of it happened: the shift, its sales and their calls belong together as before
        Assert.Equal(here.Id, ShiftService.Current(fest.Key)!.Shift.Id);
        Assert.Equal((3, 0), (TestData.Pending(connection), RefusedService.Count));
        Assert.All(TapSaleStore.Read(store => store.Outbox(connection.Id)).Where(call => call.Kind == OutboxKind.Sale), call => Assert.Equal(here.Id, OutboxSender.SaleOf(call).ShiftId));

        await TestData.Sync(connection);
        Assert.Equal([before.Id, meanwhile!.Id], host.SalesOf(fest.Key.ListId).Select(sale => sale.Id));
        Assert.All(SaleService.History(fest.Key, new SaleFilter()), entry => Assert.Null(entry.Sale.ShiftId));
        Assert.Equal(OutboxKind.ShiftOpen, Assert.Single(RefusedService.List()).Kind);
    }

    [Fact]
    public async Task After_a_refused_shift_the_sales_here_have_none_also_while_they_still_wait()
    {
        var host = _data.AddServer();
        var (connection, fest, _) = await WithAShiftAtAnotherTill(host);
        ShiftService.Open(fest.Key, "100");
        var sale = TestData.Sell(fest.Key, (fest.Beer, 1));
        host.Meanwhile = call => host.IsOffline = call.StartsWith("PUT shifts/", StringComparison.Ordinal); // the network goes after the refusal
        await Assert.ThrowsAsync<ApiException>(() => TestData.Sync(connection));
        TestData.Restart();

        var entry = SaleService.Find(fest.Key, sale.Id)!;
        Assert.Equal((null, true), (entry.Sale.ShiftId, entry.IsPending));
        Assert.Null(ShiftService.Current(fest.Key));
        Assert.Null(TestData.Sell(fest.Key, (fest.Beer, 1)).ShiftId); // selling goes on
        Assert.Equal((2, 1), (TestData.Pending(connection), RefusedService.Count));

        host.Meanwhile = null;
        host.IsOffline = false;
        await TestData.Sync(connection);
        Assert.Equal((0, 1, 2), (TestData.Pending(connection), RefusedService.Count, host.SalesOf(fest.Key.ListId).Count));
    }

    [Fact]
    public async Task Any_refusal_of_a_shift_lets_its_sales_go_and_those_of_other_shifts_alone()
    {
        var host = _data.AddServer();
        var connection = await TestData.ConnectAsync(host, FakeTapSale.Anna);
        var fest = TestData.NewEvent(connection);
        await TestData.Sync(connection);
        var first = ShiftService.Open(fest.Key, "100").Shift;
        var a = TestData.Sell(fest.Key, (fest.Beer, 1));
        ShiftService.Close(connection.Id, first.Id, "103,50");
        var second = ShiftService.Open(fest.Key, "50").Shift;
        var b = TestData.Sell(fest.Key, (fest.Beer, 1));
        host.Refuses = ("PUT shifts/", HttpStatusCode.UnprocessableEntity, "invalid"); // the first one only
        await TestData.Sync(connection);

        Assert.Equal(0, TestData.Pending(connection));
        Assert.Equal(first.Id, Assert.Single(RefusedService.List()).Id);
        Assert.Equal((null, second.Id), (host.SalesOf(fest.Key.ListId).Single(sale => sale.Id == a.Id).ShiftId, host.SalesOf(fest.Key.ListId).Single(sale => sale.Id == b.Id).ShiftId));
        Assert.Equal(second.Id, Assert.Single(host.ShiftsOf(fest.Key.ListId)).Id);

        // a shift nothing was sold in: the note has nothing to say about sales
        ShiftService.Close(connection.Id, second.Id, "53,50");
        ShiftService.Open(fest.Key, "20");
        RefusedService.Remove(RefusedService.List()[0]);
        host.Refuses = ("PUT shifts/", HttpStatusCode.UnprocessableEntity, "invalid");
        await TestData.Sync(connection);
        Assert.Equal("Abgelehnt: invalid", Assert.Single(RefusedService.List()).Message);
    }

    /// <summary>The same account has a shift open at a second till; this one does not know of it yet.</summary>
    private async Task<(Connection Connection, Event Fest, Shift There)> WithAShiftAtAnotherTill(FakeTapSale host)
    {
        var connection = await TestData.ConnectAsync(host, FakeTapSale.Anna);
        var fest = TestData.NewEvent(connection);
        await TestData.Sync(connection);
        _data.UseComputer("kasse-2");
        var second = await TestData.ConnectAsync(host, FakeTapSale.Anna);
        await TestData.Sync(second);
        var there = ShiftService.Open(new ListKey(second.Id, fest.Key.ListId), "50").Shift;
        await TestData.Sync(second);
        _data.UseComputer("kasse-1");
        return (connection, fest, there);
    }

    [Fact]
    public async Task Another_role_reads_the_feed_again_from_the_start()
    {
        var host = _data.AddServer();
        var anna = await TestData.ConnectAsync(host, FakeTapSale.Anna);
        var fest = TestData.NewEvent(anna);
        TestData.Sell(fest.Key, (fest.Beer, 1));
        await TestData.Sync(anna);
        host.Share(fest.Key.ListId, FakeTapSale.Ben, ListRole.Seller);

        _data.UseComputer("ben");
        var ben = await TestData.ConnectAsync(host, FakeTapSale.Ben);
        await TestData.Sync(ben);
        var key = new ListKey(ben.Id, fest.Key.ListId);
        TestData.Sell(key, (ListService.Get(key).List.Products.Single(product => product.Name == "Wurst"), 1));
        await TestData.Sync(ben);
        Assert.Equal(400, Assert.Single(SaleService.History(key, new SaleFilter())).Sale.TotalCents);
        Assert.Throws<BusinessException>(() => SaleService.Cancel(key, SaleService.History(key, new SaleFilter())[0].Sale.Id));
        Assert.Throws<BusinessException>(() => ListService.Update(key, "Meins", CategoryDisplayMode.Filter, true));

        // Ben becomes a manager: now he sees Anna's sales too
        host.Share(fest.Key.ListId, FakeTapSale.Ben, ListRole.Manager);
        await TestData.Sync(ben);
        Assert.Equal(2, SaleService.History(key, new SaleFilter()).Count);
        SaleService.Cancel(key, host.SalesOf(fest.Key.ListId)[0].Id);
        await TestData.Sync(ben);
        Assert.Equal(3, host.SalesOf(fest.Key.ListId).Count);

        // and a seller again: the others' sales go from this computer
        host.Share(fest.Key.ListId, FakeTapSale.Ben, ListRole.Seller);
        await TestData.Sync(ben);
        Assert.All(SaleService.History(key, new SaleFilter()), entry => Assert.Equal(FakeTapSale.Ben.Id, entry.Sale.Seller.Id));
    }

    [Fact]
    public async Task A_list_that_is_gone_keeps_its_unsent_sales_as_refused()
    {
        var host = _data.AddServer();
        var anna = await TestData.ConnectAsync(host, FakeTapSale.Anna);
        var fest = TestData.NewEvent(anna);
        await TestData.Sync(anna);
        host.Share(fest.Key.ListId, FakeTapSale.Ben, ListRole.Seller);

        _data.UseComputer("ben");
        var ben = await TestData.ConnectAsync(host, FakeTapSale.Ben);
        await TestData.Sync(ben);
        var key = new ListKey(ben.Id, fest.Key.ListId);
        TestData.Sell(key, (ListService.Get(key).List.Products.Single(product => product.Name == "Bier"), 1));
        host.Share(fest.Key.ListId, FakeTapSale.Ben, null);
        await TestData.Sync(ben);

        Assert.Null(ListService.Find(key));
        var refused = Assert.Single(RefusedService.List());
        Assert.Equal((SaleErrors.ListUnknown, 350), (refused.Error, refused.Sale!.TotalCents));

        // it comes back: everything from the start, and the sale can be sent again
        host.Share(fest.Key.ListId, FakeTapSale.Ben, ListRole.Seller);
        await TestData.Sync(ben);
        RefusedService.SendAgain(refused);
        await TestData.Sync(ben);
        Assert.Single(SaleService.History(key, new SaleFilter()));
        Assert.Equal(0, RefusedService.Count);
    }

    [Fact]
    public async Task Two_connections_at_once_do_not_wait_for_each_other()
    {
        var server = _data.AddServer();
        var cloud = _data.AddCloud();
        var own = await TestData.ConnectAsync(server, FakeTapSale.Anna);
        var mat = await TestData.ConnectAsync(cloud, FakeTapSale.Anna, ConnectionKind.MatCloud);
        var here = ConnectionService.AddLocal("Anna");
        var a = TestData.NewEvent(own, "Vereinsheim");
        var b = TestData.NewEvent(mat, "Weihnachtsmarkt");
        TestData.NewEvent(here, "Flohmarkt");
        server.IsOffline = true;
        TestData.Sell(a.Key, (a.Beer, 1));
        TestData.Sell(b.Key, (b.Beer, 1));

        await Assert.ThrowsAsync<ApiException>(() => TestData.Sync(own));
        await TestData.Sync(mat);
        Assert.Single(cloud.SalesOf(b.Key.ListId));
        Assert.Equal((7, 0), (TestData.Pending(own), TestData.Pending(mat)));
        Assert.Equal(["Flohmarkt", "Vereinsheim", "Weihnachtsmarkt"], ListService.List().Select(entry => entry.Name));

        server.IsOffline = false;
        await TestData.Sync(own);
        Assert.Single(server.SalesOf(a.Key.ListId));
        Assert.Single(server.Lists);
    }

    [Fact]
    public async Task The_sales_of_other_tills_arrive_with_the_next_round()
    {
        var host = _data.AddServer();
        var connection = await TestData.ConnectAsync(host, FakeTapSale.Anna);
        var fest = TestData.NewEvent(connection);
        await TestData.Sync(connection);
        host.Requests.Clear();
        await TestData.Sync(connection); // 304: no feed is read
        Assert.DoesNotContain(host.Requests, call => call.Contains("/feed", StringComparison.Ordinal));

        host.Share(fest.Key.ListId, FakeTapSale.Ben, ListRole.Seller);
        for (var index = 0; index < 600; index++)
        {
            host.Sell(fest.Key.ListId, FakeTapSale.Ben, DateTimeOffset.UtcNow, (fest.Beer.Id, 1));
        }

        await TestData.Sync(connection);
        Assert.Equal(600, ReportService.Build(fest.Key, sellerId: FakeTapSale.Ben.Id).SaleCount); // more than one page
        Assert.Equal("Ben Koch", SaleService.Sellers(fest.Key).Single().Name);
    }

    [Fact]
    public async Task The_loop_in_the_background_sends_and_hears_of_changes_and_notices_a_sign_out()
    {
        var host = _data.AddServer();
        var connection = await TestData.ConnectAsync(host, FakeTapSale.Anna);
        var fest = TestData.NewEvent(connection);
        SyncService.RunsInBackground = true;
        SyncService.Start(connection.Id);
        await Until(() => TestData.Pending(connection) == 0 && host.Lists.Count == 1);
        TestData.Sell(fest.Key, (fest.Beer, 1));
        await Until(() => host.SalesOf(fest.Key.ListId).Count == 1);

        host.Share(fest.Key.ListId, FakeTapSale.Ben, ListRole.Seller);
        host.Sell(fest.Key.ListId, FakeTapSale.Ben, DateTimeOffset.UtcNow, (fest.Beer.Id, 2));
        await Until(() => SaleService.History(fest.Key, new SaleFilter()).Count == 2);
        await Until(() => SyncService.StatusOf(connection).State == ConnectionState.Online);

        host.ForgetTokens();
        await Until(() => ConnectionService.Get(connection.Id).IsSignedOut);
    }

    [Fact]
    public async Task People_of_a_list_are_changed_at_the_host()
    {
        var host = _data.AddServer();
        var connection = await TestData.ConnectAsync(host, FakeTapSale.Anna);
        var fest = TestData.NewEvent(connection);
        await TestData.Sync(connection);

        Assert.Equal(nameof(MemberInput.Person), (await Assert.ThrowsAsync<BusinessException>(() => MemberService.AddAsync(fest.Key, "nobody@example.com", ListRole.Seller))).Field);
        await MemberService.AddAsync(fest.Key, " ben@example.com ", ListRole.Seller);
        await Assert.ThrowsAsync<BusinessException>(() => MemberService.AddAsync(fest.Key, "ben@example.com", ListRole.Seller));
        await Assert.ThrowsAsync<BusinessException>(() => MemberService.SetRoleAsync(fest.Key, FakeTapSale.Ben.Id, ListRole.Owner));
        await MemberService.SetRoleAsync(fest.Key, FakeTapSale.Ben.Id, ListRole.Manager);
        Assert.Equal([("Anna Berger", ListRole.Owner, true), ("Ben Koch", ListRole.Manager, false)], (await MemberService.ListAsync(fest.Key)).Select(member => (member.Name, member.Role, member.IsYou)));
        await TestData.Sync(connection);
        Assert.Equal(1, ListService.Get(fest.Key).List.MemberCount);
        await Assert.ThrowsAsync<BusinessException>(() => MemberService.LeaveAsync(fest.Key));

        _data.UseComputer("ben");
        var ben = await TestData.ConnectAsync(host, FakeTapSale.Ben);
        await TestData.Sync(ben);
        var key = new ListKey(ben.Id, fest.Key.ListId);
        Assert.True(ListService.Get(key) is { CanEdit: true, CanShare: false, CanLeave: true, CanSeeMembers: true });
        await Assert.ThrowsAsync<BusinessException>(() => MemberService.RemoveAsync(key, FakeTapSale.Anna.Id));
        await MemberService.LeaveAsync(key);
        await TestData.Sync(ben);
        Assert.Empty(ListService.List());
    }

    [Fact]
    public async Task A_list_is_deleted_at_the_host_and_one_with_unsent_sales_is_not()
    {
        var host = _data.AddServer();
        var connection = await TestData.ConnectAsync(host, FakeTapSale.Anna);
        var fest = TestData.NewEvent(connection);
        await TestData.Sync(connection);
        TestData.Sell(fest.Key, (fest.Beer, 1));
        Assert.Throws<BusinessException>(() => ListService.Delete(fest.Key, "Sommerfest"));
        await TestData.Sync(connection);
        ListService.Delete(fest.Key, "Sommerfest");
        Assert.Empty(ListService.List());
        await TestData.Sync(connection);
        Assert.Empty(host.Lists);

        // a list the host never had goes without a note
        ListService.Delete(TestData.NewEvent(connection, "Versuch").Key);
        await TestData.Sync(connection);
        Assert.Equal((0, 0), (RefusedService.Count, TestData.Pending(connection)));
    }

    /// <summary>"PUT lists/…/products/…" as "PUT lists/products": what was called, without the ids.</summary>
    private static string Short(string call) => string.Join('/', call.Split('?')[0].Split('/').Where(part => !Guid.TryParse(part, out _)));

    private static async Task Until(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 500; attempt++)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(20);
        }

        Assert.Fail("It did not happen within ten seconds.");
    }
}
