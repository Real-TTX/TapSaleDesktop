using TapSale.Core.Infrastructure;
using TapSale.Core.Models;

namespace TapSale.Core.Business;

/// <summary>The keys of the sample: the list the pictures are drawn of and the others.</summary>
public sealed record Sample(Connection Cloud, Connection Server, Connection Local, ListKey Fair, ListKey Club, ListKey Market);

/// <summary>
/// A till as it looks in the middle of an event: MatCloud with "Sommerfest 2026" (shared, three days of sales of two people, shifts, one of them open), a server
/// with "Vereinsheim" and a list on this computer. For the snapshots, the self test and the UI tests; written straight into the store of a temporary folder –
/// no host is asked, nothing is random, the moments are counted back from <see cref="AppClock"/>.
/// </summary>
public static class SampleData
{
    public static Sample Create()
    {
        var now = Moments.Clean(AppClock.UtcNow);
        var anna = new PersonName { Id = "p-anna", Name = "Anna Berger" };
        var ben = new PersonName { Id = "p-ben", Name = "Ben Koch" };
        string[] features = ["share", "images", "wait", "currency", "tax", "barcode", "receipt", "tse"];
        var cloud = new Connection
        {
            Id = Id(1), Kind = ConnectionKind.MatCloud, ServerUrl = Connection.DefaultCloudUrl, PersonId = anna.Id, PersonName = anna.Name, Email = "anna@example.com",
            Features = features, State = "s1", Reads = Connection.CurrentReads, CreatedAt = now.AddDays(-40), LastSync = now,
        };
        var server = new Connection
        {
            Id = Id(2), Kind = ConnectionKind.Server, ServerUrl = "https://kasse.example.com", PersonId = "17", PersonName = anna.Name, Email = "anna@example.com",
            Features = features, State = "s1", Reads = Connection.CurrentReads, CreatedAt = now.AddDays(-30), LastSync = now,
        };
        var local = new Connection { Id = Id(3), Kind = ConnectionKind.Local, PersonId = Connection.LocalPersonId, PersonName = "Anna", CreatedAt = now.AddDays(-20) };

        var fair = Fair(anna, now);
        var club = Club(new PersonName { Id = "4", Name = "Carla Vogt" }, now);
        var market = Market(local.Person, now);
        TapSaleStore.Write(store =>
        {
            foreach (var connection in new[] { cloud, server, local })
            {
                store.SaveConnection(connection);
            }

            store.SaveProtectedToken(cloud.Id, TokenStore.Save(cloud.Id.ToString("D"), "sample"));
            store.SaveProtectedToken(server.Id, TokenStore.Save(server.Id.ToString("D"), "sample"));
            store.SaveList(cloud.Id, fair);
            store.SaveList(server.Id, club);
            store.SaveList(local.Id, market);
            Sell(store, cloud.Id, fair, [anna, ben], now);
        });
        var key = new ListKey(cloud.Id, fair.Id);
        ListService.Open(key);
        return new Sample(cloud, server, local, key, new ListKey(server.Id, club.Id), new ListKey(local.Id, market.Id));
    }

    /// <summary>Who sells at a list with a security device (TSE), for the pictures: one for tests, so nobody takes the picture of a receipt for one.</summary>
    public static FiscalSeller Seller { get; } = new() { Name = "Musikverein Harmonie e. V.", Street = "Am Festplatz 1", PostalCode = "12345", City = "Musterstadt", TaxNumber = "12/345/67890", IsTest = true };

    /// <summary>A sale as the security device signed it; the signature is made up.</summary>
    public static Sale Signed(Sale sale)
    {
        const string till = "TAPSALE-7C41D0E2A95B";
        var (start, end) = (sale.SoldAt.AddSeconds(-34), sale.SoldAt);
        var signature = Convert.ToBase64String([.. Enumerable.Range(0, 96).Select(index => (byte)((index * 73) + 41))]);
        var key = Convert.ToBase64String([.. Enumerable.Range(0, 91).Select(index => (byte)((index * 151) + 7))]);
        var data = FiscalRules.ProcessData(FiscalRules.Sale, FiscalRules.Amounts(sale.Lines.Select(line => (line.TaxRate, line.TotalCents))), sale.TotalCents);
        return sale with
        {
            Fiscal = new FiscalStamp
            {
                Till = till, Number = 128, Device = "5f2d9c0b7a1e4836c0d4e1f7a2b98c3d6e5f40718293a4b5c6d7e8f90a1b2c3d", Transaction = 341, Counter = 702, Start = start, End = end, Signature = signature, IsTest = true,
                Code = FiscalRules.Code(till, data, 341, 702, start, end, "ecdsa-plain-SHA256", "unixTime", signature, key),
            },
        };
    }

