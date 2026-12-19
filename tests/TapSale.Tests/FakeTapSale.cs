using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MatCloud.Contract;
using TapSale.Core.Infrastructure;
using TapSale.Core.Models;

namespace TapSale.Tests;

/// <summary>The network of a test: every host by its address. An address nobody answers at is a network failure.</summary>
internal sealed class FakeNetwork : HttpMessageHandler
{
    private readonly Dictionary<string, FakeTapSale> _hosts = [];

    public FakeTapSale Add(FakeTapSale host)
    {
        _hosts[new Uri(host.Url).Authority] = host;
        return host;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        _hosts.TryGetValue(request.RequestUri!.Authority, out var host)
            ? host.AnswerAsync(request, cancellationToken)
            : throw new HttpRequestException("No such host is known.");
}

/// <summary>
/// TapSale's app API in memory (TapSale docs/APP-API.md), as an own server (<c>/api/apps/v1</c> with its device sign-in) or as the module of MatCloud
/// (<c>/api/v1/tapsale</c> with MatCloud's sign-in and protocol header). The rules of sales and shifts are the domain's, like at the real server.
/// </summary>
internal sealed class FakeTapSale(string url, ConnectionKind kind = ConnectionKind.Server)
{
    public sealed record Person(string Id, string Name, string Email);

    private sealed class ListData
    {
        public required SaleList List { get; set; }

        public required Person Owner { get; init; }

        public Dictionary<string, ListRole> Members { get; } = [];

        public Dictionary<Guid, ProductVersion> Versions { get; } = [];

        public List<Sale> Sales { get; } = [];

        public List<Shift> Shifts { get; } = [];
    }

    private sealed class SignIn(string code, string deviceName)
    {
        public string Code { get; } = code;

        public string DeviceName { get; } = deviceName;

        public Person? AllowedBy { get; set; }

        public bool IsDenied { get; set; }

        public bool IsExpired { get; set; }
    }

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Person> _tokens = [];
    private readonly Dictionary<string, SignIn> _signIns = [];
    private readonly Dictionary<Guid, ListData> _lists = [];
    private readonly Dictionary<Guid, (Guid List, byte[] Bytes)> _images = [];
    private int _state = 1;
    private int _signInCount;

    public const string GuardMessage = "TapSale ist für dein Konto ausgeschaltet.";

    public static Person Anna { get; } = new("p-anna", "Anna Berger", "anna@example.com");

    public static Person Ben { get; } = new("p-ben", "Ben Koch", "ben@example.com");

    public string Url { get; } = url;

    public List<Person> People { get; } = [Anna, Ben];

    /// <summary>Every request as "METHOD path" without the base, in the order it came.</summary>
    public List<string> Requests { get; } = [];

    /// <summary>The sizes of the batches of <c>POST sales</c>.</summary>
    public List<int> Batches { get; } = [];

    /// <summary>The user agents and languages of the requests.</summary>
    public List<string> UserAgents { get; } = [];

    // ---- What a test switches ------------------------------------------------------------------------------------

    /// <summary>No network.</summary>
    public bool IsOffline { get; set; }

    /// <summary>Every call answers this (503, 429 …); null: normal.</summary>
    public HttpStatusCode? Fails { get; set; }

    /// <summary>The app is switched off (MatCloud's guard says so in a sentence, without a code), or a proxy answers: no call reaches TapSale.</summary>
    public HttpStatusCode? FailsWithoutBody { get; set; }

    /// <summary>The host does what it is asked, but the answer to the next call that starts with this ("POST sales") is lost.</summary>
    public string? LosesAnswerOf { get; set; }

    /// <summary>The next call that starts with this ("PUT lists/") is refused with a code.</summary>
    public (string Call, HttpStatusCode Status, string Code)? Refuses { get; set; }

    /// <summary>Calls that match (a pattern: "^PUT shifts/") are stopped before TapSale sees them, with a status that has no code; the others reach it.</summary>
    public (string Calls, HttpStatusCode Status)? Blocks { get; set; }

    /// <summary>Calls that match get this in place of TapSale's answer, and TapSale does not see them: the page of a hotel's network, a redirect to it.</summary>
    public (string Calls, HttpStatusCode Status, string Body)? Answers { get; set; }

    /// <summary>What the person does here while the host answers a call ("GET lists").</summary>
    public Action<string>? Meanwhile { get; set; }

    /// <summary>An older server without the device sign-in.</summary>
    public bool HasNoSignIn { get; set; }

    public List<string> Features { get; } = ["share", "images", "wait", "currency", "tax", "barcode", "receipt", "tse"];

    // ---- The security device (TSE) of a list ------------------------------------------------------------------------

    /// <summary>The host is there, the device is not: what is sold is recorded without a signature.</summary>
    public bool IsDeviceAway { get; set; }

    /// <summary>So long the host takes for an answer to POST sales.</summary>
    public TimeSpan SalesTime { get; set; }

    /// <summary>The orders the device knows, with the one that was given up (its lines) or sold (null).</summary>
    public Dictionary<Guid, IReadOnlyList<SaleLineInput>?> Orders { get; } = [];

    /// <summary>The bodies of sales, cancellations and shifts as they came.</summary>
    public List<object> Bodies { get; } = [];

    private readonly Dictionary<Guid, int> _receipts = [];
    private long _transactions;

