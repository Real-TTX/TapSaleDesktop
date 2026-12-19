using System.Collections.Concurrent;
using System.Net.NetworkInformation;
using System.Text.Json;
using TapSale.Core.Infrastructure;
using TapSale.Core.Models;

namespace TapSale.Core.Business;

/// <summary>An order that was begun at the security device of its list: the id its sale will have, and when its first product was tapped.</summary>
public sealed record FiscalOrder(Guid Id, DateTimeOffset StartedAt);

/// <summary>
/// A till at a list with a certified security device (TSE, § 146a AO; TapSale docs/APP-API.md "Security device"). The host speaks to the device, never this computer: the till tells
/// it when an order begins and when one is given up, and waits a moment for the signature of a sale – its receipt carries it. Without an answer selling goes on, and the
/// receipt says that the device was not reached; nothing is signed afterwards.
/// </summary>
public static class FiscalTill
{
    /// <summary>What the records for the tax office say, in its language.</summary>
    public const string Alone = "Keine Verbindung zum Server", Waiting = "Signatur steht aus";

    private static readonly ConcurrentDictionary<Guid, (Guid Connection, TaskCompletionSource Heard)> Wanted = new();
    private static readonly ConcurrentDictionary<Guid, string> Serials = new();
    private static readonly ConcurrentDictionary<Guid, bool> Outages = new();

    /// <summary>The device of a list cannot be reached any more, or again. Raised on any thread.</summary>
    public static event EventHandler<(ListKey List, bool IsOut)>? OutageChanged;

    /// <summary>How long a customer waits for the signature (the tests: shorter).</summary>
    internal static TimeSpan Patience { get; set; } = FiscalRules.Patience;

    /// <summary>The call that told the device about the last order (the tests wait for it).</summary>
    internal static Task LastStart { get; private set; } = Task.CompletedTask;

    /// <summary>Whether the sale waits for its signature.</summary>
    public static bool IsWaiting(Sale sale) => sale.Fiscal is { Error: Waiting };

    // ---- The order -------------------------------------------------------------------------------------------------

    /// <summary>The order of a list changed: its first product begins it at the device, an order that was emptied is given up. Nothing here waits for a network.</summary>
    public static void Follow(ListEntry list, Cart cart)
    {
        if (cart.IsEmpty == cart.Order is null)
        {
            return;
        }

        if (list.List.Fiscal is null)
        {
            cart.Order = null;
            return;
        }

        if (cart.Order is not { } order)
        {
            cart.Order = order = new FiscalOrder(Guid.NewGuid(), Moments.Clean(AppClock.UtcNow));
            LastStart = Task.Run(() => BeginAsync(list, order));
            return;
        }

        var input = new FiscalAbortInput
        {
            ListId = list.List.Id,
            TillId = SettingsService.TillId,
            StartedAt = order.StartedAt,
            EndedAt = Moments.Clean(AppClock.UtcNow),
            Lines = [.. cart.Before.Select(line => new SaleLineInput { ProductId = line.Product.Id, VersionId = line.Product.VersionId, Quantity = line.Quantity })],
        };
        cart.Order = null;
        TapSaleStore.Write(store => ListService.Enqueue(store, list.Connection, OutboxKind.OrderAbort, list.List.Id, order.Id, input));
        SyncService.Kick(list.Connection.Id);
    }

    private static async Task BeginAsync(ListEntry list, FiscalOrder order)
    {
        try
        {
            if (ConnectionService.ReadToken(list.Connection) is not { } token)
            {
                return;
            }

            using var client = AppApiClient.Create(list.Connection.Kind, list.Connection.ServerUrl, token);
            var answer = await client.BeginOrderAsync(order.Id, new FiscalStartInput { ListId = list.List.Id, TillId = SettingsService.TillId, StartedAt = order.StartedAt }, CancellationToken.None);
            if (answer.Fiscal is { } stamp)
            {
                Hear(list.Key, stamp, isOut: stamp.Transaction is null);
            }
        }
        catch (ApiException exception)
        {
            // the sale begins and ends it at once
            Log.Info($"The order {order.Id} was not begun: {exception.Failure}");
        }
    }

    // ---- The signature ---------------------------------------------------------------------------------------------

