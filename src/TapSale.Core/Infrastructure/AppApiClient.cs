using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using MatCloud.Contract;
using TapSale.Core.Models;
using ApiError = TapSale.Domain.Records.ApiError;

namespace TapSale.Core.Infrastructure;

/// <summary>The start of the sign-in of this computer in the browser: the code the person compares and the page where they confirm it.</summary>
public sealed record DeviceSignIn(string DeviceCode, string UserCode, string VerificationUrl, int Interval, int ExpiresIn);

/// <summary>What the sign-in gave once the person allowed it: the token of this computer and whose it is.</summary>
public sealed record DeviceToken(string Token, string? AccountName);

/// <summary>
/// The calls of TapSale's app API (TapSale docs/APP-API.md): the same ones at an own server (<c>/api/apps/v1</c>) and in MatCloud
/// (<c>/api/v1/tapsale</c>, with MatCloud's protocol header). One instance per connection and token. Every failure is an <see cref="ApiException"/> that
/// says whether the call may be sent again.
/// </summary>
internal sealed class AppApiClient : IDisposable
{
    public const string ServerBase = "api/apps/v1/";
    public const string CloudBase = "api/v1/tapsale/";

    /// <summary>The id servers know this app by (<c>device/start</c>).</summary>
    public const string ClientId = "tapsale";

    public const int WaitSeconds = 25;

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan TransferTimeout = TimeSpan.FromMinutes(5);

    /// <summary>The sign-in's own bodies; the records have <see cref="RecordFormat.Options"/>.</summary>
    private static readonly JsonSerializerOptions SignInJson = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private readonly HttpClient _http;
    private readonly string _host;

    private AppApiClient(ConnectionKind kind, string serverUrl, string? token)
    {
        _http = new HttpClient(HandlerForTests?.Invoke() ?? new HttpClientHandler { UseCookies = false }, disposeHandler: HandlerForTests is null)
        {
            BaseAddress = new Uri(serverUrl.TrimEnd('/') + "/" + (kind == ConnectionKind.MatCloud ? CloudBase : ServerBase)),
            Timeout = Timeout.InfiniteTimeSpan,
        };
        _host = new Uri(serverUrl).Authority;
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        _http.DefaultRequestHeaders.AcceptLanguage.ParseAdd(CoreLanguage.Code);
        if (kind == ConnectionKind.MatCloud)
        {
            _http.DefaultRequestHeaders.Add(CloudContract.ProtocolHeader, CloudContract.ProtocolVersion.ToString(CultureInfo.InvariantCulture));
        }

        if (!string.IsNullOrEmpty(token))
        {
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
    }

    /// <summary>Tests answer in place of the hosts (also of MatCloud's sign-in).</summary>
    internal static Func<HttpMessageHandler>? HandlerForTests { get; set; }

    /// <summary>"TapSale/0.1.42-20261115 (Windows)": the host shows the version with the device.</summary>
    public static string UserAgent => $"TapSale/{Token(AppInfo.Version)} ({Token(AppInfo.PlatformName)})";

    public static AppApiClient Create(ConnectionKind kind, string serverUrl, string? token) => new(kind, serverUrl, token);

    public void Dispose() => _http.Dispose();

    // ---- Device sign-in (own server only) --------------------------------------------------------------------------

    public async Task<DeviceSignIn> StartSignInAsync(string deviceName, CancellationToken ct)
    {
        using var response = await SendRawAsync(HttpMethod.Post, "device/start", JsonContent.Create(new { client = ClientId, deviceName }, options: SignInJson), RequestTimeout, ct);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
        {
            throw new ApiException(ApiFailure.NotAvailable, F("Unter {0} antwortet kein TapSale, das Apps anmeldet – der Server braucht ein Update, oder es ist die falsche Adresse.",
                "No TapSale that signs in apps answers at {0} – the server needs an update, or the address is wrong.", _host), response.StatusCode);
        }

        await EnsureSuccessAsync(response, ct);
        var start = await ReadAsync<DeviceSignIn>(response, SignInJson, ct);
        return string.IsNullOrEmpty(start.DeviceCode) || string.IsNullOrEmpty(start.VerificationUrl) ? throw NotTapSale() : start;
    }

    /// <summary>The token once the person allowed it; null while it waits (428) or the server asks for patience (429).</summary>
    public async Task<DeviceToken?> PollSignInAsync(string deviceCode, CancellationToken ct)
    {
        using var response = await SendRawAsync(HttpMethod.Post, "device/poll", JsonContent.Create(new { deviceCode }, options: SignInJson), RequestTimeout, ct);
        if (response.StatusCode is HttpStatusCode.PreconditionRequired or HttpStatusCode.TooManyRequests)
        {
            return null;
        }

        await EnsureSuccessAsync(response, ct);
        var token = await ReadAsync<DeviceToken>(response, SignInJson, ct);
        return string.IsNullOrEmpty(token.Token) ? throw NotTapSale() : token;
    }

    public Task SignOutAsync(CancellationToken ct) => SendAsync(HttpMethod.Post, "device/logout", null, ct);

    // ---- The person and their lists --------------------------------------------------------------------------------

    public Task<MeAnswer> MeAsync(CancellationToken ct) => GetAsync<MeAnswer>("me", ct, me => me.Id is { Length: > 0 });

    /// <summary>Every list the person sees, or null when nothing changed since <paramref name="state"/> (304).</summary>
    public async Task<ListsAnswer?> ListsAsync(string state, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "lists");
        if (state.Length > 0)
        {
            request.Headers.TryAddWithoutValidation("If-None-Match", $"\"{state}\"");
        }

        using var response = await SendRawAsync(request, RequestTimeout, ct);
        if (response.StatusCode == HttpStatusCode.NotModified)
        {
            return null;
        }

        await EnsureSuccessAsync(response, ct);
        // without a state it is not TapSale's: nobody may take "no lists" from it, that would remove them here
        return await ReadAsync<ListsAnswer>(response, RecordFormat.Options, ct, lists => lists is { State.Length: > 0, Lists: not null });
    }

