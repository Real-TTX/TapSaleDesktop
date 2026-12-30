using System.Text.Json;
using TapSale.Core.Infrastructure;
using TapSale.Core.Models;

namespace TapSale.Core.Business;

/// <summary>
/// The sync of one connection (<see cref="SyncService"/>): the loop and what it takes from the host; the outbox is <see cref="OutboxSender"/>.
/// </summary>
internal sealed class ConnectionSync(Guid connectionId)
{
    /// <summary>Without <c>wait</c> the host is asked this often.</summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);

    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _gate = new();
    private CancellationTokenSource _kick = new();
    private Task? _loop;

    /// <summary>The person was asked for in this run (<c>GET me</c>: the name and what the host can may have changed since the last start).</summary>
    private bool _knowsPerson;

    public bool HasEnded => _loop is { IsCompleted: true };

    public void Start() => _loop = Task.Run(() => RunAsync(_stop.Token));

    public void RequestStop() => _stop.Cancel();

    public void Stop()
    {
        RequestStop();
        try
        {
            _loop?.Wait(TimeSpan.FromSeconds(3));
        }
        catch (AggregateException)
        {
            // ended by the stop
        }
    }

    public void Kick()
    {
        lock (_gate)
        {
            _kick.Cancel();
        }
    }

    public AppApiClient? CreateClient() =>
        ConnectionService.Find(connectionId) is { IsLocal: false, IsSignedOut: false } connection && ConnectionService.ReadToken(connection) is { } token
            ? AppApiClient.Create(connection.Kind, connection.ServerUrl, token)
            : null;

    // ---- The loop --------------------------------------------------------------------------------------------------

