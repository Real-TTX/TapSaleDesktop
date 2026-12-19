using System.Text.Json;
using TapSale.Core.Infrastructure;
using TapSale.Core.Models;

namespace TapSale.Core.Business;

/// <summary>What a person writes about a category.</summary>
public sealed record CategoryInput(string Name, string Color, string Icon, bool IsActive = true);

/// <summary>What stands at the head and the foot of the receipts of a list, as typed; an empty text is none.</summary>
public sealed record ReceiptTexts(string? Header, string? Footer);

/// <summary>
/// What a person writes about a product; the price and the tax rate as typed ("3,50" and "3.50" are the same). <see cref="Tax"/> and <see cref="Barcode"/>: null stays as it is, an
/// empty text is none. Nobody gets a rate they did not type (<see cref="TaxRates"/>).
/// </summary>
public sealed record ProductInput(string Name, string Price, ProductKind Kind, Guid? CategoryId, string Color, string Icon, bool IsActive = true, string? Tax = null, string? Barcode = null);

/// <summary>
/// The sale lists of every connection with their categories and products. A change is kept here together with its call in the outbox, in one transaction,
/// so it works without a network; the call goes out when the host is there. What a role may not do is refused here (<see cref="AccessPolicy.EnsureMay"/>).
/// </summary>
public static class ListService
{
    /// <summary>A picture that is larger is not taken (the windows make it smaller first).</summary>
    public static long MaxImageBytes(ListKey key) => Get(key).Connection.ImageBytes;

    // ---- Reading ---------------------------------------------------------------------------------------------------

    /// <summary>The lists of all connections by name; archived ones only when asked for.</summary>
    public static IReadOnlyList<ListEntry> List(bool withArchived = true) => TapSaleStore.Read(store => store.Connections()
        .SelectMany(connection => store.Lists(connection.Id).Select(list => new ListEntry(connection, list)))
        .Where(entry => withArchived || entry.List.IsActive)
        .OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(entry => entry.Connection.CreatedAt)
        .ToList());

    public static ListEntry? Find(ListKey key) => TapSaleStore.Read(store => Find(store, key));

    public static ListEntry Get(ListKey key) => Find(key) ?? throw Unknown();

    /// <summary>The categories in their order (the archived ones last, when asked for).</summary>
    public static IReadOnlyList<Category> CategoriesOf(SaleList list, bool withArchived = false) =>
        [.. list.Categories.Where(category => withArchived || category.IsActive).OrderBy(category => !category.IsActive).ThenBy(category => category.SortOrder).ThenBy(category => category.Name, StringComparer.CurrentCultureIgnoreCase)];

    /// <summary>The products in their order (the archived ones last, when asked for).</summary>
    public static IReadOnlyList<Product> ProductsOf(SaleList list, bool withArchived = false) =>
        [.. list.Products.Where(product => withArchived || product.IsActive).OrderBy(product => !product.IsActive).ThenBy(product => product.SortOrder).ThenBy(product => product.Name, StringComparer.CurrentCultureIgnoreCase)];

    /// <summary>The picture of a product, when it is here already.</summary>
    public static byte[]? ImageOf(ListKey key, Product product) => product.ImageId is { } id ? TapSaleStore.Read(store => store.Image(key.ConnectionId, id)) : null;

    // ---- The open list ---------------------------------------------------------------------------------------------

    /// <summary>The list the till sells from: the one opened last, else the first that is not archived.</summary>
    public static ListEntry? Current
    {
        get
        {
            var settings = SettingsService.Get();
            var key = new ListKey(settings.CurrentConnection, settings.CurrentList);
            return TapSaleStore.Read(store => key.ListId == Guid.Empty ? null : Find(store, key)) ?? List(withArchived: false).FirstOrDefault();
        }
    }

    public static void Open(ListKey key)
    {
        var entry = Get(key);
        SettingsService.Remember(settings => settings with { CurrentConnection = entry.Connection.Id, CurrentList = entry.List.Id });
        DataEvents.Raise(DataChange.Lists);
    }

    // ---- Lists -----------------------------------------------------------------------------------------------------

