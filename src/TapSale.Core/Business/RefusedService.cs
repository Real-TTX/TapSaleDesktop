using TapSale.Core.Infrastructure;
using TapSale.Core.Models;

namespace TapSale.Core.Business;

/// <summary>
/// "Nicht übertragen": the sales a host did not take, with the reason. They are real sales – the money is in the drawer –, so none is ever dropped by
/// TapSale itself: the person sends it again, without its shift when that is what the host missed, exports it, or removes it.
/// </summary>
public static class RefusedService
{
    public static IReadOnlyList<RefusedEntry> List() => TapSaleStore.Read(store => store.Refused());

    public static int Count => TapSaleStore.Read(store => store.RefusedCount());

    /// <summary>What the refused sales of a list come to: they are not in its numbers.</summary>
    public static (int Count, long TotalCents) Of(ListKey key)
    {
        var sales = List().Where(entry => entry.IsSale && entry.ConnectionId == key.ConnectionId && entry.ListId == key.ListId).ToList();
        return (sales.Count, sales.Sum(entry => entry.Sale!.TotalCents));
    }

    /// <summary>"Erneut senden": puts the sale back at the end of the outbox.</summary>
    public static void SendAgain(RefusedEntry entry, bool withoutShift = false)
    {
        if (entry.Sale is not { } sale)
        {
            throw new BusinessException(T("Nur ein Verkauf kann erneut gesendet werden.", "Only a sale can be sent again."));
        }

        var again = withoutShift ? sale with { ShiftId = null } : sale;
        TapSaleStore.Write(store =>
        {
            var connection = store.FindConnection(entry.ConnectionId) ?? throw new BusinessException(T("Diese Verbindung gibt es nicht mehr.", "This connection no longer exists."));
            store.RemoveRefused(entry.ConnectionId, entry.Id, entry.Kind);
            store.Enqueue(connection.Id, OutboxKind.Sale, sale.ListId, sale.Id, System.Text.Json.JsonSerializer.Serialize(again, RecordFormat.Options));
            if (store.FindList(new ListKey(connection.Id, sale.ListId)) is not null)
            {
                store.SaveSale(connection.Id, again);
            }
        });
        DataEvents.Raise(DataChange.Refused);
        DataEvents.Raise(DataChange.Sales);
        SyncService.Kick(entry.ConnectionId);
    }

    /// <summary>Removes an entry for good – only the person does this, after a question.</summary>
    public static void Remove(RefusedEntry entry)
    {
        TapSaleStore.Write(store => store.RemoveRefused(entry.ConnectionId, entry.Id, entry.Kind));
        DataEvents.Raise(DataChange.Refused);
    }

    /// <summary>The refused sales as a CSV file, with the list each belonged to.</summary>
    public static byte[] ExportCsv(IReadOnlyList<RefusedEntry> entries)
    {
        var sales = entries.Where(entry => entry.IsSale).ToList();
        var names = sales.GroupBy(entry => entry.ListId).ToDictionary(group => group.Key, group => group.First());
        var connection = sales.Count > 0 ? ConnectionService.Find(sales[0].ConnectionId) : null;
        return SaleService.Csv(sales.Select(entry => entry.Sale!), connection ?? new Connection(), id => names.GetValueOrDefault(id)?.ListName, id => names.GetValueOrDefault(id)?.Currency);
    }
}
