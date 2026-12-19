namespace TapSale.Core.Models;

/// <summary>Where the lists of a connection live (Matthix.Apps docs/CONNECTIONS.md: Dieser Computer, MatCloud, Server).</summary>
public enum ConnectionKind
{
    /// <summary>"Dieser Computer": no account, nothing leaves it.</summary>
    Local = 0,

    /// <summary>The module of TapSale in MatCloud (<c>/api/v1/tapsale</c>).</summary>
    MatCloud = 1,

    /// <summary>An own TapSale server (<c>/api/apps/v1</c>).</summary>
    Server = 2,
}

/// <summary>
/// One place TapSale is connected to, with the person it is signed in as. Several at once; every list belongs to exactly one. The token is not in here
/// (<see cref="Infrastructure.TokenStore"/>).
/// </summary>
public sealed record Connection
{
    /// <summary>The address MatCloud is offered with; a person may type another one.</summary>
    public const string DefaultCloudUrl = "https://matcloud.info";

    /// <summary>The id of the person of the local connection: the records need one, nobody else ever sees it.</summary>
    public const string LocalPersonId = "local";

    public Guid Id { get; init; }

    public ConnectionKind Kind { get; init; }

    /// <summary>The address without a trailing slash; empty for <see cref="ConnectionKind.Local"/>.</summary>
    public string ServerUrl { get; init; } = "";

    /// <summary>The id the host knows the person by (<c>GET me</c>).</summary>
    public string PersonId { get; init; } = "";

    /// <summary>The name the sales carry; a person of the local connection types it.</summary>
    public string PersonName { get; init; } = "";

    public string Email { get; init; } = "";

    /// <summary>The IANA time zone of the person: a day of a report is a day there. Empty: this computer's.</summary>
    public string TimeZone { get; init; } = "";

    /// <summary>What the host can: <c>share</c>, <c>images</c>, <c>wait</c>, <c>currency</c>, <c>tax</c>, <c>barcode</c>, <c>receipt</c>, <c>tse</c>.</summary>
    public IReadOnlyList<string> Features { get; init; } = [];

    public int SalesPerBatch { get; init; } = Limits.SalesPerBatch;

    public long ImageBytes { get; init; } = Limits.ImageBytes;

    /// <summary>The host no longer knows this computer (401): the data and the outbox stay, the person signs in again.</summary>
    public bool IsSignedOut { get; init; }

    /// <summary>The state of the last <c>GET lists</c> (its ETag); empty: ask for everything.</summary>
    public string State { get; init; } = "";

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset? LastSync { get; init; }

    public bool IsLocal => Kind == ConnectionKind.Local;

    public bool Can(string feature) => Features.Contains(feature, StringComparer.Ordinal);

    /// <summary>A list here may have another currency than the euro; a server from before would make it one in euros without a word.</summary>
    public bool CanCurrency => IsLocal || Can("currency");

    /// <summary>
    /// What this version keeps of the host's records. Raise it with every new field of a list, a product or a sale: the version before dropped the field from what it kept, and
    /// the host answers "nothing new" to its state. Without reading everything again this one would take "never read" for "none" – and take it away with the next change.
    /// </summary>
    public const int CurrentReads = 4;

    /// <summary>The <see cref="CurrentReads"/> of the version that read the lists and sales here.</summary>
    public int Reads { get; init; }

    public bool IsOutdated => !IsLocal && Reads < CurrentReads;

    /// <summary>Whether a tax rate, a barcode and the texts of a receipt stay there: a server from before would forget them without a word.</summary>
    public bool CanTax => IsLocal || (Can("tax") && !IsOutdated);

    public bool CanBarcode => IsLocal || (Can("barcode") && !IsOutdated);

    public bool CanReceipt => IsLocal || (Can("receipt") && !IsOutdated);

    /// <summary>The person as the records name them.</summary>
    public PersonName Person => new() { Id = PersonId, Name = PersonName };

    /// <summary>The host of the address ("kasse.example.com", with the port when there is one).</summary>
    public string Host => Uri.TryCreate(ServerUrl, UriKind.Absolute, out var uri) ? uri.Authority : ServerUrl;

    /// <summary>The time zone the days of the reports and the history are counted in.</summary>
    public TimeZoneInfo Zone => TimeZone.Length == 0 ? TimeZoneInfo.Local : Days.Zone(TimeZone);
}

/// <summary>A list at its connection: two connections may know a list of the same id (one person signed in twice).</summary>
public readonly record struct ListKey(Guid ConnectionId, Guid ListId);

/// <summary>A list with the connection it belongs to, as the windows show it.</summary>
public sealed record ListEntry(Connection Connection, SaleList List)
{
    public ListKey Key => new(Connection.Id, List.Id);

    public string Name => List.Name;

    /// <summary>The currency of every amount of the list.</summary>
    public Currency Currency => Currencies.Of(List.Currency);

    /// <summary>Owner or manager: products, categories, name, archive, cancellations.</summary>
    public bool CanEdit => List.Role is ListRole.Owner or ListRole.Manager;

    /// <summary>Cancelling a sale is for the people who may change the list.</summary>
    public bool CanCancel => CanEdit;

    public bool IsOwner => List.Role == ListRole.Owner;

    /// <summary>Only an owner shares, and only where there are other people.</summary>
    public bool CanShare => IsOwner && !Connection.IsLocal && Connection.Can("share");

    /// <summary>The people of the list may be looked at by its owner and its managers.</summary>
    public bool CanSeeMembers => CanEdit && !Connection.IsLocal && Connection.Can("share");

    /// <summary>Its sales go through the certified security device (TSE) of its owner (<see cref="Business.FiscalTill"/>).</summary>
    public bool IsFiscal => List.Fiscal is not null;

    /// <summary>Somebody a list is shared with may leave it.</summary>
    public bool CanLeave => !IsOwner && !Connection.IsLocal;

    public bool CanSell => List.IsActive;
}