    /// <param name="currency">ISO 4217; null: the euro.</param>
    public static ListEntry Create(Guid connectionId, string name, CategoryDisplayMode mode = CategoryDisplayMode.Filter, string? currency = null, ReceiptTexts? receipt = null)
    {
        var clean = CleanName(name, Limits.ListName, nameof(SaleList.Name));
        var entry = Change(store =>
        {
            var connection = store.FindConnection(connectionId) ?? throw new BusinessException(T("Diese Verbindung gibt es nicht mehr.", "This connection no longer exists."));
            AccessPolicy.EnsureConnectionAllowed(connection.Kind);
            var list = new SaleList
            {
                Id = Guid.NewGuid(),
                Name = clean,
                Currency = CheckCurrency(currency ?? Currencies.Default, connection),
                ReceiptHeader = Paper(receipt?.Header, nameof(SaleList.ReceiptHeader), connection),
                ReceiptFooter = Paper(receipt?.Footer, nameof(SaleList.ReceiptFooter), connection),
                CategoryDisplayMode = mode,
                Owner = connection.Person,
                UpdatedAt = Moments.Clean(AppClock.UtcNow),
            };
            store.SaveList(connectionId, list);
            Enqueue(store, connection, OutboxKind.ListPut, list.Id, list.Id, InputOf(list));
            return new ListEntry(connection, list);
        });
        SyncService.Kick(connectionId);
        return entry;
    }

    /// <summary>
    /// The name, how the till shows the categories, whether the list is archived, its currency (null: it stays; <see cref="CurrenciesOf"/>) and the texts of its receipts (null:
    /// they stay).
    /// </summary>
    public static ListEntry Update(ListKey key, string name, CategoryDisplayMode mode, bool isActive, string? currency = null, ReceiptTexts? receipt = null)
    {
        var clean = CleanName(name, Limits.ListName, nameof(SaleList.Name));
        return Edit(key, (store, entry) =>
        {
            if (entry.List.IsActive && !isActive && store.OpenShift(key, entry.Connection.PersonId) is not null)
            {
                throw new BusinessException(T("Du hast hier noch eine Schicht offen. Schließe sie zuerst.", "You still have an open shift here. Close it first."));
            }

            if (currency is not null && currency != entry.List.Currency && !CurrenciesOf(store, entry).Any(allowed => allowed.Code == CheckCurrency(currency, entry.Connection)))
            {
                throw new BusinessException(T("Die Währung bleibt: An dieser Liste wurde schon verkauft oder gezählt, oder ihre Preise bräuchten andere Nachkommastellen.",
                    "The currency stays: something was sold or counted at this list, or its prices would need other decimals."), nameof(SaleList.Currency));
            }

            var before = entry.List;
            var list = before with { Name = clean, Currency = currency ?? before.Currency, CategoryDisplayMode = mode, IsActive = isActive };
            if (receipt is not null)
            {
                list.ReceiptHeader = Paper(receipt.Header, nameof(SaleList.ReceiptHeader), entry.Connection);
                list.ReceiptFooter = Paper(receipt.Footer, nameof(SaleList.ReceiptFooter), entry.Connection);
            }

            // what did not change is left out: another name must not bring back a currency or a text that somebody else changed meanwhile
            Enqueue(store, entry.Connection, OutboxKind.ListPut, list.Id, list.Id, InputOf(list) with
            {
                Currency = list.Currency == before.Currency ? null : list.Currency,
                ReceiptHeader = list.ReceiptHeader == before.ReceiptHeader ? null : list.ReceiptHeader ?? "",
                ReceiptFooter = list.ReceiptFooter == before.ReceiptFooter ? null : list.ReceiptFooter ?? "",
            });
            return list;
        });
    }

    /// <summary>The currencies a list can have now, by their code; only its own once something was sold or counted, or when its host knows none but the euro.</summary>
    public static IReadOnlyList<Currency> CurrenciesOf(ListKey key) => TapSaleStore.Read(store => Find(store, key) is { } entry ? CurrenciesOf(store, entry) : []);

    private static List<Currency> CurrenciesOf(StoreSession store, ListEntry entry)
    {
        var sold = store.HasSales(entry.Key) || store.Shifts(entry.Key).Count > 0 || store.Refused().Any(refused => refused.IsSale && refused.ConnectionId == entry.Connection.Id && refused.ListId == entry.List.Id);
        var own = entry.Currency;
        return entry.Connection.CanCurrency && !entry.IsFiscal
            ? [.. Currencies.All.Where(other => Currencies.CanChange(own, other, sold, entry.List.Products.Count > 0)).UnionBy([own], other => other.Code)]
            : [own];
    }