    /// <summary>The owner switches the device on in the browser (null: off).</summary>
    public void Protect(Guid list, FiscalSeller? seller)
    {
        lock (_gate)
        {
            _lists[list].List = _lists[list].List with { Fiscal = seller };
            Touch(_lists[list]);
        }
    }

    public static FiscalSeller Club { get; } = new() { Name = "TSV Musterstadt e. V.", Street = "Am Sportplatz 1", PostalCode = "12345", City = "Musterstadt", TaxNumber = "12/345/67890", ExemptNote = "Steuerfrei nach § 19 UStG", IsTest = true };

    private FiscalStamp? Sign(ListData data, Guid? till, Guid id, string? error, DateTimeOffset at)
    {
        if (data.List.Fiscal is null)
        {
            return null;
        }

        var problem = error ?? (IsDeviceAway ? "Keine Verbindung zur TSE" : null);
        var serial = $"TAPSALE-{(till ?? Guid.Empty).ToString("N")[..12].ToUpperInvariant()}";
        var number = _receipts[till ?? Guid.Empty] = _receipts.GetValueOrDefault(till ?? Guid.Empty) + 1;
        Orders[id] = null;
        var stamp = new FiscalStamp { Till = serial, Number = number, Device = new string('a', 64), Start = at, End = at, IsTest = true, Error = problem };
        if (problem is null)
        {
            var transaction = ++_transactions;
            stamp = stamp with { Transaction = transaction, Counter = transaction * 2, Signature = Convert.ToBase64String(new byte[96]) };
            stamp.Code = FiscalRules.Code(serial, "Beleg^0.00_0.00_0.00_0.00_0.00^", transaction, transaction * 2, at, at, "ecdsa-plain-SHA256", "unixTime", stamp.Signature!, new string('K', 124));
        }

        return stamp;
    }

    private HttpResponseMessage Order(Person person, Guid id, string what, byte[] body)
    {
        var (list, till) = what == "start" ? Read<FiscalStartInput>(body) is var start ? (start.ListId, start.TillId) : default : Read<FiscalAbortInput>(body) is var abort ? (abort.ListId, abort.TillId) : default;
        if (!_lists.TryGetValue(list, out var data) || RoleOf(data, person) is null)
        {
            return NotFound();
        }

        if (data.List.Fiscal is null)
        {
            return Error(HttpStatusCode.Conflict, "no_tse", "Diese Verkaufsliste hat keine TSE.");
        }

        if (what == "abort")
        {
            var input = Read<FiscalAbortInput>(body);
            Bodies.Add(input);
            var stamp = Sign(data, till, id, null, input.EndedAt);
            Orders[id] = input.Lines;
            return Ok(new FiscalAnswer { Id = id, Fiscal = stamp });
        }

        Orders[id] = [];
        return Ok(new FiscalAnswer { Id = id, Fiscal = new FiscalStamp { Till = $"TAPSALE-{till.ToString("N")[..12].ToUpperInvariant()}", IsTest = true, Transaction = IsDeviceAway ? null : 99, Error = IsDeviceAway ? "Keine Verbindung zur TSE" : null } });
    }

    public TimeSpan WaitTime { get; set; } = TimeSpan.FromMilliseconds(150);

    // ---- What a test looks at ------------------------------------------------------------------------------------

    public IReadOnlyList<SaleList> Lists
    {
        get
        {
            lock (_gate)
            {
                return [.. _lists.Values.Select(data => data.List)];
            }
        }
    }

    public IReadOnlyList<Sale> SalesOf(Guid list)
    {
        lock (_gate)
        {
            return _lists.TryGetValue(list, out var data) ? [.. data.Sales] : [];
        }
    }

    public IReadOnlyList<Shift> ShiftsOf(Guid list)
    {
        lock (_gate)
        {
            return _lists.TryGetValue(list, out var data) ? [.. data.Shifts] : [];
        }
    }

    public IReadOnlyCollection<ProductVersion> VersionsOf(Guid list)
    {
        lock (_gate)
        {
            return [.. _lists[list].Versions.Values];
        }
    }

    public int ImageCount => _images.Count;

    /// <summary>The code of the sign-in started last; null when none waits.</summary>
    public string? LastCode
    {
        get
        {
            lock (_gate)
            {
                return _signIns.Values.LastOrDefault()?.Code;
            }
        }
    }

    public string? LastDeviceName
    {
        get
        {
            lock (_gate)
            {
                return _signIns.Values.LastOrDefault()?.DeviceName;
            }
        }
    }

    // ---- What other people do at the host --------------------------------------------------------------------------

    /// <summary>The person confirms the code in the browser.</summary>
    public void Allow(string code, Person person) => ChangeSignIn(code, signIn => signIn.AllowedBy = person);

    public void Deny(string code) => ChangeSignIn(code, signIn => signIn.IsDenied = true);

    public void Expire(string code) => ChangeSignIn(code, signIn => signIn.IsExpired = true);

    /// <summary>MatLauncher asked for a sign-in of TapSale that is confirmed already; returns what it leaves for the app.</summary>
    public string LeaveHandoff(Person person)
    {
        lock (_gate)
        {
            _signIns["handoff"] = new SignIn("HAND-OVER", "PC") { AllowedBy = person };
            return "handoff";
        }
    }

