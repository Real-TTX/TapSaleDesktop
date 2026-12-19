using System.Text;
using TapSale.Core.Infrastructure;
using TapSale.Core.Models;

namespace TapSale.Core.Business;

/// <summary>What the history of a list shows: days count in the time zone of the person, both ends count.</summary>
public sealed record SaleFilter(DateOnly? From = null, DateOnly? To = null, string? SellerId = null, Guid? ProductId = null, string Text = "");

/// <summary>A sale with what a table and its page say about it.</summary>
/// <param name="CancelledBy">The sale that cancels it, or null.</param>
/// <param name="IsPending">It waits to be sent.</param>
public sealed record SaleEntry(Sale Sale, Sale? CancelledBy, bool IsPending)
{
    public bool IsCancellation => Sale.Kind == SaleKind.Cancellation;

    public bool IsCancelled => CancelledBy is not null;
}

/// <summary>
/// Selling. A sale is on the disk of this computer before <see cref="Complete"/> returns, together with its call in the outbox: it never waits for a
/// network, and a crash afterwards loses nothing. A sale is never changed or deleted, only cancelled by the opposite one.
/// </summary>
public static class SaleService
{
    /// <summary>
    /// Books an order that was paid. <paramref name="tenderedCents"/> is the cash taken (null for a payout). The same draft booked again – a double click – is
    /// the same sale and returns it.
    /// </summary>
    public static Sale Complete(SaleDraft draft, long? tenderedCents)
    {
        var now = Moments.Clean(AppClock.UtcNow);
        var isNew = false;
        var sale = TapSaleStore.Write(store =>
        {
            if (store.FindSale(draft.List.ConnectionId, draft.SaleId) is { } booked)
            {
                return booked;
            }

            var entry = ListService.Find(store, draft.List) ?? throw UnknownList();
            AccessPolicy.EnsureMay(entry, AccessPolicy.ListAction.Sell);
            var shift = store.OpenShift(draft.List, entry.Connection.PersonId);
            var input = new SaleInput
            {
                Id = draft.SaleId,
                ListId = draft.List.ListId,
                ShiftId = shift?.Id,
                SoldAt = now,
                TotalCents = draft.TotalCents,
                TenderedCents = draft.IsPayout ? null : tenderedCents,
                Lines = [.. draft.Lines.Select(line => new SaleLineInput { ProductId = line.Product.Id, VersionId = line.Product.VersionId, Quantity = line.Quantity })],
            };
            var computed = SaleRules.Compute(input, version => store.FindVersion(draft.List, version), now);
            if (!computed.Ok)
            {
                throw new BusinessException(DomainTexts.Refusal(computed.Error, CoreLanguage.Code), computed.Error == SaleErrors.InsufficientCash ? nameof(Sale.TenderedCents) : null);
            }

            var made = new Sale
            {
                Id = input.Id,
                ListId = input.ListId,
                ShiftId = input.ShiftId,
                Seller = entry.Connection.Person,
                Device = SettingsService.DeviceName,
                SoldAt = now,
                RecordedAt = now,
                TotalCents = computed.TotalCents,
                TenderedCents = computed.TenderedCents,
                ChangeCents = computed.ChangeCents,
                Lines = [.. computed.Lines],
            };
            store.SaveSale(draft.List.ConnectionId, made);
            ListService.Enqueue(store, entry.Connection, OutboxKind.Sale, made.ListId, made.Id, made);
            isNew = true;
            return made;
        });

        if (isNew)
        {
            DataEvents.Raise(DataChange.Sales);
            SyncService.Kick(draft.List.ConnectionId);
        }

        return sale;
    }

    /// <summary>Cancels a sale by the opposite one; owner and managers only. It counts in the shift of the sale while that is open, else in one's own.</summary>
    public static Sale Cancel(ListKey key, Guid saleId)
    {
        var cancellation = TapSaleStore.Write(store =>
        {
            var entry = ListService.Find(store, key) ?? throw UnknownList();
            AccessPolicy.EnsureMay(entry, AccessPolicy.ListAction.Cancel);
            var original = store.FindSale(key.ConnectionId, saleId) ?? throw new BusinessException(T("Diesen Verkauf gibt es hier nicht mehr.", "This sale is no longer here."));
            if (original.Kind != SaleKind.Sale)
            {
                throw new BusinessException(T("Ein Storno kann nicht storniert werden.", "A cancellation cannot be cancelled."));
            }

            if (store.FindCancellation(key.ConnectionId, saleId) is not null)
            {
                throw new BusinessException(T("Dieser Verkauf ist schon storniert.", "This sale is cancelled already."));
            }

            var shift = SaleRules.ShiftOfCancellation(original.ShiftId is { } id ? store.FindShift(key.ConnectionId, id) : null, store.OpenShift(key, entry.Connection.PersonId));
            var made = SaleRules.Cancel(original, Guid.NewGuid(), entry.Connection.Person, SettingsService.DeviceName, shift, AppClock.UtcNow);
            store.SaveSale(key.ConnectionId, made);
            ListService.Enqueue(store, entry.Connection, OutboxKind.Cancel, key.ListId, made.Id, made);
            return made;
        });
        DataEvents.Raise(DataChange.Sales);
        SyncService.Kick(key.ConnectionId);
        return cancellation;
    }