    /// <summary>The currency a new list begins with: that of the list that is open, else that of the region of this computer.</summary>
    public static Currency CurrencyForNew() => Current?.Currency
        ?? (System.Globalization.CultureInfo.CurrentCulture is { IsNeutralCulture: false, Name: { Length: > 0 } name } ? Currencies.OfRegion(new System.Globalization.RegionInfo(name).TwoLetterISORegionName) : null)
        ?? Currencies.Of(null);

    /// <summary>What a list uses that a host with these features would forget without a word; null: it can live there.</summary>
    internal static string? Missing(SaleList list, IEnumerable<ProductVersion> versions, IReadOnlyCollection<string> features) =>
        list.Currency != Currencies.Default && !features.Contains("currency") ? T("andere Währungen als den Euro", "currencies other than the euro")
        : !features.Contains("tax") && (list.Products.Exists(product => product.TaxRate is not null) || versions.Any(version => version.TaxRate is not null)) ? T("Steuersätze", "tax rates")
        : !features.Contains("barcode") && list.Products.Exists(product => product.Barcode is not null) ? T("Barcodes", "barcodes")
        : !features.Contains("receipt") && (list.ReceiptHeader ?? list.ReceiptFooter) is not null ? T("Texte für Belege", "texts for receipts")
        : null;

    internal static BusinessException NeedsUpdate(Connection connection, string missing) => connection.IsOutdated ? new(WhyLocked(connection)) :
        new(F("{0} kennt noch keine {1}. Dafür braucht der Server ein Update.", "{0} does not know {1} yet. The server needs an update for this.", ConnectionService.NameOf(connection), missing));

    /// <summary>The head or foot of a receipt as it is kept: its lines, or null when there is none.</summary>
    private static string? Paper(string? text, string field, Connection connection)
    {
        var lines = Limits.Lines(text);
        if (lines.Count == 0)
        {
            return null;
        }

        var paper = string.Join('\n', lines);
        if (lines.Count > Limits.ReceiptLines || paper.Length > Limits.ReceiptText)
        {
            throw new BusinessException(F("Höchstens {0} Zeilen und {1} Zeichen.", "At most {0} lines and {1} characters.", Limits.ReceiptLines, Limits.ReceiptText), field);
        }

        return connection.CanReceipt ? paper : throw new BusinessException(NeedsUpdate(connection, T("Texte für Belege", "texts for receipts")).Message, field);
    }

    internal static BusinessException NoCurrencies(Connection connection) => new(F("{0} kennt nur Listen in Euro. Dafür braucht der Server ein Update.", "{0} only knows lists in euros. The server needs an update for this.",
        ConnectionService.NameOf(connection)), nameof(SaleList.Currency));

    private static string CheckCurrency(string code, Connection connection)
    {
        if (Currencies.Find(code) is null)
        {
            throw new BusinessException(T("Diese Währung gibt es nicht.", "This currency does not exist."), nameof(SaleList.Currency));
        }

        return code == Currencies.Default || connection.CanCurrency ? code : throw NoCurrencies(connection);
    }

    public static ListEntry SetArchived(ListKey key, bool archived)
    {
        var list = Get(key).List;
        return Update(key, list.Name, list.CategoryDisplayMode, !archived);
    }

    /// <summary>True when something was sold here: then deleting asks for the name of the list.</summary>
    public static bool HasSales(ListKey key) => TapSaleStore.Read(store => store.HasSales(key));