    /// <summary>A token of a person without the browser (a test that is not about the sign-in).</summary>
    public string TokenFor(Person person)
    {
        lock (_gate)
        {
            var token = $"tps_{Guid.NewGuid():N}";
            _tokens[token] = person;
            return token;
        }
    }

    /// <summary>Every device was removed in the browser.</summary>
    public void ForgetTokens()
    {
        lock (_gate)
        {
            _tokens.Clear();
        }
    }

    /// <summary>Somebody shares a list, or changes a role (null: takes it back).</summary>
    public void Share(Guid list, Person person, ListRole? role)
    {
        lock (_gate)
        {
            var data = _lists[list];
            data.Members.Remove(person.Id);
            if (role is { } given)
            {
                data.Members[person.Id] = given;
            }

            Touch(data);
        }
    }

    /// <summary>The owner chooses another currency at the host (another device).</summary>
    public void ChangeCurrency(Guid list, string currency)
    {
        lock (_gate)
        {
            _lists[list].List = _lists[list].List with { Currency = currency };
            Touch(_lists[list]);
        }
    }

    /// <summary>A manager changes a product at the host (another device).</summary>
    public void ChangeProduct(Guid list, Guid product, Func<Product, Product> change)
    {
        lock (_gate)
        {
            var data = _lists[list];
            var changed = change(data.List.Products.First(existing => existing.Id == product));
            data.Versions[changed.VersionId] = changed.Version();
            data.List = data.List with { Products = [.. data.List.Products.Select(existing => existing.Id == product ? changed : existing)] };
            Touch(data);
        }
    }

    /// <summary>Another till sells.</summary>
    public Sale Sell(Guid list, Person person, DateTimeOffset at, params (Guid Product, int Quantity)[] lines)
    {
        lock (_gate)
        {
            var data = _lists[list];
            var input = new SaleInput
            {
                Id = Guid.NewGuid(),
                ListId = list,
                SoldAt = at,
                Lines = [.. lines.Select(line => new SaleLineInput { ProductId = line.Product, VersionId = data.List.Products.First(product => product.Id == line.Product).VersionId, Quantity = line.Quantity })],
            };
            input.TotalCents = input.Lines.Sum(line => SaleRules.LineTotal(data.Versions[line.VersionId].Kind, data.Versions[line.VersionId].PriceCents, line.Quantity));
            input.TenderedCents = input.TotalCents > 0 ? input.TotalCents : null;
            var result = Take(person, input, "Handy");
            return result.State == SaleState.Accepted ? data.Sales[^1] : throw new InvalidOperationException(result.Error);
        }
    }

    // ---- The API ---------------------------------------------------------------------------------------------------

    public async Task<HttpResponseMessage> AnswerAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (IsOffline)
        {
            throw new HttpRequestException("The network cannot be reached.");
        }

        var path = request.RequestUri!.PathAndQuery.TrimStart('/');
        var @base = kind == ConnectionKind.MatCloud ? "api/v1/tapsale/" : "api/apps/v1/";
        var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        if (kind == ConnectionKind.MatCloud && path.StartsWith("api/v1/devices/", StringComparison.Ordinal))
        {
            return AnswerCloudSignIn(path, request, body);
        }

        if (!path.StartsWith(@base, StringComparison.Ordinal))
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        path = path[@base.Length..];
        var call = $"{request.Method} {path}";
        lock (_gate)
        {
            Requests.Add(call);
            UserAgents.Add(request.Headers.UserAgent.ToString());
        }

        if (kind == ConnectionKind.MatCloud && !request.Headers.Contains(CloudContract.ProtocolHeader))
        {
            return Error(HttpStatusCode.BadRequest, "protocol", "The header X-MatCloud-Protocol is missing.");
        }

        if (FailsWithoutBody is { } bare)
        {
            return WithoutCode(bare);
        }

        if (Blocks is { } block && Regex.IsMatch(call, block.Calls))
        {
            return WithoutCode(block.Status);
        }

        if (Answers is { } page && Regex.IsMatch(call, page.Calls))
        {
            Meanwhile?.Invoke(call);
            return new HttpResponseMessage(page.Status) { Content = new StringContent(page.Body, Encoding.UTF8, page.Body.StartsWith('{') ? "application/json" : "text/html") };
        }

        if (Fails is { } status)
        {
            return Error(status, "unavailable", "Gerade nicht.");
        }

        if (Refuses is { } refusal && call.StartsWith(refusal.Call, StringComparison.Ordinal))
        {
            Refuses = null;
            return Error(refusal.Status, refusal.Code, $"Abgelehnt: {refusal.Code}");
        }

        if (kind == ConnectionKind.Server && path.StartsWith("device/", StringComparison.Ordinal) && path != "device/logout")
        {
            return AnswerSignIn(path, body);
        }

        Person? person;
        lock (_gate)
        {
            person = request.Headers.Authorization is { Scheme: "Bearer", Parameter: { } token } ? _tokens.GetValueOrDefault(token) : null;
        }

        if (person is null)
        {
            return Error(HttpStatusCode.Unauthorized, "unauthorized", "Bitte neu anmelden.");
        }

        if (path.StartsWith("wait", StringComparison.Ordinal))
        {
            return await WaitAsync(request.RequestUri, cancellationToken);
        }