    /// <summary>The stamp a sale has until the host answered; null at a list without a device.</summary>
    internal static FiscalStamp? StampFor(StoreSession store, ListEntry list, DateTimeOffset startedAt, DateTimeOffset soldAt) => list.List.Fiscal is not { } seller ? null : new FiscalStamp
    {
        Till = SerialOf(store, list.Key),
        Start = startedAt,
        End = soldAt,
        Error = Waiting,
        IsTest = seller.IsTest,
    };

    /// <summary>
    /// The sale with what the device said to it. It waits at most <see cref="FiscalRules.Patience"/>, not at all without a network; then the sale goes on without a signature, here and in the
    /// outbox.
    /// </summary>
    public static async Task<Sale> SignedAsync(ListKey key, Sale sale)
    {
        if (!IsWaiting(sale))
        {
            return sale;
        }

        var heard = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Wanted[sale.Id] = (key.ConnectionId, heard);
        try
        {
            if (TapSaleStore.Read(store => store.IsPending(key.ConnectionId, sale.Id)) && IsNetworkThere())
            {
                SyncService.Kick(key.ConnectionId);
                await Task.WhenAny(heard.Task, Task.Delay(Patience));
            }
        }
        finally
        {
            Wanted.TryRemove(sale.Id, out _);
        }

        var signed = await Task.Run(() => TapSaleStore.Write(store => GoOn(store, key, sale)));
        DataEvents.Raise(DataChange.Sales);
        if (signed.Fiscal is { } stamp)
        {
            Hear(key, stamp, isOut: stamp.Error is not null);
        }

        return signed;
    }

    /// <summary>What the host said by now – or, while the sale still waits to be sent, that it was sold without the device: so it is recorded there, whenever it arrives.</summary>
    private static Sale GoOn(StoreSession store, ListKey key, Sale sale)
    {
        var alone = sale with { Fiscal = sale.Fiscal! with { Error = Alone } };
        if (!store.IsPending(key.ConnectionId, sale.Id))
        {
            return store.FindSale(key.ConnectionId, sale.Id) ?? alone; // refused: it stands with the other refused ones
        }

        foreach (var call in store.OutboxOf(key).Where(call => call.Kind == OutboxKind.Sale && call.RecordId == sale.Id))
        {
            store.ReplaceOutbox(call.Sequence, JsonSerializer.Serialize(alone, RecordFormat.Options));
        }

        store.SaveSale(key.ConnectionId, alone);
        return alone;
    }

    /// <summary>The host answered for a sale (<see cref="OutboxSender"/>).</summary>
    internal static void Answered(Guid sale)
    {
        if (Wanted.TryGetValue(sale, out var wanted))
        {
            wanted.Heard.TrySetResult();
        }
    }

    /// <summary>The host was not reached: nobody waits any longer.</summary>
    internal static void NotReached(Guid connection)
    {
        foreach (var wanted in Wanted.Values.Where(wanted => wanted.Connection == connection))
        {
            wanted.Heard.TrySetResult();
        }
    }

    private static void Hear(ListKey list, FiscalStamp stamp, bool isOut)
    {
        if (stamp.Till.Length > 0)
        {
            Serials[list.ListId] = stamp.Till;
        }

        var wasOut = Outages.TryGetValue(list.ListId, out var known) && known;
        Outages[list.ListId] = isOut;
        if (wasOut != isOut)
        {
            OutageChanged?.Invoke(null, (list, isOut));
        }
    }

    /// <summary>The serial number this till had last at the device of the list: it stands on a receipt without an answer too.</summary>
    private static string SerialOf(StoreSession store, ListKey key) => Serials.TryGetValue(key.ListId, out var serial) ? serial
        : store.Sales(key).Where(sale => sale.Device == SettingsService.DeviceName && sale.Fiscal is { Till.Length: > 0 }).MaxBy(sale => sale.SoldAt)?.Fiscal?.Till ?? "";

    private static bool IsNetworkThere()
    {
        try
        {
            return NetworkInterface.GetIsNetworkAvailable();
        }
        catch (NetworkInformationException)
        {
            return true;
        }
    }

    /// <summary>A test begins with a till that knows nothing.</summary>
    internal static void Forget()
    {
        Serials.Clear();
        Outages.Clear();
        Patience = FiscalRules.Patience;
        LastStart = Task.CompletedTask;
    }
}