    /// <summary>
    /// Deletes a list with everything in it. With sales it wants the name of the list typed (<paramref name="confirmedName"/>), because the sales go too; a list
    /// with sales that the host does not have yet is not deleted.
    /// </summary>
    public static void Delete(ListKey key, string? confirmedName = null)
    {
        Change(store =>
        {
            var entry = Find(store, key) ?? throw Unknown();
            AccessPolicy.EnsureMay(entry, AccessPolicy.ListAction.Delete);
            var hasSales = store.HasSales(key);
            if (hasSales && !string.Equals(Limits.CleanName(confirmedName), entry.Name, StringComparison.CurrentCultureIgnoreCase))
            {
                throw new BusinessException(F("In „{0}“ wurde verkauft. Gib zum Löschen den Namen der Liste ein.", "Something was sold in “{0}”. Type the name of the list to delete it.", entry.Name), "ConfirmedName");
            }

            var waiting = store.OutboxOf(key);
            if (waiting.Any(call => call.Kind is OutboxKind.Sale or OutboxKind.Cancel))
            {
                throw new BusinessException(T("Verkäufe dieser Liste sind noch nicht übertragen. Warte, bis sie beim Server sind.", "Sales of this list are not transferred yet. Wait until the server has them."));
            }

            store.RemoveList(key);
            RemoveUnusedImages(store, key.ConnectionId);
            if (!entry.Connection.IsLocal)
            {
                foreach (var call in waiting)
                {
                    store.RemoveOutbox(call.Sequence);
                }

                // a list the host never had needs no call: it answers 404 and that is fine
                store.Enqueue(key.ConnectionId, OutboxKind.ListDelete, key.ListId, key.ListId, JsonSerializer.Serialize(hasSales, PlainJson));
            }

            return true;
        });
        SyncService.Kick(key.ConnectionId);
    }

    /// <summary>A copy of the list with its categories, products and pictures, without its sales; the person owns it.</summary>
    public static ListEntry Duplicate(ListKey key, string name, Guid? targetConnection = null)
    {
        var clean = CleanName(name, Limits.ListName, nameof(SaleList.Name));
        var target = targetConnection ?? key.ConnectionId;
        var copy = Change(store =>
        {
            var source = Find(store, key) ?? throw Unknown();
            var connection = store.FindConnection(target) ?? throw Unknown();
            AccessPolicy.EnsureConnectionAllowed(connection.Kind);
            var categories = source.List.Categories.ToDictionary(category => category.Id, _ => Guid.NewGuid());
            if (!connection.IsLocal && Missing(source.List, [], connection.Features) is { } missing)
            {
                throw NeedsUpdate(connection, missing);
            }

            var list = new SaleList
            {
                Id = Guid.NewGuid(),
                Name = clean,
                Currency = source.List.Currency,
                ReceiptHeader = source.List.ReceiptHeader,
                ReceiptFooter = source.List.ReceiptFooter,
                CategoryDisplayMode = source.List.CategoryDisplayMode,
                Owner = connection.Person,
                UpdatedAt = Moments.Clean(AppClock.UtcNow),
                Categories = [.. source.List.Categories.Select(category => category with { Id = categories[category.Id] })],
            };
            Enqueue(store, connection, OutboxKind.ListPut, list.Id, list.Id, InputOf(list));
            foreach (var category in CategoriesOf(list, withArchived: true))
            {
                Enqueue(store, connection, OutboxKind.CategoryPut, list.Id, category.Id, category);
            }

            foreach (var product in ProductsOf(source.List, withArchived: true))
            {
                var duplicate = product with
                {
                    Id = Guid.NewGuid(),
                    VersionId = Guid.NewGuid(),
                    CategoryId = product.CategoryId is { } category && categories.TryGetValue(category, out var id) ? id : null,
                    ImageId = null,
                };
                var bytes = product.ImageId is { } image ? store.Image(key.ConnectionId, image) : null;
                EnqueueProduct(store, connection, list.Id, duplicate);
                list.Products.Add(bytes is null ? duplicate : KeepImage(store, connection, list.Id, duplicate, bytes));
            }

            store.SaveList(connection.Id, list);
            return new ListEntry(connection, list);
        });
        SyncService.Kick(target);
        return copy;
    }

    // ---- Categories ------------------------------------------------------------------------------------------------

    /// <summary>Makes a category (<paramref name="id"/> null) or changes one.</summary>
    public static Category SaveCategory(ListKey key, Guid? id, CategoryInput input)
    {
        Category? saved = null;
        Edit(key, (store, entry) =>
        {
            var list = entry.List;
            var existing = id is { } known ? list.Categories.FirstOrDefault(category => category.Id == known) ?? throw Gone() : null;
            saved = (existing ?? new Category { Id = Guid.NewGuid(), SortOrder = NextOrder(list.Categories.Select(category => category.SortOrder)) }) with
            {
                Name = CleanName(input.Name, Limits.CategoryName, nameof(Category.Name)),
                Color = CheckColor(input.Color),
                Icon = CheckIcon(input.Icon),
                IsActive = input.IsActive,
            };
            Enqueue(store, entry.Connection, OutboxKind.CategoryPut, list.Id, saved.Id, saved);
            return list with { Categories = [.. list.Categories.Where(category => category.Id != saved.Id), saved] };
        });
        return saved!;
    }