    private async Task RunAsync(CancellationToken stop)
    {
        var delay = TimeSpan.FromSeconds(2);
        Report(ConnectionState.Connecting, T("Verbinde …", "Connecting …"));
        while (!stop.IsCancellationRequested)
        {
            var kicked = NextKick();
            try
            {
                if (ConnectionService.Find(connectionId) is { } connection && !AccessPolicy.IsConnectionAllowed(connection.Kind))
                {
                    Report(ConnectionState.Off, SyncService.TurnedOffText);
                    return;
                }

                using var client = CreateClient();
                if (client is null && OperatingSystem.IsLinux() && ConnectionService.Find(connectionId) is { IsLocal: false, IsSignedOut: false } &&
                    await LinuxApp.WaitForKeyringAsync(stop, () => Report(ConnectionState.Offline, ConnectionService.KeyringLocked)))
                {
                    continue; // still signed in: a computer that signs in without a password has a closed keyring
                }

                if (client is null)
                {
                    SignedOut();
                    return;
                }

                Report(ConnectionState.Syncing, T("Gleiche ab …", "Syncing …"));
                await RoundAsync(client, stop);
                delay = TimeSpan.FromSeconds(2);
                Report(ConnectionState.Online, T("Abgeglichen", "In sync"));
                if (TapSaleStore.Read(store => store.PendingCount(connectionId)) == 0)
                {
                    await WaitForNewsAsync(client, stop, kicked);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (OperationCanceledException) when (kicked.IsCancellationRequested)
            {
                // something changed here: the next round at once
            }
            catch (ApiException exception) when (exception.Failure == ApiFailure.SignedOut)
            {
                Log.Info($"Sync {connectionId}: signed out by the host");
                SignedOut();
                return;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // the host was away, perhaps for an update: what it can is asked again
                _knowsPerson = false;
                FiscalTill.NotReached(connectionId);
                // whatever it was, the sync of a till never ends: it says so and tries again
                if (exception is not ApiException)
                {
                    Log.Error($"Sync {connectionId}", exception);
                }

                Report(ConnectionState.Offline, exception is ApiException ? exception.Message : T("Der Abgleich ist fehlgeschlagen – neuer Versuch folgt", "The sync failed – trying again soon"));
                await PauseAsync(delay, stop, kicked);
                delay = TimeSpan.FromSeconds(Math.Min(60, delay.TotalSeconds * 2));
            }
        }
    }

    private void SignedOut()
    {
        FiscalTill.NotReached(connectionId);
        ConnectionService.SignedOut(connectionId);
        Report(ConnectionState.SignedOut, SyncService.SignedOutText);
    }

    private async Task WaitForNewsAsync(AppApiClient client, CancellationToken stop, CancellationToken kicked)
    {
        using var either = CancellationTokenSource.CreateLinkedTokenSource(stop, kicked);
        var connection = ConnectionService.Get(connectionId);
        if (!connection.Can("wait") || connection.State.Length == 0)
        {
            await Task.Delay(PollInterval, either.Token);
            return;
        }

        while (await client.WaitAsync(connection.State, either.Token) == connection.State)
        {
            // nothing new in this wait: ask again
        }
    }

    private static async Task PauseAsync(TimeSpan delay, CancellationToken stop, CancellationToken kicked)
    {
        using var either = CancellationTokenSource.CreateLinkedTokenSource(stop, kicked);
        try
        {
            await Task.Delay(delay, either.Token);
        }
        catch (OperationCanceledException)
        {
            // stopped, or kicked: the loop looks which
        }
    }

    private CancellationToken NextKick()
    {
        lock (_gate)
        {
            if (_kick.IsCancellationRequested)
            {
                _kick = new CancellationTokenSource();
            }

            return _kick.Token;
        }
    }

    private void Report(ConnectionState state, string message) => SyncService.Report(new ConnectionStatus(connectionId, state, message));

    // ---- One round -------------------------------------------------------------------------------------------------

    /// <summary>Sends what waits, then takes what is new.</summary>
    public async Task RoundAsync(AppApiClient client, CancellationToken ct)
    {
        if (!_knowsPerson)
        {
            var me = await client.MeAsync(ct);
            TapSaleStore.Write(store =>
            {
                if (store.FindConnection(connectionId) is { } connection && me.Id == connection.PersonId)
                {
                    ConnectionService.Apply(store, connection, me);
                }
            });
            _knowsPerson = true;
        }

        await new OutboxSender(connectionId, client).SendAllAsync(ct);
        await ReceiveAsync(client, ct);
        await FetchImagesAsync(client, ct);
        TapSaleStore.Write(store =>
        {
            if (store.FindConnection(connectionId) is { } connection)
            {
                store.SaveConnection(connection with { LastSync = AppClock.UtcNow });
            }
        });
    }

    private async Task ReceiveAsync(AppApiClient client, CancellationToken ct)
    {
        var connection = ConnectionService.Get(connectionId);
        var answer = await client.ListsAsync(connection.IsOutdated ? "" : connection.State, ct);
        if (answer is not null)
        {
            var lost = TapSaleStore.Write(store => TakeLists(store, answer));
            DataEvents.Raise(DataChange.Lists);
            DataEvents.Raise(DataChange.Sales);
            if (lost)
            {
                DataEvents.Raise(DataChange.Refused);
            }
        }

        foreach (var list in TapSaleStore.Read(store => store.Lists(connectionId)))
        {
            var key = new ListKey(connectionId, list.Id);
            var (position, isNewHere) = TapSaleStore.Read(store => (store.Feed(key), store.OutboxOf(key).Any(call => call.Kind == OutboxKind.ListPut)));
            if (position.Revision != list.Revision && !isNewHere)
            {
                await ReadFeedAsync(client, key, list.Revision, position, ct);
            }
        }
    }

    /// <summary>
    /// The host's lists replace those here – except one that has a change waiting: that is newer, and the next round takes the host's answer to it. Returns true
    /// when a list went away while sales of it were not sent yet.
    /// </summary>
    private bool TakeLists(StoreSession store, ListsAnswer answer)
    {
        if (store.FindConnection(connectionId) is not { } connection)
        {
            return false;
        }

        var complete = true;
        foreach (var list in answer.Lists)
        {
            var key = new ListKey(connectionId, list.Id);
            if (store.HasPendingCatalogue(key))
            {
                complete = false;
                continue;
            }

            var before = store.FindList(key);
            store.SaveList(connectionId, list);
            if (before is null || before.Role != list.Role || before.Scope != list.Scope || connection.IsOutdated)
            {
                // another role sees other sales, an older version kept less of them: everything again from the start
                store.SaveFeed(key, FeedPosition.Start);
            }
        }

        var lost = false;
        var present = answer.Lists.Select(list => list.Id).ToHashSet();
        foreach (var gone in store.Lists(connectionId).Where(list => !present.Contains(list.Id)).ToList())
        {
            var key = new ListKey(connectionId, gone.Id);
            if (store.HasPendingCatalogue(key))
            {
                complete = false;
                continue;
            }

            lost |= RemoveGoneList(store, key);
        }

        ListService.RemoveUnusedImages(store, connectionId);
        store.SaveConnection(connection with { State = complete ? answer.State : "", Reads = complete ? Connection.CurrentReads : connection.Reads });
        return lost;
    }

    /// <summary>The list is not the person's any more: sales that were not sent yet are kept as refused, the rest goes.</summary>
    private bool RemoveGoneList(StoreSession store, ListKey key)
    {
        var lost = false;
        foreach (var call in store.OutboxOf(key))
        {
            if (call.Kind == OutboxKind.Sale)
            {
                OutboxSender.RefuseSale(store, call, OutboxSender.SaleOf(call), SaleErrors.ListUnknown, DomainTexts.Refusal(SaleErrors.ListUnknown, CoreLanguage.Code));
                lost = true;
            }
            else
            {
                store.RemoveOutbox(call.Sequence);
            }
        }

        store.RemoveList(key);
        Log.Info($"Sync {connectionId}: the list {key.ListId} is gone");
        return lost;
    }

    /// <summary>
    /// Reads the feed above the cursor. From 0 it replaces what is here: all pages are read first and then taken together, so the numbers are never half.
    /// </summary>
    private async Task ReadFeedAsync(AppApiClient client, ListKey key, long revision, FeedPosition position, CancellationToken ct)
    {
        var restart = position.Cursor == 0;
        var sales = new List<Sale>();
        var shifts = new List<Shift>();
        var cursor = position.Cursor;
        FeedAnswer page;
        do
        {
            try
            {
                page = await client.FeedAsync(key.ListId, cursor, ct);
            }
            catch (ApiException exception) when (!exception.KeepsCall)
            {
                // gone between two calls: the next round sees it in the lists
                Log.Warning($"Sync {connectionId}: feed of {key.ListId}: {exception.Message}");
                TapSaleStore.Write(store => OutboxSender.ForgetState(store, connectionId));
                return;
            }

            sales.AddRange(page.Sales);
            shifts.AddRange(page.Shifts);
            cursor = Math.Max(cursor, page.Next);
            if (!restart)
            {
                TapSaleStore.Write(store => TakeFeed(store, key, sales, shifts, new FeedPosition(cursor, page.HasMore ? position.Revision : revision)));
                sales.Clear();
                shifts.Clear();
            }
        }
        while (page.HasMore);

        if (restart)
        {
            TapSaleStore.Write(store =>
            {
                store.RemoveReceived(key);
                TakeFeed(store, key, sales, shifts, new FeedPosition(cursor, revision));
            });
        }

        DataEvents.Raise(DataChange.Sales);
    }

    private void TakeFeed(StoreSession store, ListKey key, List<Sale> sales, List<Shift> shifts, FeedPosition position)
    {
        if (store.FindList(key) is null)
        {
            return;
        }

        foreach (var sale in sales)
        {
            store.SaveSale(connectionId, sale);
        }

        foreach (var shift in shifts)
        {
            OutboxSender.TakeShift(store, connectionId, shift);
        }

        store.SaveFeed(key, position);
    }

    private async Task FetchImagesAsync(AppApiClient client, CancellationToken ct)
    {
        var missing = TapSaleStore.Read(store => store.Lists(connectionId).SelectMany(list => list.Products).Select(product => product.ImageId).OfType<Guid>().Distinct()
            .Where(image => !store.HasImage(connectionId, image)).ToList());
        foreach (var image in missing)
        {
            try
            {
                var bytes = await client.ImageAsync(image, ct);
                TapSaleStore.Write(store => store.SaveImage(connectionId, image, bytes));
                DataEvents.Raise(DataChange.Lists);
            }
            catch (ApiException exception) when (exception.Failure is ApiFailure.Refused or ApiFailure.NotAvailable)
            {
                // a till sells without a picture
                Log.Warning($"Sync {connectionId}: picture {image}: {exception.Message}");
            }
        }
    }
}