        HttpResponseMessage answer;
        if (path == "sales" && SalesTime > TimeSpan.Zero)
        {
            await Task.Delay(SalesTime, cancellationToken);
        }

        lock (_gate)
        {
            answer = Answer(request, path, body, person);
        }

        Meanwhile?.Invoke(call);
        if (LosesAnswerOf is { } lost && call.StartsWith(lost, StringComparison.Ordinal))
        {
            LosesAnswerOf = null;
            throw new HttpRequestException("The connection was closed.");
        }

        return answer;
    }

    private HttpResponseMessage Answer(HttpRequestMessage request, string path, byte[] body, Person person)
    {
        var parts = path.Split('?')[0].Split('/');
        var method = request.Method.Method;
        switch (parts[0])
        {
            case "device" when parts[1] == "logout":
                foreach (var token in _tokens.Where(pair => pair.Key == request.Headers.Authorization?.Parameter).Select(pair => pair.Key).ToList())
                {
                    _tokens.Remove(token);
                }

                return new HttpResponseMessage(HttpStatusCode.NoContent);
            case "me":
                return Ok(new MeAnswer
                {
                    Id = person.Id,
                    Name = person.Name,
                    Email = person.Email,
                    Language = "de",
                    TimeZone = "Europe/Berlin",
                    Server = kind == ConnectionKind.MatCloud ? "matcloud" : "tapsale",
                    Version = "1.0.0",
                    Features = [.. Features],
                });
            case "images":
                return Guid.TryParse(parts[1], out var image) && _images.TryGetValue(image, out var picture) && RoleOf(_lists[picture.List], person) is not null
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(picture.Bytes) }
                    : NotFound();
            case "tse" when parts.Length == 3:
                return Order(person, Guid.Parse(parts[1]), parts[2], body);
            case "sales" when parts.Length == 1:
                return PostSales(person, Read<SalesInput>(body));
            case "sales":
                return Cancel(person, Guid.Parse(parts[1]), Read<CancelInput>(body));
            case "shifts" when parts.Length == 2:
                return OpenShift(person, Guid.Parse(parts[1]), Read<ShiftInput>(body));
            case "shifts":
                return CloseShift(person, Guid.Parse(parts[1]), Read<ShiftCloseInput>(body));
            case "lists" when parts.Length == 1:
                return GetLists(request, person);
            case "lists":
                return AnswerList(method, request.RequestUri!, parts, body, person);
            default:
                return NotFound();
        }
    }

    private HttpResponseMessage AnswerList(string method, Uri address, string[] parts, byte[] body, Person person)
    {
        var id = Guid.Parse(parts[1]);
        var data = _lists.GetValueOrDefault(id);
        var role = data is null ? null : RoleOf(data, person);
        if (parts.Length == 2 && method == "PUT" && data is null)
        {
            return MakeList(id, Read<ListInput>(body), person);
        }

        if (data is null || role is null)
        {
            return NotFound();
        }

        if (parts.Length == 2)
        {
            return method == "DELETE" ? DeleteList(data, role.Value, address.Query.Contains("sales=true", StringComparison.Ordinal)) : ChangeList(data, role.Value, Read<ListInput>(body), person);
        }

        if (parts[2] == "feed")
        {
            return Feed(data, person, address);
        }

        if (parts[2] == "members")
        {
            return Members(method, data, role.Value, parts, body, person);
        }

        if (role is ListRole.Seller)
        {
            return Forbidden();
        }

        switch (parts[2])
        {
            case "order":
            {
                var order = Read<OrderInput>(body);
                data.List = data.List with
                {
                    Categories = [.. data.List.Categories.Select(category => category with { SortOrder = (order.Categories.IndexOf(category.Id) + 1) * 10 })],
                    Products = [.. data.List.Products.Select(product => product with { SortOrder = (order.Products.IndexOf(product.Id) + 1) * 10 })],
                };
                Touch(data);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            case "categories":
                return Category(method, data, Guid.Parse(parts[3]), body);
            case "products" when parts.Length == 5:
                return Image(method, data, Guid.Parse(parts[3]), body);
            default:
                return Product(method, data, Guid.Parse(parts[3]), body);
        }
    }

    private HttpResponseMessage GetLists(HttpRequestMessage request, Person person)
    {
        var state = $"s{_state}";
        if (request.Headers.IfNoneMatch.Any(tag => tag.Tag == $"\"{state}\""))
        {
            return new HttpResponseMessage(HttpStatusCode.NotModified);
        }

        var answer = Ok(new ListsAnswer { State = state, Lists = [.. _lists.Values.Where(data => RoleOf(data, person) is not null).Select(data => Seen(data, person))] });
        answer.Headers.ETag = new EntityTagHeaderValue($"\"{state}\"");
        return answer;
    }

    private async Task<HttpResponseMessage> WaitAsync(Uri address, CancellationToken cancellationToken)
    {
        var asked = Query(address, "state");
        var until = DateTime.UtcNow + WaitTime;
        while (DateTime.UtcNow < until && asked == $"s{_state}")
        {
            await Task.Delay(10, cancellationToken);
        }

        return Ok(new WaitAnswer { State = $"s{_state}" });
    }

    private HttpResponseMessage MakeList(Guid id, ListInput input, Person person)
    {
        if (Limits.CleanName(input.Name).Length == 0)
        {
            return Error(HttpStatusCode.UnprocessableEntity, "invalid", "Bitte einen Namen angeben.", "name");
        }

        var data = new ListData
        {
            Owner = person,
            List = new SaleList
            {
                Id = id,
                Name = input.Name!,
                Currency = Features.Contains("currency") ? input.Currency ?? "EUR" : "EUR", // a server of before makes every list in euros
                ReceiptHeader = Features.Contains("receipt") && input.ReceiptHeader is { Length: > 0 } header ? header : null,
                ReceiptFooter = Features.Contains("receipt") && input.ReceiptFooter is { Length: > 0 } footer ? footer : null,
                CategoryDisplayMode = input.CategoryDisplayMode ?? CategoryDisplayMode.Filter,
                IsActive = input.IsActive ?? true,
                Owner = new PersonName { Id = person.Id, Name = person.Name },
            },
        };
        _lists[id] = data;
        Touch(data);
        return Ok(Seen(data, person), HttpStatusCode.Created);
    }

    private HttpResponseMessage ChangeList(ListData data, ListRole role, ListInput input, Person person)
    {
        if (role == ListRole.Seller)
        {
            return Forbidden();
        }

        if (input.Currency is { } currency && currency != data.List.Currency && Features.Contains("currency"))
        {
            if (data.Sales.Count > 0)
            {
                return Error(HttpStatusCode.Conflict, "currency_fixed", "Die Währung dieser Liste bleibt.");
            }

            data.List = data.List with { Currency = currency };
        }

        if (Features.Contains("receipt"))
        {
            // left out changes nothing, empty takes it away
            data.List = data.List with
            {
                ReceiptHeader = input.ReceiptHeader is null ? data.List.ReceiptHeader : input.ReceiptHeader.Length > 0 ? input.ReceiptHeader : null,
                ReceiptFooter = input.ReceiptFooter is null ? data.List.ReceiptFooter : input.ReceiptFooter.Length > 0 ? input.ReceiptFooter : null,
            };
        }

        data.List = data.List with
        {
            Name = input.Name ?? data.List.Name,
            CategoryDisplayMode = input.CategoryDisplayMode ?? data.List.CategoryDisplayMode,
            IsActive = input.IsActive ?? data.List.IsActive,
        };
        Touch(data);
        return Ok(Seen(data, person));
    }

    private HttpResponseMessage DeleteList(ListData data, ListRole role, bool withSales)
    {
        if (role != ListRole.Owner)
        {
            return Forbidden();
        }

        if (data.Sales.Count > 0 && !withSales)
        {
            return Error(HttpStatusCode.Conflict, "has_sales", "Die Liste hat Verkäufe.");
        }

        _lists.Remove(data.List.Id);
        _state++;
        return new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    private HttpResponseMessage Category(string method, ListData data, Guid id, byte[] body)
    {
        if (method == "DELETE")
        {
            if (data.List.Categories.All(category => category.Id != id))
            {
                return NotFound();
            }

            data.List = data.List with
            {
                Categories = [.. data.List.Categories.Where(category => category.Id != id)],
                Products = [.. data.List.Products.Select(product => product.CategoryId == id ? product with { CategoryId = null } : product)],
            };
            Touch(data);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        var input = Read<Category>(body) with { Id = id };
        data.List = data.List with { Categories = [.. data.List.Categories.Where(category => category.Id != id), input] };
        Touch(data);
        return Ok(input);
    }

    private HttpResponseMessage Product(string method, ListData data, Guid id, byte[] body)
    {
        if (method == "DELETE")
        {
            if (data.List.Products.All(product => product.Id != id))
            {
                return NotFound();
            }

            if (data.Sales.Any(sale => sale.Lines.Any(line => line.ProductId == id)))
            {
                return Error(HttpStatusCode.Conflict, "has_sales", "Das Produkt wurde verkauft.");
            }

            data.List = data.List with { Products = [.. data.List.Products.Where(product => product.Id != id)] };
            Touch(data);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        var input = Read<Product>(body) with { Id = id };
        var before = data.List.Products.FirstOrDefault(product => product.Id == id);
        data.Versions.TryGetValue(input.VersionId, out var known);
        // a field left out changes nothing, -1 and an empty text take it away; a server of before never reads them
        input.TaxRate = !Features.Contains("tax") ? null : input.TaxRate is null ? known?.TaxRate ?? before?.TaxRate : input.TaxRate == TaxRates.None ? null : input.TaxRate;
        input.Barcode = !Features.Contains("barcode") ? null : input.Barcode is null ? before?.Barcode : input.Barcode.Length == 0 ? null : input.Barcode;
        if (known is not null && !(known.ProductId == id && known.IsSameAs(input.Name, input.PriceCents, input.Kind, input.TaxRate)))
        {
            return Error(HttpStatusCode.Conflict, "version_conflict", "Diese Version ist schon vergeben.");
        }

        // the picture is the server's: a PUT of the product does not change it
        input.ImageId = before?.ImageId;
        data.Versions[input.VersionId] = input.Version();
        data.List = data.List with { Products = [.. data.List.Products.Where(product => product.Id != id), input] };
        Touch(data);
        return Ok(input);
    }

    private HttpResponseMessage Image(string method, ListData data, Guid id, byte[] body)
    {
        if (data.List.Products.FirstOrDefault(product => product.Id == id) is not { } product)
        {
            return NotFound();
        }

        Guid? image = null;
        if (method == "PUT")
        {
            image = Guid.NewGuid();
            _images[image.Value] = (data.List.Id, body);
        }

        var changed = product with { ImageId = image };
        data.List = data.List with { Products = [.. data.List.Products.Select(existing => existing.Id == id ? changed : existing)] };
        Touch(data);
        return Ok(changed);
    }

    private HttpResponseMessage PostSales(Person person, SalesInput input)
    {
        if (input.Sales.Count > Limits.SalesPerBatch)
        {
            return Error(HttpStatusCode.BadRequest, "invalid_body", "Zu viele Verkäufe auf einmal.");
        }

        Batches.Add(input.Sales.Count);
        Bodies.Add(input);
        return Ok(new SalesAnswer { Results = [.. input.Sales.Select(sale => Take(person, sale, "Kasse"))] });
    }

    private SaleResult Take(Person person, SaleInput input, string device)
    {
        SaleResult Refused(string error) => new() { Id = input.Id, State = SaleState.Refused, Error = error, Message = DomainTexts.Refusal(error, "de") };
        if (!_lists.TryGetValue(input.ListId, out var data) || RoleOf(data, person) is null)
        {
            return Refused(SaleErrors.ListUnknown);
        }

        if (data.Sales.FirstOrDefault(sale => sale.Id == input.Id) is { } known)
        {
            return known.Seller.Id == person.Id ? new SaleResult { Id = input.Id, State = SaleState.Duplicate, Fiscal = known.Fiscal } : Refused(SaleErrors.IdTaken);
        }

        var computed = SaleRules.Compute(input, version => data.Versions.GetValueOrDefault(version), DateTimeOffset.UtcNow);
        if (!computed.Ok)
        {
            return Refused(computed.Error!);
        }

        if (input.ShiftId is { } shift && !data.Shifts.Any(existing => existing.Id == shift && SaleRules.FitsShift(existing, input.ListId, person.Id, input.SoldAt)))
        {
            return Refused(SaleErrors.ShiftUnknown);
        }

        data.Sales.Add(new Sale
        {
            Id = input.Id,
            ListId = input.ListId,
            ShiftId = input.ShiftId,
            Seller = new PersonName { Id = person.Id, Name = person.Name },
            Device = device,
            SoldAt = input.SoldAt,
            RecordedAt = Moments.Clean(DateTimeOffset.UtcNow),
            TotalCents = computed.TotalCents,
            TenderedCents = computed.TenderedCents,
            ChangeCents = computed.ChangeCents,
            Lines = [.. computed.Lines],
            Fiscal = Sign(data, input.TillId, input.Id, input.TseError, input.SoldAt),
            Revision = Touch(data),
        });
        return new SaleResult { Id = input.Id, State = SaleState.Accepted, Fiscal = data.Sales[^1].Fiscal };
    }

    private HttpResponseMessage Cancel(Person person, Guid id, CancelInput input)
    {
        var data = _lists.Values.FirstOrDefault(list => list.Sales.Any(sale => sale.Id == id) && RoleOf(list, person) is not null);
        if (data is null)
        {
            return NotFound();
        }

        if (RoleOf(data, person) == ListRole.Seller)
        {
            return Forbidden();
        }

        var original = data.Sales.First(sale => sale.Id == id);
        if (data.Sales.FirstOrDefault(sale => sale.OriginalId == id) is { } done)
        {
            return done.Id == input.Id ? Ok(done) : Error(HttpStatusCode.Conflict, "already_cancelled", "Dieser Verkauf ist schon storniert.");
        }

        var shift = SaleRules.ShiftOfCancellation(data.Shifts.FirstOrDefault(existing => existing.Id == original.ShiftId), data.Shifts.FirstOrDefault(existing => existing.Seller.Id == person.Id && existing.ClosedAt is null));
        var cancellation = SaleRules.Cancel(original, input.Id, new PersonName { Id = person.Id, Name = person.Name }, "Kasse", shift, input.CancelledAt ?? DateTimeOffset.UtcNow);
        Bodies.Add(input);
        cancellation.Fiscal = Sign(data, input.TillId, input.Id, null, cancellation.SoldAt);
        cancellation.Revision = Touch(data);
        data.Sales.Add(cancellation);
        return Ok(cancellation, HttpStatusCode.Created);
    }

    private HttpResponseMessage OpenShift(Person person, Guid id, ShiftInput input)
    {
        if (!_lists.TryGetValue(input.ListId, out var data) || RoleOf(data, person) is null)
        {
            return NotFound();
        }

        if (data.Shifts.FirstOrDefault(shift => shift.Id == id) is { } known)
        {
            return Ok(known);
        }

        if (data.Shifts.Any(shift => shift.Seller.Id == person.Id && shift.ClosedAt is null))
        {
            return Error(HttpStatusCode.Conflict, "shift_open", "Du hast hier schon eine offene Schicht.");
        }

        Bodies.Add(input);
        var opened = new Shift
        {
            Id = id,
            ListId = input.ListId,
            Seller = new PersonName { Id = person.Id, Name = person.Name },
            OpeningCents = input.OpeningCents,
            OpenedAt = input.OpenedAt ?? Moments.Clean(DateTimeOffset.UtcNow),
            Revision = Touch(data),
        };
        data.Shifts.Add(opened);
        return Ok(opened, HttpStatusCode.Created);
    }

    private HttpResponseMessage CloseShift(Person person, Guid id, ShiftCloseInput input)
    {
        var data = _lists.Values.FirstOrDefault(list => list.Shifts.Any(shift => shift.Id == id && shift.Seller.Id == person.Id));
        if (data is null)
        {
            return NotFound();
        }

        var shift = data.Shifts.First(existing => existing.Id == id);
        if (shift.ClosedAt is not null)
        {
            return shift.CountedCents == input.CountedCents ? Ok(shift) : Error(HttpStatusCode.Conflict, "shift_closed", "Diese Schicht ist schon geschlossen.");
        }

        Bodies.Add(input);
        var closed = shift with { CountedCents = input.CountedCents, Name = input.Name, ClosedAt = input.ClosedAt ?? Moments.Clean(DateTimeOffset.UtcNow), Revision = Touch(data) };
        data.Shifts[data.Shifts.IndexOf(shift)] = closed;
        return Ok(closed);
    }

    private HttpResponseMessage Feed(ListData data, Person person, Uri address)
    {
        var after = long.Parse(Query(address, "after") ?? "0", System.Globalization.CultureInfo.InvariantCulture);
        var limit = int.Parse(Query(address, "limit") ?? "500", System.Globalization.CultureInfo.InvariantCulture);
        var own = RoleOf(data, person) == ListRole.Seller;
        // a seller sees their own sales and the cancellations others made of them: without those their drawer would not add up
        bool IsTheirs(Sale sale) => sale.Seller.Id == person.Id || (sale.OriginalId is { } original && data.Sales.First(existing => existing.Id == original).Seller.Id == person.Id);
        var records = data.Sales.Where(sale => !own || IsTheirs(sale)).Select(sale => (sale.Revision, Record: (object)sale))
            .Concat(data.Shifts.Where(shift => !own || shift.Seller.Id == person.Id).Select(shift => (shift.Revision, Record: (object)shift)))
            .Where(entry => entry.Revision > after).OrderBy(entry => entry.Revision).ToList();
        var page = records.Take(limit).ToList();
        return Ok(new FeedAnswer
        {
            Sales = [.. page.Select(entry => entry.Record).OfType<Sale>()],
            Shifts = [.. page.Select(entry => entry.Record).OfType<Shift>()],
            Next = page.Count > 0 ? page[^1].Revision : after,
            HasMore = records.Count > page.Count,
        });
    }

    private HttpResponseMessage Members(string method, ListData data, ListRole role, string[] parts, byte[] body, Person person)
    {
        ListMember MemberOf(Person who) => new()
        {
            Id = who.Id,
            Name = who.Name,
            Email = who.Email,
            Role = RoleOf(data, who) ?? ListRole.Seller,
            IsYou = who.Id == person.Id,
        };

        if (method == "GET")
        {
            return role == ListRole.Seller ? Forbidden() : Ok(People.Where(who => RoleOf(data, who) is not null).Select(MemberOf).OrderByDescending(member => member.Role).ToList());
        }

        var isLeaving = method == "DELETE" && parts[3] == person.Id && role != ListRole.Owner;
        if (role != ListRole.Owner && !isLeaving)
        {
            return Forbidden();
        }

        if (method == "DELETE")
        {
            data.Members.Remove(parts[3]);
            Touch(data);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        var input = Read<MemberInput>(body);
        var target = method == "POST" ? People.FirstOrDefault(who => who.Email == input.Person) : People.FirstOrDefault(who => who.Id == parts[3]);
        if (target is null)
        {
            return Error(HttpStatusCode.NotFound, "person_unknown", "Dieses Konto gibt es nicht.");
        }

        if (method == "POST" && RoleOf(data, target) is not null)
        {
            return Error(HttpStatusCode.Conflict, "already_member", "Schon geteilt.");
        }

        data.Members[target.Id] = input.Role ?? ListRole.Seller;
        Touch(data);
        return Ok(MemberOf(target), method == "POST" ? HttpStatusCode.Created : HttpStatusCode.OK);
    }

    // ---- Sign-in ---------------------------------------------------------------------------------------------------

    private HttpResponseMessage AnswerSignIn(string path, byte[] body)
    {
        if (HasNoSignIn)
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        var json = JsonDocument.Parse(body).RootElement;
        lock (_gate)
        {
            if (path == "device/start")
            {
                if (json.GetProperty("client").GetString() != AppApiClient.ClientId)
                {
                    return Error(HttpStatusCode.UnprocessableEntity, "invalid", "Unbekannte App.", "client");
                }

                var (code, key) = NewSignIn(json.GetProperty("deviceName").GetString()!);
                return Json(new { deviceCode = key, userCode = code, verificationUrl = $"{Url}/Account/Apps/Link?code={code}", interval = 3, expiresIn = 600 });
            }

            if (!_signIns.TryGetValue(json.GetProperty("deviceCode").GetString()!, out var signIn) || signIn.IsExpired)
            {
                return Error(HttpStatusCode.BadRequest, "expired_token", "Der Code ist abgelaufen.");
            }

            if (signIn.IsDenied)
            {
                return Error(HttpStatusCode.BadRequest, "access_denied", "Abgelehnt.");
            }

            if (signIn.AllowedBy is not { } person)
            {
                return Error(HttpStatusCode.PreconditionRequired, "authorization_pending", "Wartet auf die Bestätigung.");
            }

            _signIns.Remove(json.GetProperty("deviceCode").GetString()!);
            return Json(new { token = TokenOf(person), accountName = person.Name });
        }
    }

    private HttpResponseMessage AnswerCloudSignIn(string path, HttpRequestMessage request, byte[] body)
    {
        HttpResponseMessage Cloud<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value, options: CloudContract.Json) };
        lock (_gate)
        {
            if ("/" + path == CloudContract.DeviceLink)
            {
                var link = JsonSerializer.Deserialize<DeviceLinkRequest>(body, CloudContract.Json)!;
                if (link.App != CloudApps.TapSale)
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest);
                }

                var (code, key) = NewSignIn(link.DeviceName);
                return Cloud(new DeviceLinkStart(code, $"{Url}/Account/Link?code={code}", key, 600, 3));
            }

            if ("/" + path == CloudContract.DeviceLinkPoll)
            {
                var key = JsonSerializer.Deserialize<DeviceLinkPollRequest>(body, CloudContract.Json)!.PollToken;
                if (!_signIns.TryGetValue(key, out var signIn) || signIn.IsExpired)
                {
                    return Cloud(new DeviceLinkPollResponse(DeviceLinkState.Expired));
                }

                if (signIn.IsDenied || signIn.AllowedBy is null)
                {
                    return Cloud(new DeviceLinkPollResponse(signIn.IsDenied ? DeviceLinkState.Denied : DeviceLinkState.Pending));
                }

                _signIns.Remove(key);
                var person = signIn.AllowedBy;
                var account = JsonSerializer.Deserialize<AccountInfo>($$"""{"userName":"{{person.Email}}","displayName":"{{person.Name}}","deviceName":"{{signIn.DeviceName}}"}""", CloudContract.Json)!;
                return Cloud(new DeviceLinkPollResponse(DeviceLinkState.Approved, new DeviceLoginResponse(TokenOf(person), 7, account)));
            }

            if ("/" + path == CloudContract.DeviceLogout)
            {
                _tokens.Remove(request.Headers.Authorization?.Parameter ?? "");
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private (string Code, string Key) NewSignIn(string deviceName)
    {
        var code = $"WXYZ-{1234 + _signInCount++}";
        var key = Guid.NewGuid().ToString("N");
        _signIns[key] = new SignIn(code, deviceName);
        return (code, key);
    }

    private string TokenOf(Person person)
    {
        var token = $"tps_{Guid.NewGuid():N}";
        _tokens[token] = person;
        return token;
    }

    private void ChangeSignIn(string code, Action<SignIn> change)
    {
        lock (_gate)
        {
            change(_signIns.Values.Single(signIn => signIn.Code == code));
        }
    }

    // ---- Helpers ---------------------------------------------------------------------------------------------------

    private static ListRole? RoleOf(ListData data, Person person) =>
        data.Owner.Id == person.Id ? ListRole.Owner : data.Members.TryGetValue(person.Id, out var role) ? role : null;

    private static SaleList Seen(ListData data, Person person)
    {
        var role = RoleOf(data, person)!.Value;
        return data.List with { Role = role, Scope = role == ListRole.Seller ? SaleScope.Own : SaleScope.All, MemberCount = data.Members.Count };
    }

    private long Touch(ListData data)
    {
        _state++;
        data.List = data.List with { Revision = data.List.Revision + 1, UpdatedAt = Moments.Clean(DateTimeOffset.UtcNow) };
        return data.List.Revision;
    }

    private static string? Query(Uri address, string name) => address.Query.TrimStart('?').Split('&').Select(pair => pair.Split('='))
        .Where(pair => pair.Length == 2 && pair[0] == name).Select(pair => Uri.UnescapeDataString(pair[1])).FirstOrDefault();

    private static T Read<T>(byte[] body) => JsonSerializer.Deserialize<T>(body, RecordFormat.Options)!;

    private static HttpResponseMessage Ok<T>(T value, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = JsonContent.Create(value, options: RecordFormat.Options) };

    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value, options: new JsonSerializerOptions(JsonSerializerDefaults.Web)) };

    private static HttpResponseMessage Error(HttpStatusCode status, string code, string message, string? field = null) =>
        new(status) { Content = JsonContent.Create(new TapSale.Domain.Records.ApiError { Error = code, Message = message, Field = field }, options: RecordFormat.Options) };

    /// <summary>MatCloud's guard answers with a sentence, a proxy with a page; neither has TapSale's <c>error</c>.</summary>
    private HttpResponseMessage WithoutCode(HttpStatusCode status) => new(status)
    {
        Content = kind == ConnectionKind.MatCloud ? JsonContent.Create(new { message = GuardMessage }) : new StringContent("<html>no</html>", Encoding.UTF8, "text/html"),
    };

    private static HttpResponseMessage NotFound() => Error(HttpStatusCode.NotFound, "not_found", "Das gibt es nicht.");

    private static HttpResponseMessage Forbidden() => Error(HttpStatusCode.Forbidden, "forbidden", "Das darfst du nicht.");
}