    /// <summary>Deletes a category; its products keep living without one.</summary>
    public static void DeleteCategory(ListKey key, Guid id) => Edit(key, (store, entry) =>
    {
        AccessPolicy.EnsureDeleteAllowed();
        var list = entry.List;
        if (list.Categories.All(category => category.Id != id))
        {
            throw Gone();
        }

        Enqueue(store, entry.Connection, OutboxKind.CategoryDelete, list.Id, id, id);
        return list with
        {
            Categories = [.. list.Categories.Where(category => category.Id != id)],
            Products = [.. list.Products.Select(product => product.CategoryId == id ? product with { CategoryId = null } : product)],
        };
    });

    // ---- Products --------------------------------------------------------------------------------------------------

    /// <summary>The tax rate the form of a new product begins with: that of the product made last at this list, else none.</summary>
    public static int? RateForNew(ListKey key) => Find(key) is { } entry && entry.Connection.CanTax ? ProductsOf(entry.List, withArchived: true).MaxBy(product => product.SortOrder)?.TaxRate : null;

    /// <summary>
    /// Makes a product (<paramref name="id"/> null) or changes one. Another name, price, kind or tax rate is a new version; everything else keeps it, so what was sold
    /// stays as it was sold.
    /// </summary>
    public static Product SaveProduct(ListKey key, Guid? id, ProductInput input)
    {
        Product? saved = null;
        Edit(key, (store, entry) =>
        {
            var list = entry.List;
            var name = CleanName(input.Name, Limits.ProductName, nameof(Product.Name));
            if (!Money.TryParse(input.Price, entry.Currency, Limits.MaxPriceCents, out var price))
            {
                throw new BusinessException(string.IsNullOrWhiteSpace(input.Price)
                    ? T("Bitte einen Preis angeben.", "Please enter a price.")
                    : F("Das ist kein Preis. So geht es: {0}", "That is not a price. Like this: {0}", Money.Plain(entry.Currency.Digits == 3 ? 3500 : 350, entry.Currency, CoreLanguage.Code)), nameof(Product.PriceCents));
            }

            var before = id is { } known ? list.Products.FirstOrDefault(product => product.Id == known) ?? throw Gone() : null;
            var rate = before?.TaxRate;
            if (input.Tax is not null && !TaxRates.TryParse(input.Tax, out rate))
            {
                throw new BusinessException(F("Bitte Prozent angeben, zum Beispiel 19 oder {0}.", "Please enter percent, like 19 or {0}.", TaxRates.Plain(810, CoreLanguage.Code)), nameof(Product.TaxRate));
            }

            if (rate is not null && rate != before?.TaxRate && !entry.Connection.CanTax)
            {
                throw new BusinessException(NeedsUpdate(entry.Connection, T("Steuersätze", "tax rates")).Message, nameof(Product.TaxRate));
            }

            if (list.Fiscal is { } seller && input.IsActive)
            {
                // what the security device signs knows the rates of Germany, and a receipt says why there is none
                if (!FiscalRules.IsAllowed(rate))
                {
                    throw new BusinessException(T("Mit TSE nur 19 %, 7 % oder kein Satz.", "With the TSE only 19%, 7% or no rate."), nameof(Product.TaxRate));
                }

                if (rate is null && seller.ExemptNote is not { Length: > 0 })
                {
                    throw new BusinessException(T("Bitte den Steuersatz angeben. Ohne Satz muss der Eigentümer unter „TSE und Finanzamt“ sagen, warum.", "Please enter the tax rate. Without one, the owner has to say why under “TSE and tax office”."), nameof(Product.TaxRate));
                }
            }

            var code = input.Barcode is null ? before?.Barcode : Barcodes.Clean(input.Barcode) is { Length: > 0 } typed ? typed : null;
            CheckBarcode(entry, code, before, input.IsActive);

            if (!Enum.IsDefined(input.Kind))
            {
                throw new BusinessException(T("Diese Art gibt es nicht.", "This kind does not exist."), nameof(Product.Kind));
            }

            if (input.CategoryId is { } category && list.Categories.All(existing => existing.Id != category))
            {
                throw new BusinessException(T("Diese Kategorie gibt es nicht mehr.", "This category no longer exists."), nameof(Product.CategoryId));
            }

            saved = (before ?? new Product { Id = Guid.NewGuid(), SortOrder = NextOrder(list.Products.Select(product => product.SortOrder)) }) with
            {
                VersionId = before is not null && before.Version().IsSameAs(name, price, input.Kind, rate) ? before.VersionId : Guid.NewGuid(),
                Name = name,
                PriceCents = price,
                Kind = input.Kind,
                TaxRate = rate,
                Barcode = code,
                CategoryId = input.CategoryId,
                Color = CheckColor(input.Color),
                Icon = CheckIcon(input.Icon),
                IsActive = input.IsActive,
            };
            EnqueueProduct(store, entry.Connection, list.Id, saved);
            return list with { Products = [.. list.Products.Where(product => product.Id != saved.Id), saved] };
        });
        return saved!;
    }

