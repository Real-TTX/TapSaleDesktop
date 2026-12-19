using MatCloud.Contract;
using TapSale.Core.Business;
using TapSale.Core.Infrastructure;
using TapSale.Core.Models;

namespace TapSale.Tests;

/// <summary>Connecting and disconnecting: the sign-in in the browser at a server and at MatCloud, MatLauncher's hand-over, and "Übertragen nach …".</summary>
public sealed class ConnectionTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [Fact]
    public async Task The_sign_in_at_a_server_shows_a_code_and_waits_for_the_browser()
    {
        var host = _data.AddServer();
        SettingsService.Update(settings => settings with { DeviceName = "Kasse Eingang" });
        var pending = await ConnectionService.StartSignInAsync(ConnectionKind.Server, "kasse.example.com/");
        Assert.Equal("https://kasse.example.com", pending.ServerUrl);
        Assert.Equal($"https://kasse.example.com/Account/Apps/Link?code={pending.UserCode}", pending.VerificationUrl);
        Assert.Equal("Kasse Eingang", host.LastDeviceName);

        var waiting = ConnectionService.CompleteSignInAsync(pending);
        await Task.Delay(40);
        Assert.False(waiting.IsCompleted);
        host.IsOffline = true; // a short break does not end it
        await Task.Delay(40);
        host.IsOffline = false;
        host.Allow(pending.UserCode, FakeTapSale.Anna);
        var connection = await waiting;

        Assert.Equal((ConnectionKind.Server, "Anna Berger", "anna@example.com", "Europe/Berlin"), (connection.Kind, connection.PersonName, connection.Email, connection.TimeZone));
        Assert.True(connection.Can("share"));
        Assert.Equal("kasse.example.com", ConnectionService.NameOf(connection));
        Assert.Equal("", TapSaleStore.Read(store => store.ProtectedToken(connection.Id)).Replace("test", "", StringComparison.Ordinal)); // never the token itself in the store
    }

    [Fact]
    public async Task The_sign_in_at_matcloud_uses_matclouds_own_protocol()
    {
        var cloud = _data.AddCloud();
        var pending = await ConnectionService.StartSignInAsync(ConnectionKind.MatCloud, "");
        Assert.Equal(Connection.DefaultCloudUrl, pending.ServerUrl);
        cloud.Allow(pending.UserCode, FakeTapSale.Ben);
        var connection = await ConnectionService.CompleteSignInAsync(pending);
        Assert.Equal((ConnectionKind.MatCloud, "Ben Koch", "MatCloud"), (connection.Kind, connection.PersonName, ConnectionService.NameOf(connection)));
        await TestData.Sync(connection);
        await ConnectionService.DisconnectAsync(connection.Id);
        Assert.Empty(ConnectionService.List());
    }

    [Fact]
    public async Task A_refused_an_expired_and_an_impossible_sign_in_say_why()
    {
        var host = _data.AddServer();
        var pending = await ConnectionService.StartSignInAsync(ConnectionKind.Server, host.Url);
        host.Deny(pending.UserCode);
        Assert.Contains("abgelehnt", (await Assert.ThrowsAsync<BusinessException>(() => ConnectionService.CompleteSignInAsync(pending))).Message);

        pending = await ConnectionService.StartSignInAsync(ConnectionKind.Server, host.Url);
        host.Expire(pending.UserCode);
        Assert.Contains("abgelaufen", (await Assert.ThrowsAsync<BusinessException>(() => ConnectionService.CompleteSignInAsync(pending))).Message);

        host.HasNoSignIn = true;
        Assert.Contains("Update", (await Assert.ThrowsAsync<BusinessException>(() => ConnectionService.StartSignInAsync(ConnectionKind.Server, host.Url))).Message);
        foreach (var bad in new[] { "", "ftp://kasse", "https://nobody.example.com" })
        {
            Assert.Equal(nameof(Connection.ServerUrl), (await Assert.ThrowsAsync<BusinessException>(() => ConnectionService.StartSignInAsync(ConnectionKind.Server, bad))).Field);
        }

        using var cancel = new CancellationTokenSource();
        host.HasNoSignIn = false;
        pending = await ConnectionService.StartSignInAsync(ConnectionKind.Server, host.Url);
        var waiting = ConnectionService.CompleteSignInAsync(pending, cancel.Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        Assert.Empty(ConnectionService.List());
    }

    [Fact]
    public async Task Policies_stop_connections()
    {
        _data.AddCloud();
        var host = _data.AddServer();
        var connection = await TestData.ConnectAsync(host, FakeTapSale.Anna);
        AccessPolicy.UsePolicyReaderForTests(name => name is "DisableCloud" or "DisableServer");
        await Assert.ThrowsAsync<BusinessException>(() => ConnectionService.StartSignInAsync(ConnectionKind.MatCloud, null));
        await Assert.ThrowsAsync<BusinessException>(() => ConnectionService.StartSignInAsync(ConnectionKind.Server, host.Url));
        Assert.Equal(ConnectionState.Off, SyncService.StatusOf(connection).State);
        Assert.Empty(TransferService.Targets());
    }

    [Fact]
    public async Task Disconnecting_tells_what_would_be_lost()
    {
        var host = _data.AddServer();
        var connection = await TestData.ConnectAsync(host, FakeTapSale.Anna);
        TestData.NewEvent(connection);
        Assert.Equal((6, 0), ConnectionService.Unsent(connection.Id));
        await Assert.ThrowsAsync<BusinessException>(() => ConnectionService.DisconnectAsync(connection.Id));
        await ConnectionService.DisconnectAsync(connection.Id, loseUnsent: true);
        Assert.Empty(ConnectionService.List());
        Assert.Empty(ListService.List());
        Assert.Contains("POST device/logout", host.Requests);
    }

    [Fact]
    public async Task The_sign_in_of_matlauncher_is_taken_over_once()
    {
        Assert.Null(await ConnectionService.ConnectFromLauncherAsync());
        var cloud = _data.AddCloud();
        CloudHandoff.Write(CloudApps.TapSale, new DeviceHandoff(cloud.Url, cloud.LeaveHandoff(FakeTapSale.Anna), "anna@example.com", DateTimeOffset.UtcNow.AddHours(1)));
        cloud.IsOffline = true;
        Assert.Null(await ConnectionService.ConnectFromLauncherAsync());
        Assert.True(CloudHandoff.Exists(CloudApps.TapSale)); // the next start tries again

        cloud.IsOffline = false;
        var connection = await ConnectionService.ConnectFromLauncherAsync();
        Assert.Equal("Anna Berger", connection!.PersonName);
        Assert.False(CloudHandoff.Exists(CloudApps.TapSale));
        Assert.Null(await ConnectionService.ConnectFromLauncherAsync());
        Assert.Single(ConnectionService.List());
    }

    [Theory]
    [InlineData(ConnectionKind.Server)]
    [InlineData(ConnectionKind.MatCloud)]
    public async Task A_list_of_this_computer_moves_with_everything(ConnectionKind kind)
    {
        var here = ConnectionService.AddLocal("Kasse");
        var fest = TestData.NewEvent(here);
        ListService.SetImage(fest.Key, fest.Beer.Id, ListTests.Png);
        var start = DateTimeOffset.UtcNow.AddHours(-5);
        void At(int minutes) => AppClock.Pin(start.AddMinutes(minutes));

        At(0);
        var first = ShiftService.Open(fest.Key, "100").Shift;
        At(5);
        TestData.Sell(fest.Key, (fest.Beer, 2));
        At(10);
        ListService.SaveProduct(fest.Key, fest.Beer.Id, new ProductInput("Bier", "3,80", ProductKind.Product, fest.Drinks.Id, "#C98A1B", "beer"));
        var wrong = TestData.Sell(fest.Key, (ListService.Get(fest.Key).List.Products.Single(product => product.Name == "Bier"), 1));
        At(15);
        SaleService.Cancel(fest.Key, wrong.Id);
        At(20);
        ShiftService.Close(here.Id, first.Id, "107", "Nachmittag");
        At(30);
        ShiftService.Open(fest.Key, "50");
        At(35);
        TestData.Sell(fest.Key, (fest.Sausage, 1));
        At(36);
        ListService.SetProductArchived(fest.Key, fest.Sausage.Id, archived: true);
        AppClock.Pin(null);
        ListService.Open(fest.Key);
        var before = ReportService.Build(fest.Key);

        var host = kind == ConnectionKind.MatCloud ? _data.AddCloud() : _data.AddServer();
        var target = await TestData.ConnectAsync(host, FakeTapSale.Anna, kind);
        host.IsOffline = true;
        await Assert.ThrowsAsync<BusinessException>(() => TransferService.MoveAsync(fest.Key, target.Id));
        Assert.NotNull(ListService.Find(fest.Key)); // nothing moved

        host.IsOffline = false;
        var moved = await TransferService.MoveAsync(fest.Key, target.Id);
        Assert.Null(ListService.Find(fest.Key));
        Assert.Equal(moved.Key, ListService.Current!.Key);
        host.LosesAnswerOf = "POST sales"; // the network breaks in the middle
        await Assert.ThrowsAsync<ApiException>(() => TestData.Sync(target));
        await TestData.Sync(target);

        Assert.Equal((0, 0), (TestData.Pending(target), RefusedService.Count));
        var after = ReportService.Build(moved.Key);
        Assert.Equal((before.RevenueCents, before.SaleCount, before.CancellationCount), (after.RevenueCents, after.SaleCount, after.CancellationCount));
        Assert.Equal(before.ByShift.Select(shift => (shift.Name, shift.ExpectedCents, shift.DifferenceCents)), after.ByShift.Select(shift => (shift.Name, shift.ExpectedCents, shift.DifferenceCents)));
        Assert.All(host.SalesOf(moved.List.Id), sale => Assert.Equal(FakeTapSale.Anna.Id, sale.Seller.Id));
        Assert.Equal(5, host.VersionsOf(moved.List.Id).Count);
        Assert.False(ListService.Get(moved.Key).List.Products.Single(product => product.Name == "Wurst").IsActive);
        Assert.Equal(ListTests.Png, ListService.ImageOf(moved.Key, ListService.Get(moved.Key).List.Products.Single(product => product.Name == "Bier")));
        Assert.Equal("50", Money.Plain(ShiftService.Current(moved.Key)!.Shift.OpeningCents, "de").Split(',')[0]);
        await Assert.ThrowsAsync<BusinessException>(() => TransferService.MoveAsync(moved.Key, here.Id));
    }
}
