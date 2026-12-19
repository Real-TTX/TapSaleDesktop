using MatCloud.Contract;
using TapSale.Core.Business;
using TapSale.Core.Infrastructure;
using TapSale.Core.Models;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace TapSale.Tests;

/// <summary>
/// A test's own world: a temporary data folder per "computer", the token store in memory, no policies, and a network that only has the hosts the test adds
/// (<see cref="FakeNetwork"/>). The sync runs a round when the test says so (<see cref="Sync"/>). Tests never touch real data, the Keychain, the registry,
/// LaunchAgents or the internet.
/// </summary>
internal sealed class TestData : IDisposable
{
    public TestData()
    {
        Folder = Path.Combine(Path.GetTempPath(), "tapsale-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Folder);
        TokenStore.UseMemoryForTests(true);
        CloudHandoff.Folder = Path.Combine(Folder, "handoff"); // never the sign-in a real MatLauncher left
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        AppApiClient.HandlerForTests = () => Network;
        ConnectionService.PollIntervalForTests = TimeSpan.FromMilliseconds(5);
        SyncService.RunsInBackground = false;
        AppClock.Pin(null);
        UseComputer("kasse-1");
    }

    public string Folder { get; }

    public FakeNetwork Network { get; } = new();

    /// <summary>Another computer: its own store, settings and tokens; the hosts are the same.</summary>
    public void UseComputer(string name)
    {
        SyncService.StopAll();
        TapSaleStore.Close();
        AppPaths.UseDirectoryForTests(Path.Combine(Folder, "computers", name));
        AppInfo.UseMachineNameForTests(name.ToUpperInvariant());
        SettingsStore.Reset();
    }

    /// <summary>TapSale ended (or crashed) and starts again on the same computer: everything is read from the disk.</summary>
    public static void Restart()
    {
        SyncService.StopAll();
        TapSaleStore.Close();
        SettingsStore.Reset();
    }

    public FakeTapSale AddServer(string url = "https://kasse.example.com") => Network.Add(new FakeTapSale(url));

    public FakeTapSale AddCloud() => Network.Add(new FakeTapSale(Connection.DefaultCloudUrl, ConnectionKind.MatCloud));

    /// <summary>Signs a person in the way the window does: the code, the browser, the token.</summary>
    public static async Task<Connection> ConnectAsync(FakeTapSale host, FakeTapSale.Person person, ConnectionKind kind = ConnectionKind.Server)
    {
        var pending = await ConnectionService.StartSignInAsync(kind, host.Url);
        host.Allow(pending.UserCode, person);
        return await ConnectionService.CompleteSignInAsync(pending);
    }

    public static Task Sync(Connection connection) => SyncService.RoundAsync(connection.Id);

    /// <summary>A list with a category, two things to sell and a deposit: Bier 3,50, Wurst 4,00, Pfand 2,00, Pfand zurück 2,00.</summary>
    public static Event NewEvent(Connection connection, string name = "Sommerfest")
    {
        var key = ListService.Create(connection.Id, name).Key;
        var drinks = ListService.SaveCategory(key, null, new CategoryInput("Getränke", "#2463A8", "drink"));
        return new Event(key, drinks,
            ListService.SaveProduct(key, null, new ProductInput("Bier", "3,50", ProductKind.Product, drinks.Id, "#C98A1B", "beer")),
            ListService.SaveProduct(key, null, new ProductInput("Wurst", "4.00", ProductKind.Product, null, "#B4532A", "sausage")),
            ListService.SaveProduct(key, null, new ProductInput("Pfand", "2", ProductKind.DepositCharge, null, "#167D6D", "deposit")),
            ListService.SaveProduct(key, null, new ProductInput("Pfand zurück", "2", ProductKind.DepositReturn, null, "#167D6D", "deposit")));
    }

    /// <summary>Sells (the cash taken is exactly the total).</summary>
    public static Sale Sell(ListKey key, params (Product Product, int Quantity)[] lines)
    {
        var cart = new Cart();
        foreach (var (product, quantity) in lines)
        {
            Assert.True(cart.SetQuantity(product, quantity));
        }

        var draft = cart.Checkout(ListService.Get(key));
        return SaleService.Complete(draft, draft.IsPayout ? null : draft.TotalCents);
    }

    public static int Pending(Connection connection) => TapSaleStore.Read(store => store.PendingCount(connection.Id));

    public void Dispose()
    {
        SyncService.StopAll();
        TapSaleStore.BeforeCommitForTests = null;
        TapSaleStore.Close();
        AppApiClient.HandlerForTests = null;
        ConnectionService.PollIntervalForTests = null;
        SyncService.RunsInBackground = true;
        AccessPolicy.UsePolicyReaderForTests(null);
        TokenStore.UseMemoryForTests(false);
        CloudHandoff.Folder = CloudHandoff.DefaultFolder();
        SettingsStore.Reset();
        AppPaths.UseDirectoryForTests(null);
        AppInfo.UseMachineNameForTests(null);
        AppClock.Pin(null);
        try
        {
            Directory.Delete(Folder, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // a scanner holds a file: the temporary folder of the system is cleaned anyway
        }
    }
}

/// <summary>The list of a test with its products.</summary>
internal sealed record Event(ListKey Key, Category Drinks, Product Beer, Product Sausage, Product Deposit, Product DepositReturn);