    private static void CheckBarcode(ListEntry entry, string? code, Product? before, bool isActive)
    {
        if (code is null || (code == before?.Barcode && isActive == before.IsActive))
        {
            return;
        }

        var problem = !Barcodes.IsValid(code) ? F("Ein Barcode hat höchstens {0} Buchstaben, Ziffern oder Zeichen, ohne Umlaute.", "A barcode has at most {0} letters, digits or signs, without umlauts.", Barcodes.MaxLength)
            : !entry.Connection.CanBarcode ? NeedsUpdate(entry.Connection, T("Barcodes", "barcodes")).Message
            : isActive && Barcodes.Other(entry.List.Products, code, before?.Id ?? Guid.Empty) is { } other ? F("Diesen Barcode hat schon „{0}“.", "“{0}” already has this barcode.", other.Name)
            : null;
        if (problem is not null)
        {
            throw new BusinessException(problem, nameof(Product.Barcode));
        }
    }

    public static Product SetProductArchived(ListKey key, Guid id, bool archived)
    {
        var entry = Get(key);
        var product = entry.List.Products.FirstOrDefault(existing => existing.Id == id) ?? throw Gone();
        return SaveProduct(key, id, new ProductInput(product.Name, Money.Plain(product.PriceCents, entry.Currency, "de"), product.Kind, product.CategoryId, product.Color, product.Icon, !archived));
    }

    /// <summary>True when the product is in a sale we know: then it can only be archived.</summary>
    public static bool WasSold(ListKey key, Guid productId) => TapSaleStore.Read(store => WasSold(store, key, productId));

    /// <summary>Deletes a product that was never sold; one that was sold is archived instead (the host would refuse it too).</summary>
    public static void DeleteProduct(ListKey key, Guid id) => Edit(key, (store, entry) =>
    {
        AccessPolicy.EnsureDeleteAllowed();
        var list = entry.List;
        var product = list.Products.FirstOrDefault(existing => existing.Id == id) ?? throw Gone();
        if (WasSold(store, key, id))
        {
            throw new BusinessException(F("„{0}“ wurde schon verkauft und kann nur archiviert werden.", "“{0}” was sold already and can only be archived.", product.Name));
        }

        Enqueue(store, entry.Connection, OutboxKind.ProductDelete, list.Id, id, id);
        return list with { Products = [.. list.Products.Where(existing => existing.Id != id)] };
    });

    /// <summary>Puts categories and products into this order; an id that is left out keeps its place behind them.</summary>
    public static void Reorder(ListKey key, IReadOnlyList<Guid>? categories, IReadOnlyList<Guid>? products) => Edit(key, (store, entry) =>
    {
        var list = entry.List;
        var order = new OrderInput
        {
            Categories = Complete(categories, CategoriesOf(list, withArchived: true).Select(category => category.Id)),
            Products = Complete(products, ProductsOf(list, withArchived: true).Select(product => product.Id)),
        };
        Enqueue(store, entry.Connection, OutboxKind.Order, list.Id, list.Id, order);
        return list with
        {
            Categories = [.. list.Categories.Select(category => category with { SortOrder = (order.Categories.IndexOf(category.Id) + 1) * 10 })],
            Products = [.. list.Products.Select(product => product with { SortOrder = (order.Products.IndexOf(product.Id) + 1) * 10 })],
        };
    });