    /// <summary>Returns as soon as the state is another one than <paramref name="state"/>, at the latest after <see cref="WaitSeconds"/>.</summary>
    public async Task<string> WaitAsync(string state, CancellationToken ct)
    {
        using var response = await SendRawAsync(HttpMethod.Get, $"wait?state={Uri.EscapeDataString(state)}&timeout={WaitSeconds}", null, TimeSpan.FromSeconds(WaitSeconds + 20), ct);
        await EnsureSuccessAsync(response, ct);
        return (await ReadAsync<WaitAnswer>(response, RecordFormat.Options, ct)).State;
    }

    public Task<SaleList> PutListAsync(Guid id, ListInput input, CancellationToken ct) => SendAsync<SaleList>(HttpMethod.Put, $"lists/{id}", Json(input), ct, list => list.Id == id);

    public Task DeleteListAsync(Guid id, bool withSales, CancellationToken ct) => SendAsync(HttpMethod.Delete, $"lists/{id}{(withSales ? "?sales=true" : "")}", null, ct);

    public Task PutCategoryAsync(Guid list, Category category, CancellationToken ct) =>
        SendAsync<Category>(HttpMethod.Put, $"lists/{list}/categories/{category.Id}", Json(category), ct, saved => saved.Id == category.Id);

    public Task DeleteCategoryAsync(Guid list, Guid id, CancellationToken ct) => SendAsync(HttpMethod.Delete, $"lists/{list}/categories/{id}", null, ct);

    public Task PutProductAsync(Guid list, Product product, CancellationToken ct) =>
        SendAsync<Product>(HttpMethod.Put, $"lists/{list}/products/{product.Id}", Json(product), ct, saved => saved.Id == product.Id);

    public Task DeleteProductAsync(Guid list, Guid id, CancellationToken ct) => SendAsync(HttpMethod.Delete, $"lists/{list}/products/{id}", null, ct);

    public Task PutOrderAsync(Guid list, OrderInput order, CancellationToken ct) => SendAsync(HttpMethod.Put, $"lists/{list}/order", Json(order), ct);

    // ---- Pictures --------------------------------------------------------------------------------------------------

