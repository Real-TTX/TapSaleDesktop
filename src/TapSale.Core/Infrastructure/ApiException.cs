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

    /// <summary>403, 404 or 405 without a code of TapSale: the app is switched off there, or the host does not have this API yet. Nothing was decided about the call itself.</summary>
    NotAvailable,

    /// <summary>The host understood the call and did not take it: sending it again changes nothing.</summary>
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

    /// <summary>An outbox keeps the call and sends it again later (docs/APP-API.md "Errors"); only a refused one is taken out.</summary>
    public bool KeepsCall => Failure != ApiFailure.Refused;
}