    // ---- Pictures --------------------------------------------------------------------------------------------------

    /// <summary>Gives a product a picture (PNG, JPEG, GIF or WebP by its content).</summary>
    public static void SetImage(ListKey key, Guid productId, byte[] bytes) => Edit(key, (store, entry) =>
    {
        var product = entry.List.Products.FirstOrDefault(existing => existing.Id == productId) ?? throw Gone();
        if (ImageType(bytes) is null)
        {
            throw new BusinessException(T("Das ist kein Bild, das TapSale kennt (PNG, JPEG, GIF oder WebP).", "That is not a picture TapSale knows (PNG, JPEG, GIF or WebP)."), nameof(Product.ImageId));
        }

        if (bytes.Length > entry.Connection.ImageBytes)
        {
            throw new BusinessException(F("Das Bild ist zu groß (höchstens {0} MB).", "The picture is too large (at most {0} MB).", entry.Connection.ImageBytes / 1024 / 1024), nameof(Product.ImageId));
        }

        var changed = KeepImage(store, entry.Connection, entry.List.Id, product, bytes);
        return entry.List with { Products = [.. entry.List.Products.Select(existing => existing.Id == productId ? changed : existing)] };
    }, imagesChange: true);

    public static void RemoveImage(ListKey key, Guid productId) => Edit(key, (store, entry) =>
    {
        var product = entry.List.Products.FirstOrDefault(existing => existing.Id == productId) ?? throw Gone();
        if (product.ImageId is not null)
        {
            Enqueue(store, entry.Connection, OutboxKind.ImageDelete, entry.List.Id, productId, productId);
        }

        return entry.List with { Products = [.. entry.List.Products.Select(existing => existing.Id == productId ? existing with { ImageId = null } : existing)] };
    }, imagesChange: true);

    /// <summary>The content type of a picture by its first bytes; null when it is none of those the API takes.</summary>
    internal static string? ImageType(ReadOnlySpan<byte> bytes) => bytes switch
    {
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, ..] => "image/png",
        [0xFF, 0xD8, 0xFF, ..] => "image/jpeg",
        [(byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'7' or (byte)'9', (byte)'a', ..] => "image/gif",
        [(byte)'R', (byte)'I', (byte)'F', (byte)'F', _, _, _, _, (byte)'W', (byte)'E', (byte)'B', (byte)'P', ..] => "image/webp",
        _ => null,
    };

    // ---- Inside ----------------------------------------------------------------------------------------------------

    internal static ListEntry? Find(StoreSession store, ListKey key) =>
        store.FindConnection(key.ConnectionId) is { } connection && store.FindList(key) is { } list ? new ListEntry(connection, list) : null;

    internal static ListInput InputOf(SaleList list) => new() { Name = list.Name, Currency = list.Currency, ReceiptHeader = list.ReceiptHeader, ReceiptFooter = list.ReceiptFooter, CategoryDisplayMode = list.CategoryDisplayMode, IsActive = list.IsActive };

    /// <summary>
    /// A product goes out saying also what it does not have: left out, the host would keep what it knows (an app from before knows neither rate nor barcode). While the lists here
    /// were read by such an app (<see cref="Connection.IsOutdated"/>) nothing is said about them.
    /// </summary>
    internal static void EnqueueProduct(StoreSession store, Connection connection, Guid listId, Product product) =>
        Enqueue(store, connection, OutboxKind.ProductPut, listId, product.Id, connection.IsOutdated ? product : product with { TaxRate = product.TaxRate ?? TaxRates.None, Barcode = product.Barcode ?? "" });

    /// <summary>Why tax rates, barcodes and the texts of a receipt cannot be changed at a connection, for the hint of the locked field.</summary>
    public static string WhyLocked(Connection connection) => connection.IsOutdated
        ? T("Das geht nach dem nächsten Abgleich.", "This is possible after the next sync.")
        : T("Dafür braucht dieser Server ein Update.", "This server needs an update for this.");

