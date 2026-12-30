using TapSale.Core.Infrastructure;
using TapSale.Core.Models;

namespace TapSale.Core.Business;

/// <summary>
/// "Übertragen nach …": moves a list of this computer – its categories, products in every version, pictures, sales, cancellations and shifts – to MatCloud or
/// a server, by writing exactly the calls that would have been made there (docs/APP-API.md "Order of a client's outbox"). From then on the list belongs to
/// that connection; a lost network in the middle changes nothing, the rest goes later.
/// </summary>
public static class TransferService
{
    /// <summary>Where a list of this computer can go: connections that are signed in.</summary>
    public static IReadOnlyList<Connection> Targets() =>
        [.. ConnectionService.List().Where(connection => !connection.IsLocal && !connection.IsSignedOut && AccessPolicy.IsConnectionAllowed(connection.Kind))];

    public static async Task<ListEntry> MoveAsync(ListKey key, Guid targetConnectionId, CancellationToken ct = default)
    {
        var source = ListService.Get(key);
        if (!source.Connection.IsLocal)
        {
            throw new BusinessException(T("Nur eine Verkaufsliste dieses Computers wird übertragen.", "Only a sale list of this computer is transferred."));
        }

        var target = ConnectionService.Get(targetConnectionId);
        AccessPolicy.EnsureConnectionAllowed(target.Kind);
        if (target.IsLocal || target.IsSignedOut || await Task.Run(() => ConnectionService.ReadToken(target), ct) is not { } token)
        {
            throw new BusinessException(!target.IsLocal && ConnectionService.IsLocked(target) ? ConnectionService.KeyringLocked : F("Melde dich zuerst bei {0} an.", "Sign in to {0} first.", ConnectionService.NameOf(target)));
        }

        // The host takes the list itself before anything moves: when it cannot or may not, everything stays here as it was.
        try
        {
            using var client = AppApiClient.Create(target.Kind, target.ServerUrl, token);
            if (ListService.Missing(source.List, TapSaleStore.Read(store => store.Versions(key)), target.Features) is not null)
            {
                // perhaps it got its update meanwhile; else it would take the list and forget what it does not know
                var features = (await client.MeAsync(ct)).Features;
                if (ListService.Missing(source.List, TapSaleStore.Read(store => store.Versions(key)), features) is { } missing)
                {
                    throw ListService.NeedsUpdate(target, missing);
                }
            }

            await client.PutListAsync(key.ListId, ListService.InputOf(source.List), ct);
        }
        catch (ApiException exception)
        {
            throw new BusinessException(F("Die Verkaufsliste bleibt auf diesem Computer: {0}", "The sale list stays on this computer: {0}", exception.Message));
        }

        var moved = TapSaleStore.Write(store => Move(store, key, targetConnectionId));
        if (SettingsService.Get() is var settings && settings.CurrentList == key.ListId && settings.CurrentConnection == key.ConnectionId)
        {
            SettingsService.Remember(current => current with { CurrentConnection = targetConnectionId });
        }

        Log.Info($"The list {key.ListId} moved to {target.Kind} {target.Host}");
        DataEvents.Raise(DataChange.Lists);
        DataEvents.Raise(DataChange.Sales);
        SyncService.Kick(targetConnectionId);
        return moved;
    }

    /// <summary>All in one transaction: the list is at the new connection with everything waiting in its outbox, or still here.</summary>
    private static ListEntry Move(StoreSession store, ListKey from, Guid target)
    {
        var source = ListService.Find(store, from) ?? throw new BusinessException(T("Diese Verkaufsliste gibt es nicht mehr.", "This sale list no longer exists."));
        var connection = store.FindConnection(target) ?? throw new BusinessException(T("Diese Verbindung gibt es nicht mehr.", "This connection no longer exists."));
        var to = new ListKey(target, from.ListId);
        if (store.FindList(to) is not null)
        {
            throw new BusinessException(T("Diese Verkaufsliste gibt es dort schon.", "This sale list is there already."));
        }

        var list = source.List with { Owner = connection.Person, Role = ListRole.Owner, Scope = SaleScope.All, MemberCount = 0, Revision = 0 };
        ListService.Enqueue(store, connection, OutboxKind.ListPut, list.Id, list.Id, ListService.InputOf(list));
        foreach (var category in ListService.CategoriesOf(list, withArchived: true))
        {
            ListService.Enqueue(store, connection, OutboxKind.CategoryPut, list.Id, category.Id, category);
        }

        // every state a product was sold in, in the order they were made: the sales below name them
        var present = list.Products.ToDictionary(product => product.Id);
        foreach (var version in store.Versions(from))
        {
            var product = present.GetValueOrDefault(version.ProductId);
            if (product?.VersionId == version.Id)
            {
                continue;
            }

            store.SaveVersion(to, version);
            ListService.EnqueueProduct(store, connection, list.Id, (product ?? new Product { Id = version.ProductId, IsActive = false }) with
            {
                VersionId = version.Id,
                Name = version.Name,
                PriceCents = version.PriceCents,
                Kind = version.Kind,
                TaxRate = version.TaxRate,
                ImageId = null,
            });
        }

        foreach (var product in ListService.ProductsOf(list, withArchived: true))
        {
            ListService.EnqueueProduct(store, connection, list.Id, product with { ImageId = null });
        }

        list = list with
        {
            Products = [.. list.Products.Select(product => product.ImageId is { } image && store.Image(from.ConnectionId, image) is { } bytes
                ? ListService.KeepImage(store, connection, list.Id, product, bytes)
                : product with { ImageId = null })],
        };
        store.SaveList(target, list);
        MoveSales(store, from, connection);
        store.RemoveList(from);
        ListService.RemoveUnusedImages(store, from.ConnectionId);
        return new ListEntry(connection, list);
    }

    /// <summary>Shifts, sales and cancellations in the order they happened: each finds the shift open that it belongs to.</summary>
    private static void MoveSales(StoreSession store, ListKey from, Connection connection)
    {
        var person = connection.Person;
        var calls = new List<(DateTimeOffset At, int Rank, OutboxKind Kind, Guid Id, object Body)>();
        foreach (var shift in store.Shifts(from))
        {
            var moved = shift with { Seller = person, Revision = 0 };
            store.SaveShift(connection.Id, moved);
            calls.Add((shift.OpenedAt, 0, OutboxKind.ShiftOpen, shift.Id, moved));
            if (shift.ClosedAt is { } closed)
            {
                calls.Add((closed, 3, OutboxKind.ShiftClose, shift.Id, moved));
            }
        }

        foreach (var sale in store.Sales(from))
        {
            var moved = sale with { Seller = person, Revision = 0 };
            store.SaveSale(connection.Id, moved);
            var isSale = sale.Kind == SaleKind.Sale;
            calls.Add((sale.SoldAt, isSale ? 1 : 2, isSale ? OutboxKind.Sale : OutboxKind.Cancel, sale.Id, moved));
        }

        foreach (var (_, _, kind, id, body) in calls.OrderBy(call => call.At).ThenBy(call => call.Rank))
        {
            if (body is Shift shift)
            {
                ListService.Enqueue(store, connection, kind, from.ListId, id, shift);
            }
            else
            {
                ListService.Enqueue(store, connection, kind, from.ListId, id, (Sale)body);
            }
        }
    }
}
