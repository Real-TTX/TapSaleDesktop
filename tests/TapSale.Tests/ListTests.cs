using TapSale.Core.Business;
using TapSale.Core.Infrastructure;
using TapSale.Core.Models;

namespace TapSale.Tests;

/// <summary>Lists, categories, products and pictures on this computer, and the rules of the settings and policies.</summary>
public sealed class ListTests : IDisposable
{
    /// <summary>The signature of a PNG and a few bytes: what is checked is the content, not the name.</summary>
    internal static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];

    private readonly TestData _data = new();
    private readonly Connection _here = ConnectionService.AddLocal("Anna");

    public void Dispose() => _data.Dispose();

    [Fact]
    public void Prices_are_read_with_comma_and_point_and_nothing_is_guessed()
    {
        var key = ListService.Create(_here.Id, "Basar").Key;
        Product Save(string price) => ListService.SaveProduct(key, null, new ProductInput("Los", price, ProductKind.Product, null, "#167d6d", "ticket"));

        Assert.Equal(350, Save("3,50").PriceCents);
        Assert.Equal(350, Save("3.50").PriceCents); // never 350 € (REVIEW.md 6)
        Assert.Equal(300, Save("3").PriceCents);
        Assert.Equal("#167D6D", Save("0").Color);
        foreach (var bad in new[] { "", "abc", "1.234", "-1", "3,505" })
        {
            Assert.Equal(nameof(Product.PriceCents), Assert.Throws<BusinessException>(() => Save(bad)).Field);
        }
    }

    [Fact]
    public void Another_name_price_or_kind_is_a_new_version_and_nothing_else()
    {
        var fest = TestData.NewEvent(_here);
        Product Change(string name, string price, string color, bool active = true) =>
            ListService.SaveProduct(fest.Key, fest.Beer.Id, new ProductInput(name, price, ProductKind.Product, null, color, "wine", active));

        Assert.Equal(fest.Beer.VersionId, Change("Bier", "3.5", "#000000", active: false).VersionId);
        var dearer = Change("Bier", "3,80", "#000000");
        Assert.NotEqual(fest.Beer.VersionId, dearer.VersionId);
        Assert.NotEqual(dearer.VersionId, Change("Helles", "3,80", "#000000").VersionId);
        Assert.Equal(3, TapSaleStore.Read(store => store.Versions(fest.Key)).Count(version => version.ProductId == fest.Beer.Id));
    }

    [Fact]
    public void Categories_go_and_their_products_stay()
    {
        var fest = TestData.NewEvent(_here);
        ListService.DeleteCategory(fest.Key, fest.Drinks.Id);
        var list = ListService.Get(fest.Key).List;
        Assert.Empty(list.Categories);
        Assert.Null(list.Products.Single(product => product.Id == fest.Beer.Id).CategoryId);
        Assert.Throws<BusinessException>(() => ListService.SaveProduct(fest.Key, null, new ProductInput("X", "1", ProductKind.Product, fest.Drinks.Id, "#167D6D", "tag")));
    }

    [Fact]
    public void The_order_is_kept_and_new_products_come_last()
    {
        var fest = TestData.NewEvent(_here);
        ListService.Reorder(fest.Key, null, [fest.DepositReturn.Id, fest.Beer.Id]);
        ListService.SaveProduct(fest.Key, null, new ProductInput("Aperol", "6", ProductKind.Product, null, "#167D6D", "wine"));
        TestData.Restart();
        Assert.Equal(["Pfand zurück", "Bier", "Wurst", "Pfand", "Aperol"], ListService.ProductsOf(ListService.Get(fest.Key).List).Select(product => product.Name));
    }

    [Fact]
    public void A_product_that_was_sold_can_only_be_archived()
    {
        var fest = TestData.NewEvent(_here);
        TestData.Sell(fest.Key, (fest.Beer, 1));
        Assert.Throws<BusinessException>(() => ListService.DeleteProduct(fest.Key, fest.Beer.Id));
        ListService.DeleteProduct(fest.Key, fest.Sausage.Id);
        ListService.SetProductArchived(fest.Key, fest.Beer.Id, archived: true);
        Assert.DoesNotContain(ListService.ProductsOf(ListService.Get(fest.Key).List), product => product.Name is "Bier" or "Wurst");
    }

    [Fact]
    public void A_list_with_sales_is_deleted_only_with_its_name()
    {
        var fest = TestData.NewEvent(_here);
        TestData.Sell(fest.Key, (fest.Beer, 1));
        Assert.Equal("ConfirmedName", Assert.Throws<BusinessException>(() => ListService.Delete(fest.Key)).Field);
        Assert.Throws<BusinessException>(() => ListService.Delete(fest.Key, "Winterfest"));
        ListService.Delete(fest.Key, " sommerfest ");
        Assert.Null(ListService.Find(fest.Key));
        Assert.Empty(SaleService.History(fest.Key, new SaleFilter()));

        ListService.Delete(ListService.Create(_here.Id, "Leer").Key);
        Assert.Empty(ListService.List());
    }

    [Fact]
    public void A_copy_has_everything_but_the_sales()
    {
        var fest = TestData.NewEvent(_here);
        ListService.SetImage(fest.Key, fest.Beer.Id, Png);
        TestData.Sell(fest.Key, (fest.Beer, 1));

        var copy = ListService.Duplicate(fest.Key, "Sommerfest 2027");
        Assert.NotEqual(fest.Key.ListId, copy.List.Id);
        Assert.Equal(4, copy.List.Products.Count);
        var beer = copy.List.Products.Single(product => product.Name == "Bier");
        Assert.NotEqual(fest.Beer.Id, beer.Id);
        Assert.NotEqual(fest.Beer.VersionId, beer.VersionId);
        Assert.Equal("Getränke", copy.List.Categories.Single(category => category.Id == beer.CategoryId).Name);
        Assert.Equal(Png, ListService.ImageOf(copy.Key, beer));
        Assert.Empty(SaleService.History(copy.Key, new SaleFilter()));
    }

    [Fact]
    public void Pictures_are_taken_by_their_content_and_old_ones_go()
    {
        var fest = TestData.NewEvent(_here);
        Assert.Throws<BusinessException>(() => ListService.SetImage(fest.Key, fest.Beer.Id, "not a picture"u8.ToArray()));
        Assert.Throws<BusinessException>(() => ListService.SetImage(fest.Key, fest.Beer.Id, [.. Png, .. new byte[Limits.ImageBytes]]));
        ListService.SetImage(fest.Key, fest.Beer.Id, Png);
        ListService.SetImage(fest.Key, fest.Beer.Id, [.. Png, 9]);
        Assert.Single(TapSaleStore.Read(store => store.ImageIds(_here.Id)));
        ListService.RemoveImage(fest.Key, fest.Beer.Id);
        Assert.Empty(TapSaleStore.Read(store => store.ImageIds(_here.Id)));
        Assert.Null(ListService.Get(fest.Key).List.Products.Single(product => product.Id == fest.Beer.Id).ImageId);
    }

    [Fact]
    public void An_archived_list_does_not_sell()
    {
        var fest = TestData.NewEvent(_here);
        ListService.SetArchived(fest.Key, archived: true);
        Assert.Throws<BusinessException>(() => TestData.Sell(fest.Key, (fest.Beer, 1)));
        Assert.Throws<BusinessException>(() => ShiftService.Open(fest.Key, "0"));
        Assert.Empty(ListService.List(withArchived: false));
        ListService.SetArchived(fest.Key, archived: false);
        TestData.Sell(fest.Key, (fest.Beer, 1));
    }

    [Fact]
    public void The_open_list_is_remembered_and_gone_ones_are_not_open()
    {
        var first = TestData.NewEvent(_here, "A-Fest");
        var second = TestData.NewEvent(_here, "B-Fest");
        Assert.Equal("A-Fest", ListService.Current!.Name);
        ListService.Open(second.Key);
        TestData.Restart();
        Assert.Equal("B-Fest", ListService.Current!.Name);
        ListService.Delete(second.Key);
        Assert.Equal(first.Key, ListService.Current!.Key);
    }

    [Fact]
    public void Sharing_needs_a_place_with_other_people()
    {
        var fest = TestData.NewEvent(_here);
        var entry = ListService.Get(fest.Key);
        Assert.False(entry.CanShare || entry.CanSeeMembers || entry.CanLeave);
        Assert.ThrowsAny<BusinessException>(() => MemberService.AddAsync(fest.Key, "ben@example.com", ListRole.Seller).GetAwaiter().GetResult());
    }

    [Fact]
    public void Policies_are_obeyed_by_the_business_layer()
    {
        var fest = TestData.NewEvent(_here);
        var policies = new HashSet<string> { "DisableDelete" };
        AccessPolicy.UsePolicyReaderForTests(policies.Contains);
        Assert.Throws<BusinessException>(() => ListService.Delete(fest.Key));
        Assert.Throws<BusinessException>(() => ListService.DeleteProduct(fest.Key, fest.Beer.Id));
        Assert.Throws<BusinessException>(() => ListService.DeleteCategory(fest.Key, fest.Drinks.Id));
        ListService.SetArchived(fest.Key, archived: true);
        ListService.SetArchived(fest.Key, archived: false);

        policies.Clear();
        policies.Add("LockConfiguration");
        Assert.Throws<BusinessException>(() => SettingsService.Update(settings => settings with { ConfirmReset = false }));
        SettingsService.Remember(settings => settings with { WindowWidth = 1000 });
        TestData.Sell(fest.Key, (fest.Beer, 1)); // selling goes on
        Assert.ThrowsAny<BusinessException>(() => ConnectionService.DisconnectAsync(_here.Id).GetAwaiter().GetResult());
    }

    [Fact]
    public void Settings_are_checked_and_reset_keeps_what_the_app_remembers()
    {
        SettingsService.Update(settings => settings with { DeviceName = "  Kasse am Eingang ", ConfirmReset = false, Theme = ThemeChoice.Dark });
        SettingsService.Remember(settings => settings with { WindowWidth = 1111 });
        Assert.Equal("Kasse am Eingang", SettingsService.DeviceName);
        Assert.Throws<BusinessException>(() => SettingsService.Update(settings => settings with { DeviceName = new string('x', 61) }));
        Assert.Throws<BusinessException>(() => SettingsService.Update(settings => settings with { Language = "fr" }));

        SettingsService.Reset();
        Assert.Equal(("KASSE-1", true, ThemeChoice.System, 1111.0), (SettingsService.DeviceName, SettingsService.Get().ConfirmReset, SettingsService.Get().Theme, SettingsService.Get().WindowWidth));
    }

    [Fact]
    public void This_computer_is_one_connection_and_goes_only_empty()
    {
        Assert.Equal(_here.Id, ConnectionService.AddLocal().Id);
        var fest = TestData.NewEvent(_here);
        Assert.ThrowsAny<BusinessException>(() => ConnectionService.DisconnectAsync(_here.Id).GetAwaiter().GetResult());
        ConnectionService.RenamePerson(_here.Id, "Bar");
        Assert.Equal("Bar", TestData.Sell(fest.Key, (fest.Beer, 1)).Seller.Name);
        Assert.Equal("Bar", ListService.Get(fest.Key).List.Owner.Name);
        Assert.Throws<BusinessException>(() => ConnectionService.RenamePerson(_here.Id, " "));
    }
}