    /// <summary>Writes the call into the outbox; "Dieser Computer" has none.</summary>
    internal static void Enqueue<T>(StoreSession store, Connection connection, OutboxKind kind, Guid listId, Guid recordId, T body)
    {
        if (!connection.IsLocal)
        {
            store.Enqueue(connection.Id, kind, listId, recordId, body as string ?? JsonSerializer.Serialize(body, body is Guid or bool ? PlainJson : RecordFormat.Options));
        }
    }

    /// <summary>The bodies of the outbox that are no record of the domain (an id, a yes or no).</summary>
    internal static readonly JsonSerializerOptions PlainJson = new();

    /// <summary>Keeps the bytes under an id of this computer and queues them; the host gives the picture its own id when it has them.</summary>
    internal static Product KeepImage(StoreSession store, Connection connection, Guid listId, Product product, byte[] bytes)
    {
        var image = Guid.NewGuid();
        store.SaveImage(connection.Id, image, bytes);
        Enqueue(store, connection, OutboxKind.ImagePut, listId, product.Id, image);
        return product with { ImageId = image };
    }

    /// <summary>Removes the pictures no product shows any more (one that waits to be sent stays).</summary>
    internal static void RemoveUnusedImages(StoreSession store, Guid connectionId)
    {
        var used = store.Lists(connectionId).SelectMany(list => list.Products).Select(product => product.ImageId).OfType<Guid>().ToHashSet();
        used.UnionWith(store.Outbox(connectionId).Where(call => call.Kind == OutboxKind.ImagePut).Select(call => JsonSerializer.Deserialize<Guid>(call.Json, PlainJson)));
        foreach (var image in store.ImageIds(connectionId).Where(image => !used.Contains(image)))
        {
            store.RemoveImage(connectionId, image);
        }
    }

    private static bool WasSold(StoreSession store, ListKey key, Guid productId) => store.Sales(key).Any(sale => sale.Lines.Any(line => line.ProductId == productId));

    /// <summary>A change of a list by somebody who may change it: the list and its call, or neither.</summary>
    private static ListEntry Edit(ListKey key, Func<StoreSession, ListEntry, SaleList> change, bool imagesChange = false)
    {
        var entry = Change(store =>
        {
            var current = Find(store, key) ?? throw Unknown();
            AccessPolicy.EnsureMay(current, AccessPolicy.ListAction.Edit);
            var list = change(store, current) with { UpdatedAt = Moments.Clean(AppClock.UtcNow) };
            store.SaveList(key.ConnectionId, list);
            if (imagesChange)
            {
                RemoveUnusedImages(store, key.ConnectionId);
            }

            return current with { List = list };
        });
        SyncService.Kick(key.ConnectionId);
        return entry;
    }

    private static T Change<T>(Func<StoreSession, T> change)
    {
        var result = TapSaleStore.Write(change);
        DataEvents.Raise(DataChange.Lists);
        return result;
    }

    private static List<Guid> Complete(IReadOnlyList<Guid>? wanted, IEnumerable<Guid> present)
    {
        var all = present.ToList();
        var first = (wanted ?? []).Where(all.Contains).Distinct().ToList();
        return [.. first, .. all.Except(first)];
    }

    private static int NextOrder(IEnumerable<int> orders) => orders.DefaultIfEmpty(0).Max() + 10;

    private static string CleanName(string? name, int max, string field)
    {
        var clean = Limits.CleanName(name);
        return clean.Length == 0
            ? throw new BusinessException(T("Bitte einen Namen angeben.", "Please enter a name."), field)
            : clean.Length > max ? throw new BusinessException(F("Der Name ist zu lang (höchstens {0} Zeichen).", "The name is too long (at most {0} characters).", max), field) : clean;
    }

    private static string CheckColor(string color) => Limits.IsColor(color) ? color.ToUpperInvariant() : throw new BusinessException(T("Das ist keine Farbe.", "That is not a color."), nameof(Product.Color));

    private static string CheckIcon(string icon) => string.IsNullOrWhiteSpace(icon) ? ProductIcons.Default : icon;

    private static BusinessException Unknown() => new(T("Diese Verkaufsliste gibt es nicht mehr.", "This sale list no longer exists."));

    private static BusinessException Gone() => new(T("Das gibt es in dieser Verkaufsliste nicht mehr.", "This is no longer in the sale list."));
}
