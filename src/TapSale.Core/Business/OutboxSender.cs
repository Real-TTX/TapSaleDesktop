using System.Net;
using System.Text.Json;
using TapSale.Core.Infrastructure;
using TapSale.Core.Models;

namespace TapSale.Core.Business;

/// <summary>
/// Sends the outbox of a connection strictly in its order. A call that has to wait (no network, 401, 429, 5xx) stops the run and stays first; a call the host
/// refuses is taken out – a sale into "Nicht übertragen", anything else as a note – and the next one goes on, so one bad record never holds up the rest.
/// Only TapSale can refuse: a 4xx that does not say why counts after <c>GET me</c> was answered there (<see cref="EnsureIsAnswerAsync"/>).
/// Every call may be sent twice: what was sent but not confirmed (a crash, a lost answer) goes again and changes nothing.
/// </summary>
internal sealed class OutboxSender(Guid connectionId, AppApiClient client)
{
    public async Task SendAllAsync(CancellationToken ct)
    {
        var batch = ConnectionService.Get(connectionId).SalesPerBatch;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var calls = TapSaleStore.Read(store => store.Outbox(connectionId, batch));
            if (calls.Count == 0)
            {
                return;
            }

            if (calls[0].Kind == OutboxKind.Sale)
            {
                await SendSalesAsync([.. calls.TakeWhile(call => call.Kind == OutboxKind.Sale)], ct);
            }
            else
            {
                await SendAsync(calls[0], ct);
            }
        }
    }

    internal static Sale SaleOf(OutboxEntry call) => Body<Sale>(call);

    /// <summary>The sale leaves the outbox and the numbers of the list for "Nicht übertragen", where it stays until the person decides.</summary>
    internal static void RefuseSale(StoreSession store, OutboxEntry call, Sale sale, string error, string message)
    {
        store.RemoveOutbox(call.Sequence);
        store.RemoveSale(call.ConnectionId, sale.Id);
        store.SaveRefused(new RefusedEntry
        {
            ConnectionId = call.ConnectionId,
            Id = sale.Id,
            Kind = OutboxKind.Sale,
            ListId = sale.ListId,
            ListName = store.FindList(new ListKey(call.ConnectionId, sale.ListId))?.Name ?? "",
            Currency = store.FindList(new ListKey(call.ConnectionId, sale.ListId))?.Currency ?? Currencies.Default,
            Error = error,
            Message = message,
            RefusedAt = AppClock.UtcNow,
            Sale = sale,
        });
    }

    /// <summary>A shift as the host knows it, unless a later change of it (its closing) still waits here.</summary>
    internal static void TakeShift(StoreSession store, Guid connectionId, Shift shift)
    {
        if (!store.IsPending(connectionId, shift.Id) && store.FindList(new ListKey(connectionId, shift.ListId)) is not null)
        {
            store.SaveShift(connectionId, shift);
        }
    }

    /// <summary>The next <c>GET lists</c> asks for everything again.</summary>
    internal static void ForgetState(StoreSession store, Guid connectionId)
    {
        if (store.FindConnection(connectionId) is { } connection)
        {
            store.SaveConnection(connection with { State = "" });
        }
    }

    // ---- Refusals --------------------------------------------------------------------------------------------------

    private static bool MayBeRefusal(ApiException exception) => exception.Failure is ApiFailure.Refused or ApiFailure.NotAvailable;

    /// <summary>
    /// A 4xx with a code is TapSale's answer to the call. Without one it may be MatCloud's guard (the app is switched off), a proxy or another site at that address:
    /// it counts only when TapSale answers <c>GET me</c> there. Signed out there is signed out; anything else ends the run with what was said, and the call stays.
    /// </summary>
    private async Task EnsureIsAnswerAsync(ApiException refusal, CancellationToken ct)
    {
        if (refusal.Failure == ApiFailure.Refused)
        {
            return;
        }

        try
        {
            await client.MeAsync(ct);
        }
        catch (ApiException other) when (other.Failure != ApiFailure.SignedOut)
        {
            Log.Warning($"Sync {connectionId}: {(int?)refusal.Status} without a code, and no TapSale answers there ({other.Failure}): the outbox waits");
            throw refusal;
        }
    }

    // ---- Sales -----------------------------------------------------------------------------------------------------

    /// <summary>Sends the sales that follow each other in the outbox as one batch; each gets an answer of its own.</summary>
    private async Task SendSalesAsync(IReadOnlyList<OutboxEntry> calls, CancellationToken ct)
    {
        var sales = calls.Select(call => (Call: call, Sale: SaleOf(call))).ToList();
        SalesAnswer answer;
        try
        {
            answer = await client.PostSalesAsync(new SalesInput { SentAt = Moments.Clean(AppClock.UtcNow), Sales = [.. sales.Select(item => InputOf(item.Sale))] }, ct);
        }
        catch (ApiException exception) when (MayBeRefusal(exception))
        {
            await EnsureIsAnswerAsync(exception, ct);
            await RefuseBatchAsync(calls, exception, ct);
            return;
        }

        var results = answer.Results.GroupBy(result => result.Id).ToDictionary(group => group.Key, group => group.First());
        var refused = 0;
        var unanswered = 0;
        TapSaleStore.Write(store =>
        {
            foreach (var (call, sale) in sales)
            {
                if (!results.TryGetValue(sale.Id, out var result))
                {
                    unanswered++;
                }
                else if (result.State == SaleState.Refused)
                {
                    refused++;
                    RefuseSale(store, call, sale, result.Error ?? SaleErrors.Invalid, result.Message is { Length: > 0 } message ? message : DomainTexts.Refusal(result.Error, CoreLanguage.Code));
                }
                else
                {
                    store.RemoveOutbox(call.Sequence);
                    if ((sale.Fiscal ?? result.Fiscal) is not null && store.FindSale(connectionId, sale.Id) is { } here)
                    {
                        // what the security device said, or that the list has none (any more)
                        store.SaveSale(connectionId, here with { Fiscal = result.Fiscal });
                    }
                }
            }
        });
        results.Keys.ToList().ForEach(FiscalTill.Answered);
        DataEvents.Raise(DataChange.Sales);
        if (refused > 0)
        {
            Log.Warning($"Sync {connectionId}: {refused} sales refused");
            DataEvents.Raise(DataChange.Refused);
        }

        if (unanswered > 0)
        {
            // never drop a sale nobody answered for: it waits for the next round
            throw new ApiException(ApiFailure.Later, T("Der Server hat nicht zu jedem Verkauf geantwortet – neuer Versuch folgt.", "The server did not answer for every sale – trying again soon."));
        }
    }

    /// <summary>The host could not read the batch as a whole: one by one, so that only the sale it stumbles over is refused.</summary>
    private async Task RefuseBatchAsync(IReadOnlyList<OutboxEntry> calls, ApiException exception, CancellationToken ct)
    {
        if (calls.Count > 1)
        {
            foreach (var call in calls)
            {
                await SendSalesAsync([call], ct);
            }

            return;
        }

        TapSaleStore.Write(store => RefuseSale(store, calls[0], SaleOf(calls[0]), exception.Code.Length > 0 ? exception.Code : SaleErrors.Invalid, exception.Message));
        DataEvents.Raise(DataChange.Refused);
        DataEvents.Raise(DataChange.Sales);
    }

    private static SaleInput InputOf(Sale sale) => new()
    {
        Id = sale.Id,
        ListId = sale.ListId,
        ShiftId = sale.ShiftId,
        SoldAt = sale.SoldAt,
        TotalCents = sale.TotalCents,
        TenderedCents = sale.TotalCents <= 0 ? null : sale.TenderedCents,
        Lines = [.. sale.Lines.Select(line => new SaleLineInput { ProductId = line.ProductId, VersionId = line.VersionId, Quantity = line.Quantity })],
        // at a list with a security device: the stamp of this computer says when the order began, and that the receipt went out without a signature
        TillId = sale.Fiscal is null ? null : SettingsService.TillId,
        StartedAt = sale.Fiscal?.Start,
        TseError = sale.Fiscal?.Error is { } error && error != FiscalTill.Waiting ? error : null,
    };

    // ---- Every other call ------------------------------------------------------------------------------------------

    private async Task SendAsync(OutboxEntry call, CancellationToken ct)
    {
        try
        {
            var apply = await CallAsync(call, ct);
            TapSaleStore.Write(store =>
            {
                store.RemoveOutbox(call.Sequence);
                apply?.Invoke(store);
            });
        }
        catch (ApiException exception) when (MayBeRefusal(exception))
        {
            await EnsureIsAnswerAsync(exception, ct);
            if (exception.Status == HttpStatusCode.NotFound && call.Kind is OutboxKind.ListDelete or OutboxKind.CategoryDelete or OutboxKind.ProductDelete or OutboxKind.ImageDelete)
            {
                // it is gone there already: that is what the call wanted
                TapSaleStore.Write(store => store.RemoveOutbox(call.Sequence));
            }
            else
            {
                Log.Warning($"Sync {connectionId}: {call.Kind} refused ({exception.Code}): {exception.Message}");
                TapSaleStore.Write(store => Drop(store, call, exception));
                DataEvents.Raise(call.Kind == OutboxKind.OrderAbort ? DataChange.Sales : DataChange.Refused);
            }
        }

        DataEvents.Raise(call.IsCatalogue ? DataChange.Lists : DataChange.Sales);
    }

    /// <summary>Sends one call; returns what its answer changes here.</summary>
    private async Task<Action<StoreSession>?> CallAsync(OutboxEntry call, CancellationToken ct)
    {
        switch (call.Kind)
        {
            case OutboxKind.ListPut:
                await client.PutListAsync(call.ListId, Body<ListInput>(call), ct);
                return null;
            case OutboxKind.ListDelete:
                await client.DeleteListAsync(call.ListId, JsonSerializer.Deserialize<bool>(call.Json, ListService.PlainJson), ct);
                return null;
            case OutboxKind.CategoryPut:
                await client.PutCategoryAsync(call.ListId, Body<Category>(call), ct);
                return null;
            case OutboxKind.CategoryDelete:
                await client.DeleteCategoryAsync(call.ListId, call.RecordId, ct);
                return null;
            case OutboxKind.ProductPut:
                await client.PutProductAsync(call.ListId, Body<Product>(call), ct);
                return null;
            case OutboxKind.ProductDelete:
                await client.DeleteProductAsync(call.ListId, call.RecordId, ct);
                return null;
            case OutboxKind.Order:
                await client.PutOrderAsync(call.ListId, Body<OrderInput>(call), ct);
                return null;
            case OutboxKind.ImagePut:
                return await SendImageAsync(call, ct);
            case OutboxKind.ImageDelete:
                await client.DeleteImageAsync(call.ListId, call.RecordId, ct);
                return null;
            case OutboxKind.ShiftOpen:
            {
                var shift = Body<Shift>(call);
                var answer = await client.PutShiftAsync(shift.Id, new ShiftInput { ListId = shift.ListId, OpeningCents = shift.OpeningCents, OpenedAt = shift.OpenedAt, TillId = TillAt(shift.ListId), SentAt = Moments.Clean(AppClock.UtcNow) }, ct);
                return store => TakeShift(store, connectionId, answer);
            }

            case OutboxKind.ShiftClose:
            {
                var shift = Body<Shift>(call);
                var answer = await client.CloseShiftAsync(shift.Id, new ShiftCloseInput { CountedCents = shift.CountedCents ?? 0, Name = shift.Name, ClosedAt = shift.ClosedAt, TillId = TillAt(shift.ListId), SentAt = Moments.Clean(AppClock.UtcNow) }, ct);
                return store => TakeShift(store, connectionId, answer);
            }

            case OutboxKind.Cancel:
            {
                var cancellation = SaleOf(call);
                var answer = await client.CancelSaleAsync(cancellation.OriginalId ?? Guid.Empty, new CancelInput { Id = cancellation.Id, CancelledAt = cancellation.SoldAt, TillId = TillAt(cancellation.ListId), SentAt = Moments.Clean(AppClock.UtcNow) }, ct);
                return store =>
                {
                    if (store.FindList(new ListKey(connectionId, answer.ListId)) is not null)
                    {
                        store.SaveSale(connectionId, answer);
                    }
                };
            }

            case OutboxKind.OrderAbort:
                await client.AbortOrderAsync(call.RecordId, Body<FiscalAbortInput>(call) with { SentAt = Moments.Clean(AppClock.UtcNow) }, ct);
                return null;

            default:
                throw new ApiException(ApiFailure.Refused, $"Unknown call {call.Kind}", code: "invalid");
        }
    }

    /// <summary>This till, for a list with a security device.</summary>
    private Guid? TillAt(Guid list) => TapSaleStore.Read(store => store.FindList(new ListKey(connectionId, list)))?.Fiscal is null ? null : SettingsService.TillId;

    private async Task<Action<StoreSession>?> SendImageAsync(OutboxEntry call, CancellationToken ct)
    {
        var local = JsonSerializer.Deserialize<Guid>(call.Json, ListService.PlainJson);
        if (TapSaleStore.Read(store => store.Image(connectionId, local)) is not { } bytes || ListService.ImageType(bytes) is not { } type)
        {
            return null; // removed before it was sent
        }

        var product = await client.PutImageAsync(call.ListId, call.RecordId, bytes, type, ct);
        return store =>
        {
            if (product.ImageId is not { } image)
            {
                return;
            }

            // the picture has the id of the host now – unless the person chose another one meanwhile
            store.RenameImage(connectionId, local, image);
            if (store.FindList(new ListKey(connectionId, call.ListId)) is { } list && list.Products.Any(existing => existing.Id == call.RecordId && existing.ImageId == local))
            {
                store.SaveList(connectionId, list with { Products = [.. list.Products.Select(existing => existing.Id == call.RecordId ? existing with { ImageId = image } : existing)] });
            }
        };
    }

    /// <summary>Takes a refused call out, undoes what it had changed here and leaves a note; the host's state is read again.</summary>
    private void Drop(StoreSession store, OutboxEntry call, ApiException exception)
    {
        store.RemoveOutbox(call.Sequence);
        if (call.Kind == OutboxKind.OrderAbort)
        {
            return; // nothing was sold: the host ends the order by itself
        }

        var message = exception.Message;
        switch (call.Kind)
        {
            case OutboxKind.ShiftOpen when ReleaseShift(store, call):
                message = $"{message} {T("Die Verkäufe dieser Schicht werden ohne Schicht übertragen.", "The sales of this shift are transferred without a shift.")}";
                break;
            case OutboxKind.Cancel:
                store.RemoveSale(connectionId, call.RecordId);
                break;
        }

        store.SaveRefused(new RefusedEntry
        {
            ConnectionId = connectionId,
            Id = call.RecordId,
            Kind = call.Kind,
            ListId = call.ListId,
            ListName = store.FindList(new ListKey(connectionId, call.ListId))?.Name ?? "",
            Error = exception.Code,
            Message = message,
            RefusedAt = AppClock.UtcNow,
            Subject = SubjectOf(call),
        });
        ForgetState(store, connectionId);
        if (!call.IsCatalogue)
        {
            // the shifts and sales of the list as the host has them
            store.SaveFeed(new ListKey(connectionId, call.ListId), FeedPosition.Start);
        }
    }

    /// <summary>
    /// A shift the host did not open (the person has another one open there): it goes from here, its closing is not sent, and its sales go without a shift – with
    /// it each of them would be refused. True when there were sales.
    /// </summary>
    private bool ReleaseShift(StoreSession store, OutboxEntry open)
    {
        foreach (var call in store.OutboxOf(new ListKey(connectionId, open.ListId)))
        {
            if (call.Kind == OutboxKind.ShiftClose && call.RecordId == open.RecordId)
            {
                store.RemoveOutbox(call.Sequence);
            }
            else if (call.Kind is OutboxKind.Sale or OutboxKind.Cancel && SaleOf(call) is var sale && sale.ShiftId == open.RecordId)
            {
                store.ReplaceOutbox(call.Sequence, JsonSerializer.Serialize(sale with { ShiftId = null }, RecordFormat.Options));
            }
        }

        var sales = store.SalesOfShift(connectionId, open.RecordId);
        foreach (var sale in sales)
        {
            store.SaveSale(connectionId, sale with { ShiftId = null });
        }

        store.RemoveShift(connectionId, open.RecordId);
        return sales.Count > 0;
    }

    private static string SubjectOf(OutboxEntry call) => call.Kind switch
    {
        OutboxKind.ListPut => F("Verkaufsliste „{0}“", "Sale list “{0}”", Body<ListInput>(call).Name),
        OutboxKind.ListDelete => T("Verkaufsliste löschen", "Deleting a sale list"),
        OutboxKind.CategoryPut => F("Kategorie „{0}“", "Category “{0}”", Body<Category>(call).Name),
        OutboxKind.CategoryDelete => T("Kategorie löschen", "Deleting a category"),
        OutboxKind.ProductPut => F("Produkt „{0}“", "Product “{0}”", Body<Product>(call).Name),
        OutboxKind.ProductDelete => T("Produkt löschen", "Deleting a product"),
        OutboxKind.Order => T("Reihenfolge der Produkte", "Order of the products"),
        OutboxKind.ImagePut or OutboxKind.ImageDelete => T("Bild eines Produkts", "Picture of a product"),
        OutboxKind.ShiftOpen => T("Schicht öffnen", "Opening a shift"),
        OutboxKind.ShiftClose => T("Schicht schließen", "Closing a shift"),
        OutboxKind.Cancel => F("Storno von Beleg {0}", "Cancellation of receipt {0}", SaleService.NumberOf(SaleOf(call).OriginalId ?? Guid.Empty)),
        _ => "",
    };

    private static T Body<T>(OutboxEntry call) => JsonSerializer.Deserialize<T>(call.Json, RecordFormat.Options) ?? throw new InvalidDataException($"An empty {call.Kind} in the outbox");
}