    public async Task<Product> PutImageAsync(Guid list, Guid product, byte[] bytes, string contentType, CancellationToken ct)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        using var response = await SendRawAsync(HttpMethod.Put, $"lists/{list}/products/{product}/image", content, TransferTimeout, ct);
        await EnsureSuccessAsync(response, ct);
        return await ReadAsync<Product>(response, RecordFormat.Options, ct, saved => saved.Id == product);
    }

    public Task DeleteImageAsync(Guid list, Guid product, CancellationToken ct) =>
        SendAsync<Product>(HttpMethod.Delete, $"lists/{list}/products/{product}/image", null, ct, saved => saved.Id == product);

    public async Task<byte[]> ImageAsync(Guid id, CancellationToken ct)
    {
        using var response = await SendRawAsync(HttpMethod.Get, $"images/{id}", null, TransferTimeout, ct);
        await EnsureSuccessAsync(response, ct);
        return await response.Content.ReadAsByteArrayAsync(ct);
    }

    // ---- Sales and shifts ------------------------------------------------------------------------------------------

    public Task<SalesAnswer> PostSalesAsync(SalesInput input, CancellationToken ct) => SendAsync<SalesAnswer>(HttpMethod.Post, "sales", Json(input), ct, answer => answer.Results is not null);

    public Task<Sale> CancelSaleAsync(Guid saleId, CancelInput input, CancellationToken ct) =>
        SendAsync<Sale>(HttpMethod.Post, $"sales/{saleId}/cancel", Json(input), ct, cancellation => cancellation.Id == input.Id);

    public Task<Shift> PutShiftAsync(Guid id, ShiftInput input, CancellationToken ct) => SendAsync<Shift>(HttpMethod.Put, $"shifts/{id}", Json(input), ct, shift => shift.Id == id);

    public Task<Shift> CloseShiftAsync(Guid id, ShiftCloseInput input, CancellationToken ct) =>
        SendAsync<Shift>(HttpMethod.Post, $"shifts/{id}/close", Json(input), ct, shift => shift.Id == id);

    /// <summary>An order is begun at the security device of its list.</summary>
    public Task<FiscalAnswer> BeginOrderAsync(Guid id, FiscalStartInput input, CancellationToken ct) => SendAsync<FiscalAnswer>(HttpMethod.Post, $"tse/{id}/start", Json(input), ct, answer => answer.Id == id);

    public Task<FiscalAnswer> AbortOrderAsync(Guid id, FiscalAbortInput input, CancellationToken ct) => SendAsync<FiscalAnswer>(HttpMethod.Post, $"tse/{id}/abort", Json(input), ct, answer => answer.Id == id);

    public Task<FeedAnswer> FeedAsync(Guid list, long after, CancellationToken ct) => GetAsync<FeedAnswer>($"lists/{list}/feed?after={after}&limit=500", ct);

    // ---- People ----------------------------------------------------------------------------------------------------

    public Task<List<ListMember>> MembersAsync(Guid list, CancellationToken ct) => GetAsync<List<ListMember>>($"lists/{list}/members", ct);

    public Task<ListMember> AddMemberAsync(Guid list, MemberInput input, CancellationToken ct) => SendAsync<ListMember>(HttpMethod.Post, $"lists/{list}/members", Json(input), ct);

    public Task<ListMember> SetRoleAsync(Guid list, string person, ListRole role, CancellationToken ct) =>
        SendAsync<ListMember>(HttpMethod.Put, $"lists/{list}/members/{Uri.EscapeDataString(person)}", Json(new MemberInput { Role = role }), ct);

    public Task RemoveMemberAsync(Guid list, string person, CancellationToken ct) =>
        SendAsync(HttpMethod.Delete, $"lists/{list}/members/{Uri.EscapeDataString(person)}", null, ct);

    // ---- Requests --------------------------------------------------------------------------------------------------

    private static JsonContent Json<T>(T body) => JsonContent.Create(body, options: RecordFormat.Options);

    private Task<T> GetAsync<T>(string path, CancellationToken ct, Func<T, bool>? isAnswer = null) => SendAsync(HttpMethod.Get, path, null, ct, isAnswer);

    /// <param name="isAnswer">What makes the body the answer to this call (the record has the id that was sent); anything else is not TapSale's.</param>
    private async Task<T> SendAsync<T>(HttpMethod method, string path, HttpContent? content, CancellationToken ct, Func<T, bool>? isAnswer = null)
    {
        using var response = await SendRawAsync(method, path, content, RequestTimeout, ct);
        await EnsureSuccessAsync(response, ct);
        return await ReadAsync(response, RecordFormat.Options, ct, isAnswer);
    }

    /// <summary>A call whose answer has no body (204). A page in its place – the sign-in of a hotel's network – is no answer of TapSale.</summary>
    private async Task SendAsync(HttpMethod method, string path, HttpContent? content, CancellationToken ct)
    {
        using var response = await SendRawAsync(method, path, content, RequestTimeout, ct);
        await EnsureSuccessAsync(response, ct);
        var body = await response.Content.ReadAsByteArrayAsync(ct);
        if (body.Length > 0 && !IsJson(body))
        {
            throw NotTapSale();
        }
    }

    private static bool IsJson(byte[] body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private async Task<HttpResponseMessage> SendRawAsync(HttpMethod method, string path, HttpContent? content, TimeSpan timeout, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };
        return await SendRawAsync(request, timeout, ct);
    }

    private async Task<HttpResponseMessage> SendRawAsync(HttpRequestMessage request, TimeSpan timeout, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try
        {
            // the whole body is read under the same limit: a connection that dies in the middle of an answer is "not reachable" too
            return await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, limit.Token);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or IOException)
        {
            throw new ApiException(ApiFailure.Unreachable, F("{0} ist nicht erreichbar.", "{0} cannot be reached.", _host), inner: exception);
        }
    }

    private async Task<T> ReadAsync<T>(HttpResponseMessage response, JsonSerializerOptions options, CancellationToken ct, Func<T, bool>? isAnswer = null)
    {
        T? answer;
        try
        {
            answer = await response.Content.ReadFromJsonAsync<T>(options, ct);
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException or InvalidOperationException)
        {
            throw NotTapSale(exception);
        }

        return answer is not null && isAnswer?.Invoke(answer) != false ? answer : throw NotTapSale();
    }

    /// <summary>A failure as the outbox and the person need it: what to do with the call, and the sentence of the host (or ours).</summary>
    private async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        ApiError? error = null;
        try
        {
            error = await response.Content.ReadFromJsonAsync<ApiError>(RecordFormat.Options, ct);
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException or InvalidOperationException)
        {
            // not a body of TapSale (a proxy, MatCloud's guard): the status decides
        }

        var status = response.StatusCode;
        if (status < HttpStatusCode.BadRequest)
        {
            // a redirect that cannot be followed, to the sign-in page of a network for example: TapSale never answers so
            throw NotTapSale();
        }

        var code = error?.Error ?? "";
        var failure = status switch
        {
            HttpStatusCode.Unauthorized => ApiFailure.SignedOut,
            HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests => ApiFailure.Later,
            >= HttpStatusCode.InternalServerError => ApiFailure.Later,
            _ when code.Length == 0 => ApiFailure.NotAvailable,
            _ => ApiFailure.Refused,
        };
        throw new ApiException(failure, error?.Message is { Length: > 0 } message ? message : MessageOf(status), status, code, error?.Field);
    }

    private string MessageOf(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Unauthorized => F("Du bist bei {0} abgemeldet. Bitte melde dich neu an.", "You are signed out of {0}. Please sign in again.", _host),
        HttpStatusCode.Forbidden => F("{0} erlaubt TapSale gerade nicht. Vielleicht ist die App dort ausgeschaltet.", "{0} does not allow TapSale at the moment. The app may be switched off there.", _host),
        HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed => F("{0} kennt TapSale noch nicht – der Server braucht ein Update.", "{0} does not know TapSale yet – the server needs an update.", _host),
        HttpStatusCode.TooManyRequests => F("{0} bittet um etwas Geduld.", "{0} asks for a little patience.", _host),
        HttpStatusCode.InsufficientStorage => F("Der Speicher deines Kontos bei {0} ist voll.", "The storage of your account at {0} is full.", _host),
        >= HttpStatusCode.InternalServerError => F("{0} hat gerade ein Problem ({1}).", "{0} has a problem at the moment ({1}).", _host, (int)status),
        _ => F("{0} hat die Anfrage abgelehnt ({1}).", "{0} refused the request ({1}).", _host, (int)status),
    };

    private ApiException NotTapSale(Exception? inner = null) => new(ApiFailure.Unreachable,
        F("{0} hat etwas geantwortet, das TapSale nicht lesen kann. Stimmt die Adresse?", "{0} answered something TapSale cannot read. Is the address right?", _host), inner: inner);

    /// <summary>Only what a User-Agent header allows (letters, digits, '.', '-', '_').</summary>
    private static string Token(string text)
    {
        var token = new string([.. text.Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '-')]).Trim('-');
        return token.Length > 0 ? token : "unknown";
    }
}
