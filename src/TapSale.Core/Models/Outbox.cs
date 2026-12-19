namespace TapSale.Core.Models;

/// <summary>One call of the outbox of a connection. The names are stored: never rename one.</summary>
public enum OutboxKind
{
    ListPut = 0,
    ListDelete = 1,
    CategoryPut = 2,
    CategoryDelete = 3,
    ProductPut = 4,
    ProductDelete = 5,
    Order = 6,
    ImagePut = 7,
    ImageDelete = 8,
    ShiftOpen = 9,
    ShiftClose = 10,
    Sale = 11,
    Cancel = 12,

    /// <summary>An order that was begun at a security device (TSE) and given up.</summary>
    OrderAbort = 13,
}

/// <summary>
/// A call that waits to be sent. <see cref="Sequence"/> is the order things happened in on this computer; the calls of a connection go out in it.
/// <see cref="Json"/> is the body (a sale: the whole sale, so a refused one can be shown and exported).
/// </summary>
public sealed record OutboxEntry(long Sequence, Guid ConnectionId, OutboxKind Kind, Guid ListId, Guid RecordId, string Json, DateTimeOffset CreatedAt)
{
    /// <summary>A call that changes the list itself (its name, categories, products, pictures): until it is sent, what is here is newer than the host's.</summary>
    public bool IsCatalogue => Kind <= OutboxKind.ImageDelete;
}

/// <summary>
/// Something the host did not take ("Nicht übertragen"), with its reason. A sale stays here until the person sends it again or removes it themselves;
/// any other call is a note about what was not applied.
/// </summary>
public sealed record RefusedEntry
{
    public Guid ConnectionId { get; init; }

    /// <summary>The id of the sale (or of the record the call was about).</summary>
    public Guid Id { get; init; }

    public OutboxKind Kind { get; init; }

    public Guid ListId { get; init; }

    /// <summary>The name of the list when it was refused: the list may be gone.</summary>
    public string ListName { get; init; } = "";

    /// <summary>The currency of the list (ISO 4217), for the amounts of the sale; an entry from before there was a choice is in euros.</summary>
    public string Currency { get; init; } = Currencies.Default;

    /// <summary>The code of the host (<see cref="SaleErrors"/>).</summary>
    public string Error { get; init; } = "";

    /// <summary>The reason in a sentence.</summary>
    public string Message { get; init; } = "";

    public DateTimeOffset RefusedAt { get; init; }

    /// <summary>The sale with its lines; null for another call.</summary>
    public Sale? Sale { get; init; }

    /// <summary>What another call was about ("Produkt „Cola“").</summary>
    public string Subject { get; init; } = "";

    public bool IsSale => Sale is not null;
}
