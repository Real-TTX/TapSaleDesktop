using System.Net;

namespace TapSale.Core.Infrastructure;

/// <summary>What went wrong with a call, and so what becomes of it in the outbox.</summary>
public enum ApiFailure
{
    /// <summary>No network, no answer in time, an answer that is not TapSale's.</summary>
    Unreachable,

    /// <summary>401: the host no longer knows this computer.</summary>
    SignedOut,

    /// <summary>408, 429, 5xx, 507: later.</summary>
    Later,

    /// <summary>
    /// Any other 4xx without a code of TapSale: MatCloud's guard (the app is switched off), a proxy, another site at that address, or a host without this API.
    /// That is not yet an answer to the call; the outbox asks <c>GET me</c> whether TapSale is there at all (<c>OutboxSender</c>).
    /// </summary>
    NotAvailable,

    /// <summary>TapSale understood the call and did not take it, and says why (<see cref="ApiException.Code"/>): sending it again changes nothing.</summary>
    Refused,
}

/// <summary>A call of the app API failed; the message is for the person.</summary>
public sealed class ApiException(ApiFailure failure, string message, HttpStatusCode? status = null, string code = "", string? field = null, Exception? inner = null)
    : Exception(message, inner)
{
    public ApiFailure Failure { get; } = failure;

    public HttpStatusCode? Status { get; } = status;

    /// <summary>The code of the API ("shift_open"); empty when there was none.</summary>
    public string Code { get; } = code;

    public string? Field { get; } = field;

    /// <summary>The call itself was not decided: it may be sent again later (docs/APP-API.md "Errors").</summary>
    public bool KeepsCall => Failure != ApiFailure.Refused;
}