    private static SaleList Fair(PersonName owner, DateTimeOffset now)
    {
        var drinks = Category(11, T("Getränke", "Drinks"), "#4C6FD1", "drink", 10);
        var food = Category(12, T("Essen", "Food"), "#D9682B", "food", 20);
        var sweets = Category(13, T("Süßes", "Sweets"), "#B04A8B", "dessert", 30);
        var deposit = Category(14, T("Pfand", "Deposit"), "#167D6D", "deposit", 40);
        return new SaleList
        {
            Id = Id(100),
            Name = T("Sommerfest 2026", "Summer fair 2026"),
            Owner = owner,
            MemberCount = 2,
            Revision = 1,
            UpdatedAt = now.AddDays(-2),
            ReceiptHeader = T("Musikverein Harmonie e. V.\nAm Festplatz 1, 12345 Musterstadt", "Harmony Music Club\n1 Fairground Lane, Sampleton"),
            ReceiptFooter = T("Danke für deinen Besuch!", "Thank you for coming!"),
            Categories = [drinks, food, sweets, deposit],
            Products =
            [
                Product(201, T("Cola 0,5 l", "Cola 0.5 l"), 300, drinks, "#BC3C3C", "drink", 10, tax: 1900, barcode: "4012345678901"),
                Product(202, T("Bier 0,5 l", "Beer 0.5 l"), 350, drinks, "#C98A1B", "beer", 20, tax: 1900),
                Product(203, T("Wasser 0,5 l", "Water 0.5 l"), 200, drinks, "#2F9BBF", "drink", 30, tax: 1900),
                Product(204, T("Kaffee", "Coffee"), 180, drinks, "#8A5A3C", "coffee", 40, tax: 1900),
                Product(205, T("Weinschorle", "Wine spritzer"), 400, drinks, "#7A5BC8", "wine", 50, tax: 1900),
                Product(206, T("Bratwurst im Brötchen", "Bratwurst in a roll"), 380, food, "#D9682B", "sausage", 60, tax: 700),
                Product(207, T("Pommes", "Fries"), 320, food, "#C98A1B", "food", 70, tax: 700),
                Product(208, T("Brezel", "Pretzel"), 150, food, "#8A5A3C", "snack", 80, tax: 700),
                Product(209, T("Kuchen", "Cake"), 220, sweets, "#B04A8B", "dessert", 90, tax: 700),
                Product(210, T("Eis, zwei Kugeln", "Ice cream, two scoops"), 260, sweets, "#4C6FD1", "icecream", 100, tax: 700),
                Product(211, T("Becherpfand", "Cup deposit"), 200, deposit, "#167D6D", "deposit", 110, ProductKind.DepositCharge, 1900),
                Product(212, T("Becher zurück", "Cup returned"), 200, deposit, "#6B7280", "deposit", 120, ProductKind.DepositReturn, 1900),
            ],
        };
    }

    private static SaleList Club(PersonName owner, DateTimeOffset now) => new()
    {
        Id = Id(101),
        Name = T("Vereinsheim", "Club house"),
        Owner = owner,
        Role = ListRole.Seller,
        Scope = SaleScope.Own,
        MemberCount = 6,
        CategoryDisplayMode = CategoryDisplayMode.Filter,
        Revision = 1,
        UpdatedAt = now.AddDays(-9),
        Products =
        [
            Product(301, T("Bier", "Beer"), 250, null, "#C98A1B", "beer", 10),
            Product(302, T("Limo", "Lemonade"), 200, null, "#2F9BBF", "drink", 20),
            Product(303, T("Kaffee", "Coffee"), 150, null, "#8A5A3C", "coffee", 30),
        ],
    };

    private static SaleList Market(PersonName owner, DateTimeOffset now) => new()
    {
        Id = Id(102),
        Name = T("Flohmarkt", "Flea market"),
        Owner = owner,
        UpdatedAt = now.AddDays(-12),
        Products = [Product(401, T("Los", "Lot"), 100, null, "#167D6D", "ticket", 10), Product(402, T("Standgebühr", "Stand fee"), 800, null, "#6B7280", "tag", 20)],
    };