    // ---- History ---------------------------------------------------------------------------------------------------

    /// <summary>The sales of a list that match, newest first.</summary>
    public static IReadOnlyList<SaleEntry> History(ListKey key, SaleFilter filter) => TapSaleStore.Read(store =>
    {
        if (store.FindConnection(key.ConnectionId) is not { } connection)
        {
            return [];
        }

        var zone = connection.Zone;
        var sales = store.Sales(key, filter.From is { } from ? Days.Start(from, zone) : null, filter.To is { } to ? Days.End(to, zone) : null);
        var pending = store.PendingRecords(key.ConnectionId);
        var cancellations = store.Cancellations(key);
        var text = filter.Text.Trim();
        return sales
            .Where(sale => (filter.SellerId is null || sale.Seller.Id == filter.SellerId)
                           && (filter.ProductId is null || sale.Lines.Any(line => line.ProductId == filter.ProductId))
                           && (text.Length == 0 || Matches(sale, text)))
            .OrderByDescending(sale => sale.SoldAt).ThenByDescending(sale => sale.Id)
            .Select(sale => new SaleEntry(sale, cancellations.GetValueOrDefault(sale.Id), pending.Contains(sale.Id)))
            .ToList();
    });

    public static SaleEntry? Find(ListKey key, Guid saleId) => TapSaleStore.Read(store => store.FindSale(key.ConnectionId, saleId) is { } sale
        ? new SaleEntry(sale, sale.Kind == SaleKind.Sale ? store.FindCancellation(key.ConnectionId, sale.Id) : null, store.IsPending(key.ConnectionId, sale.Id))
        : null);

    /// <summary>Everybody who sold at this list, for the filter.</summary>
    public static IReadOnlyList<PersonName> Sellers(ListKey key) => TapSaleStore.Read(store => store.Sales(key)
        .GroupBy(sale => sale.Seller.Id, StringComparer.Ordinal).Select(group => group.Last().Seller)
        .OrderBy(person => person.Name, StringComparer.CurrentCultureIgnoreCase).ToList());

    /// <summary>The short number a person reads on a receipt and in the table: the first eight signs of the id.</summary>
    public static string NumberOf(Guid saleId) => saleId.ToString("N")[..8].ToUpperInvariant();

    private static bool Matches(Sale sale, string text) =>
        sale.Seller.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase)
        || sale.Device.Contains(text, StringComparison.CurrentCultureIgnoreCase)
        || sale.Id.ToString("N").StartsWith(text.Replace("-", "", StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase)
        || sale.Lines.Any(line => line.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase));

    // ---- Out of the app --------------------------------------------------------------------------------------------

    /// <summary>The sales of the filter as a CSV file for a spreadsheet (UTF-8 with its mark).</summary>
    public static byte[] ExportCsv(ListKey key, SaleFilter filter)
    {
        var entry = ListService.Get(key);
        return Csv(History(key, filter).Select(row => row.Sale), entry.Connection, _ => entry.Name, _ => entry.List.Currency);
    }

    internal static byte[] Csv(IEnumerable<Sale> sales, Connection connection, Func<Guid, string?> listName, Func<Guid, string?> listCurrency) => SaleCsv.Bytes(TapSaleStore.Read(store =>
        SaleCsv.Write(sales, listName, listCurrency, shift => store.FindShift(connection.Id, shift)?.Name, connection.Zone, CoreLanguage.Code)));

    /// <summary>The receipt of a sale as text, to copy into a message.</summary>
    public static string Receipt(ListKey key, Sale sale)
    {
        var entry = ListService.Get(key);
        var local = Days.Local(sale.SoldAt, entry.Connection.Zone);
        string Amount(long cents) => Money.Format(cents, entry.Currency, CoreLanguage.Code);
        var text = new StringBuilder();
        text.AppendLine(entry.Name);
        text.AppendLine(sale.Kind == SaleKind.Cancellation ? F("Storno {0}", "Cancellation {0}", NumberOf(sale.Id)) : F("Beleg {0}", "Receipt {0}", NumberOf(sale.Id)));
        text.AppendLine(F("{0:d}, {0:t} · {1} · {2}", "{0:d}, {0:t} · {1} · {2}", local, sale.Seller.Name, sale.Device));
        text.AppendLine();
        foreach (var line in sale.Lines)
        {
            text.AppendLine($"{line.Quantity} × {line.Name} ({Amount(line.PriceCents)}) = {Amount(line.TotalCents)}");
        }

        text.AppendLine();
        text.AppendLine(F("Summe: {0}", "Total: {0}", Amount(sale.TotalCents)));
        if (sale.TenderedCents is { } tendered)
        {
            text.AppendLine(F("Gegeben: {0}", "Cash given: {0}", Amount(tendered)));
            text.AppendLine(F("Rückgeld: {0}", "Change: {0}", Amount(sale.ChangeCents ?? 0)));
        }

        return text.ToString().TrimEnd() + Environment.NewLine;
    }

    private static BusinessException UnknownList() => new(T("Diese Verkaufsliste gibt es nicht mehr.", "This sale list no longer exists."));
}
