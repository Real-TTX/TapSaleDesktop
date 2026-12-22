using TapSale.Core.Infrastructure;
using TapSale.Core.Models;

namespace TapSale.Core.Business;

/// <summary>A shift with what its drawer should hold by the sales known here.</summary>
public sealed record ShiftState(Shift Shift, ShiftRow Row)
{
    public bool IsOpen => Shift.ClosedAt is null;
}

/// <summary>
/// The shifts of a person at a list: the cash at the start, the sales of the time, the cash counted at the end. One open shift per person and list; a closed
/// one stays as it was counted.
/// </summary>
public static class ShiftService
{
    /// <summary>The open shift of the person at this list; null when none is.</summary>
    public static ShiftState? Current(ListKey key) => TapSaleStore.Read(store => ListService.Find(store, key) is { } entry && store.OpenShift(key, entry.Connection.PersonId) is { } shift
        ? StateOf(store, key.ConnectionId, shift)
        : null);

    public static ShiftState? Find(Guid connectionId, Guid shiftId) =>
        TapSaleStore.Read(store => store.FindShift(connectionId, shiftId) is { } shift ? StateOf(store, connectionId, shift) : null);

    /// <summary>The shifts of a list that this computer knows (a seller: their own), the newest first, each with every sale of its drawer.</summary>
    public static IReadOnlyList<ShiftState> List(ListKey key) => TapSaleStore.Read(store =>
    {
        var sales = store.Sales(key).Where(sale => sale.ShiftId is not null).ToLookup(sale => sale.ShiftId!.Value);
        return store.Shifts(key).OrderByDescending(shift => shift.OpenedAt).Select(shift => new ShiftState(shift, ShiftRow.Of(shift, sales[shift.Id]))).ToList();
    });

    /// <summary>What a shift is called: the name it got when it was closed, else that it has none.</summary>
    public static string NameOf(string? name) => name is { Length: > 0 } ? name : T("Schicht ohne Namen", "Unnamed shift");

    /// <summary>Opens a shift with the cash that is in the drawer (as typed).</summary>
    public static ShiftState Open(ListKey key, string openingCash)
    {
        var state = Change(store =>
        {
            var entry = ListService.Find(store, key) ?? throw UnknownList();
            var opening = ReadCash(openingCash, entry.Currency, nameof(Shift.OpeningCents));
            AccessPolicy.EnsureMay(entry, AccessPolicy.ListAction.Sell);
            if (store.OpenShift(key, entry.Connection.PersonId) is not null)
            {
                throw new BusinessException(T("Du hast an dieser Verkaufsliste schon eine Schicht offen.", "You already have an open shift at this sale list."));
            }

            var shift = new Shift
            {
                Id = Guid.NewGuid(),
                ListId = key.ListId,
                Seller = entry.Connection.Person,
                OpeningCents = opening,
                OpenedAt = Moments.Clean(AppClock.UtcNow),
            };
            store.SaveShift(key.ConnectionId, shift);
            ListService.Enqueue(store, entry.Connection, OutboxKind.ShiftOpen, key.ListId, shift.Id, shift);
            return StateOf(store, key.ConnectionId, shift);
        });
        SyncService.Kick(key.ConnectionId);
        return state;
    }

    /// <summary>Closes the person's shift with the cash that was counted (as typed) and, if they like, a name.</summary>
    public static ShiftState Close(Guid connectionId, Guid shiftId, string countedCash, string? name = null)
    {
        var clean = Limits.CleanName(name);
        if (clean.Length > Limits.ShiftName)
        {
            throw new BusinessException(F("Der Name ist zu lang (höchstens {0} Zeichen).", "The name is too long (at most {0} characters).", Limits.ShiftName), nameof(Shift.Name));
        }

        var state = Change(store =>
        {
            var connection = store.FindConnection(connectionId) ?? throw UnknownList();
            var shift = store.FindShift(connectionId, shiftId) ?? throw new BusinessException(T("Diese Schicht gibt es nicht mehr.", "This shift no longer exists."));
            if (shift.Seller.Id != connection.PersonId)
            {
                throw new BusinessException(T("Eine Schicht schließt, wer sie geöffnet hat.", "A shift is closed by the person who opened it."));
            }

            if (shift.ClosedAt is not null)
            {
                throw new BusinessException(T("Diese Schicht ist schon geschlossen.", "This shift is closed already."));
            }

            var currency = Currencies.Of(store.FindList(new ListKey(connectionId, shift.ListId))?.Currency);
            var counted = ReadCash(countedCash, currency, nameof(Shift.CountedCents));
            var now = Moments.Clean(AppClock.UtcNow);
            var closed = shift with { CountedCents = counted, Name = clean.Length == 0 ? null : clean, ClosedAt = now > shift.OpenedAt ? now : shift.OpenedAt };
            store.SaveShift(connectionId, closed);
            ListService.Enqueue(store, connection, OutboxKind.ShiftClose, closed.ListId, closed.Id, closed);
            return StateOf(store, connectionId, closed);
        });
        SyncService.Kick(connectionId);
        return state;
    }

    internal static ShiftState StateOf(StoreSession store, Guid connectionId, Shift shift) => new(shift, ShiftRow.Of(shift, store.SalesOfShift(connectionId, shift.Id)));

    /// <summary>An amount of cash as typed: not negative.</summary>
    private static long ReadCash(string text, Currency currency, string field) => Money.TryParse(text, currency, Limits.MaxCashCents, out var cents)
        ? cents
        : throw new BusinessException(string.IsNullOrWhiteSpace(text) ? T("Bitte einen Betrag angeben (0, wenn die Kasse leer ist).", "Please enter an amount (0 when the drawer is empty).")
            : F("Das ist kein Betrag. So geht es: {0}", "That is not an amount. Like this: {0}", Money.Plain(150 * currency.Unit, currency, CoreLanguage.Code)), field);

    private static T Change<T>(Func<StoreSession, T> change)
    {
        var result = TapSaleStore.Write(change);
        DataEvents.Raise(DataChange.Sales);
        return result;
    }

    private static BusinessException UnknownList() => new(T("Diese Verkaufsliste gibt es nicht mehr.", "This sale list no longer exists."));
}