    /// <summary>Three days of sales of two people: yesterday and the day before with closed shifts, today with an open one.</summary>
    private static void Sell(StoreSession store, Guid connection, SaleList list, PersonName[] people, DateTimeOffset now)
    {
        // what one customer buys: the place of the product in the list and how many
        (int Product, int Count)[][] orders =
        [
            [(1, 2), (5, 2), (10, 2)], [(0, 1), (6, 1), (10, 1)], [(3, 2), (8, 2)], [(1, 4), (10, 4)], [(5, 1), (7, 1)], [(11, 3)], [(2, 1), (9, 2)], [(4, 2), (6, 1), (10, 2)],
            [(0, 3), (5, 3), (10, 3)], [(8, 1), (3, 1)], [(1, 1), (11, 2)], [(6, 2), (0, 2), (10, 2)],
        ];
        long[] notes = [500, 1000, 2000, 5000];
        var number = 1000;
        long revision = 2;
        for (var day = 2; day >= 0; day--)
        {
            foreach (var (person, place) in people.Select((person, place) => (person, place)))
            {
                if (day == 0 && place == 1)
                {
                    continue; // today only Anna sells
                }

                var start = now.AddDays(-day).AddHours(-3).AddMinutes(-place * 12);
                var shift = new Shift { Id = Id(500 + day * 10 + place), ListId = list.Id, Seller = person, OpeningCents = 15000, OpenedAt = start, Revision = revision++ };
                long cash = 15000;
                var count = day == 0 ? 9 : 26 - place * 7;
                for (var index = 0; index < count; index++)
                {
                    var order = orders[(index * 5 + day * 3 + place) % orders.Length];
                    var lines = order.Select(item => Line(list.Products[item.Product], item.Count)).ToList();
                    var total = lines.Sum(line => line.TotalCents);
                    var tendered = total <= 0 ? (long?)null : index % 4 == 0 ? total : notes.FirstOrDefault(note => note >= total, (total + 4999) / 5000 * 5000);
                    var at = start.AddMinutes(4 + index * (day == 0 ? 19 : 6)).AddSeconds(index * 7 % 50);
                    cash += total;
                    store.SaveSale(connection, new Sale
                    {
                        Id = Id(number++), ListId = list.Id, ShiftId = shift.Id, Seller = person, Device = place == 0 ? AppInfo.MachineName : T("Bens Handy", "Ben’s phone"),
                        SoldAt = at, RecordedAt = at, TotalCents = total, TenderedCents = tendered, ChangeCents = tendered - total, Lines = lines, Revision = revision++,
                    });
                }

                if (day > 0)
                {
                    shift = shift with { ClosedAt = start.AddHours(3), CountedCents = cash + (day == 2 && place == 0 ? -150 : 0), Name = day == 2 ? T("Freitag", "Friday") : T("Samstag", "Saturday"), Revision = revision++ };
                }

                store.SaveShift(connection, shift);
            }
        }

        // the second sale of yesterday was a mistake
        var wrong = store.FindSale(connection, Id(1000 + 26 + 19 + 1))!;
        store.SaveSale(connection, SaleRules.Cancel(wrong, Id(number), people[0], AppInfo.MachineName, wrong.ShiftId, wrong.SoldAt.AddMinutes(3)) with { Revision = revision });
        store.SaveFeed(new ListKey(connection, list.Id), new FeedPosition(revision, list.Revision));
    }

    private static SaleLine Line(Product product, int quantity) => new()
    {
        ProductId = product.Id, VersionId = product.VersionId, Name = product.Name, Kind = product.Kind, PriceCents = product.PriceCents, TaxRate = product.TaxRate, Quantity = quantity,
        TotalCents = SaleRules.LineTotal(product.Kind, product.PriceCents, quantity),
    };

    private static Category Category(int number, string name, string color, string icon, int order) => new() { Id = Id(number), Name = name, Color = color, Icon = icon, SortOrder = order };

    private static Product Product(int number, string name, long price, Category? category, string color, string icon, int order, ProductKind kind = ProductKind.Product, int? tax = null, string? barcode = null) => new()
    {
        Id = Id(number), VersionId = Id(number + 5000), Name = name, PriceCents = price, Kind = kind, CategoryId = category?.Id, Color = color, Icon = icon, SortOrder = order, TaxRate = tax, Barcode = barcode,
    };

    /// <summary>Ids that look like real ones (the number of a receipt is their beginning) and are the same every time.</summary>
    private static Guid Id(int number)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(BitConverter.GetBytes(number));
        return new Guid(hash.AsSpan(0, 16));
    }
}
