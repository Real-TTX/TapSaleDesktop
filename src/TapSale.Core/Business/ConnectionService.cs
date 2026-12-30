using MatCloud.Contract;
using TapSale.Core.Infrastructure;
using TapSale.Core.Models;

namespace TapSale.Core.Business;

/// <summary>A sign-in that waits for the person in the browser: the code to compare and the page where it is confirmed.</summary>
public sealed record PendingSignIn(ConnectionKind Kind, string ServerUrl, string UserCode, string VerificationUrl)
{
    internal DeviceSignIn? Server { get; init; }

    internal DeviceLinkStart? Cloud { get; init; }
}

/// <summary>
/// The connections of this computer (Einstellungen › Verbindungen): "Dieser Computer", MatCloud and TapSale servers, several at once. Connecting signs this
/// computer in in the browser with a code; the token stays protected on this computer. A connection that is signed out keeps its lists, its sales and
/// what waits to be sent until the person signs in again or disconnects it.
/// </summary>
public static class ConnectionService
{
    /// <summary>Tests do not wait between two looks at the code.</summary>
    internal static TimeSpan? PollIntervalForTests { get; set; }

    public static IReadOnlyList<Connection> List() => TapSaleStore.Read(store => store.Connections());

    public static Connection? Find(Guid id) => TapSaleStore.Read(store => store.FindConnection(id));

    public static Connection Get(Guid id) => Find(id) ?? throw Unknown();

    /// <summary>The name of a connection as the windows show it: "Dieser Computer", "MatCloud", the host of the server.</summary>
    /// <summary>Where the owner of a list sets up its security device (TSE): the page of the host, in the browser.</summary>
    public static string FiscalPageOf(Connection connection) => connection.ServerUrl.TrimEnd('/') + (connection.Kind == ConnectionKind.MatCloud ? "/TapSale/Tse" : "/Tse");

    public static string NameOf(Connection connection) => connection.Kind switch
    {
        ConnectionKind.Local => T("Dieser Computer", "This computer"),
        ConnectionKind.MatCloud => connection.ServerUrl.Equals(Connection.DefaultCloudUrl, StringComparison.OrdinalIgnoreCase) ? "MatCloud" : $"MatCloud · {connection.Host}",
        _ => connection.Host,
    };

    // ---- This computer ---------------------------------------------------------------------------------------------

    /// <summary>The connection "Dieser Computer" (one click: no account, no address); there is one.</summary>
    public static Connection AddLocal(string? personName = null)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var connection = TapSaleStore.Write(store => store.Connections().FirstOrDefault(existing => existing.IsLocal) is { } existing
            ? existing
            : Save(store, new Connection
            {
                Id = Guid.NewGuid(),
                Kind = ConnectionKind.Local,
                PersonId = Connection.LocalPersonId,
                PersonName = CleanPersonName(personName ?? DefaultPersonName()),
                CreatedAt = AppClock.UtcNow,
            }));
        DataEvents.Raise(DataChange.Connections);
        return connection;
    }

    /// <summary>The name the sales of "Dieser Computer" carry.</summary>
    public static Connection RenamePerson(Guid connectionId, string name)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var clean = CleanPersonName(name);
        var connection = TapSaleStore.Write(store =>
        {
            var found = store.FindConnection(connectionId) ?? throw Unknown();
            if (!found.IsLocal)
            {
                throw new BusinessException(T("Diesen Namen legt das Konto fest.", "This name is set by the account."), nameof(Connection.PersonName));
            }

            var renamed = Save(store, found with { PersonName = clean });
            foreach (var list in store.Lists(connectionId))
            {
                store.SaveList(connectionId, list with { Owner = renamed.Person });
            }

            return renamed;
        });
        DataEvents.Raise(DataChange.Connections);
        return connection;
    }

    // ---- Sign-in in the browser ------------------------------------------------------------------------------------

    /// <summary>
    /// Starts the sign-in at MatCloud or a server: the host answers a code, the person opens <see cref="PendingSignIn.VerificationUrl"/> in the browser and
    /// confirms it there; <see cref="CompleteSignInAsync"/> waits for it.
    /// </summary>
    public static async Task<PendingSignIn> StartSignInAsync(ConnectionKind kind, string? serverUrl, CancellationToken ct = default)
    {
        AccessPolicy.EnsureConfigurationEditable();
        AccessPolicy.EnsureConnectionAllowed(kind);
        var url = NormalizeUrl(kind, serverUrl);
        try
        {
            if (kind == ConnectionKind.MatCloud)
            {
                using var cloud = CloudClient(url);
                var link = await cloud.StartLinkAsync(new DeviceLinkRequest(CloudDeviceName, AppInfo.PlatformName, AppInfo.Version, CloudApps.TapSale), ct);
                return new PendingSignIn(kind, url, link.Code, link.VerificationUrl) { Cloud = link };
            }

            using var client = AppApiClient.Create(kind, url, null);
            var start = await client.StartSignInAsync(SettingsService.DeviceName, ct);
            return new PendingSignIn(kind, url, start.UserCode, start.VerificationUrl) { Server = start };
        }
        catch (Exception exception) when (IsHostFailure(exception, ct))
        {
            throw SignInFailed(exception, url);
        }
    }

    /// <summary>
    /// Waits until the person confirmed the code, keeps the token and makes the connection (or signs the one in again that belongs to the same person at
    /// the same address: its lists and what waits to be sent go on). Throws a <see cref="BusinessException"/> when it was refused or ran out.
    /// </summary>
    public static async Task<Connection> CompleteSignInAsync(PendingSignIn pending, CancellationToken ct = default)
    {
        try
        {
            var token = pending.Kind == ConnectionKind.MatCloud ? await WaitForCloudAsync(pending, ct) : await WaitForServerAsync(pending, ct);
            return await ConnectAsync(pending.Kind, pending.ServerUrl, token, ct);
        }
        catch (Exception exception) when (IsHostFailure(exception, ct))
        {
            throw SignInFailed(exception, pending.ServerUrl);
        }
    }

    /// <summary>
    /// At the first start: the sign-in MatLauncher left when it installed TapSale (<see cref="CloudHandoff"/>). Fetches TapSale's own token with it, so nobody
    /// has to sign in again; the hand-over is removed when it was used or had expired, and kept when the cloud did not answer (the next start tries again).
    /// Returns the connection it made, or null. Never throws.
    /// </summary>
    public static async Task<Connection?> ConnectFromLauncherAsync(CancellationToken ct = default)
    {
        if (AccessPolicy.IsCloudDisabled || AccessPolicy.IsConfigurationLocked || List().Any(connection => connection.Kind == ConnectionKind.MatCloud))
        {
            CloudHandoff.Remove(CloudApps.TapSale);
            return null;
        }

        if (CloudHandoff.Find(CloudApps.TapSale) is not { } handoff)
        {
            return null;
        }

        try
        {
            var url = NormalizeUrl(ConnectionKind.MatCloud, handoff.ServerUrl);
            using var cloud = CloudClient(url);
            var login = await cloud.RedeemHandoffAsync(handoff, ct);
            CloudHandoff.Remove(CloudApps.TapSale);
            if (login is null)
            {
                Log.Info("The sign-in of MatLauncher was used or had expired");
                return null;
            }

            var connection = await ConnectAsync(ConnectionKind.MatCloud, url, login.Token, ct);
            Log.Info("Connected with the sign-in of MatLauncher");
            return connection;
        }
        catch (BusinessException exception)
        {
            Log.Warning($"The sign-in of MatLauncher could not be used: {exception.Message}");
            CloudHandoff.Remove(CloudApps.TapSale);
            return null;
        }
        catch (Exception exception) when (IsHostFailure(exception, ct) || exception is OperationCanceledException)
        {
            Log.Warning($"The sign-in of MatLauncher could not be fetched ({exception.Message}); trying again at the next start");
            return null;
        }
    }

    /// <summary>How many calls wait to be sent and how many sales the host did not take: what "Trennen" would lose.</summary>
    public static (int Pending, int RefusedSales) Unsent(Guid connectionId) => TapSaleStore.Read(store =>
        (store.PendingCount(connectionId), store.Refused().Count(entry => entry.ConnectionId == connectionId && entry.IsSale)));

    /// <summary>
    /// "Trennen": signs this computer out at the host and removes what is here of it; the data at the host stay. While sales wait that the host does not have
    /// yet, this is refused unless <paramref name="loseUnsent"/> (the person was told). "Dieser Computer" is disconnected only when it has no lists.
    /// </summary>
    public static async Task DisconnectAsync(Guid connectionId, bool loseUnsent = false)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var connection = Get(connectionId);
        if (connection.IsLocal && TapSaleStore.Read(store => store.Lists(connectionId).Count) > 0)
        {
            throw new BusinessException(T("Auf diesem Computer liegen noch Verkaufslisten. Übertrage oder lösche sie zuerst.", "There are still sale lists on this computer. Transfer or delete them first."));
        }

        var (pending, refused) = Unsent(connectionId);
        if (pending + refused > 0 && !loseUnsent)
        {
            throw new BusinessException(F("{0} Änderungen und {1} abgelehnte Verkäufe sind noch nicht bei {2}. Beim Trennen gehen sie verloren.",
                "{0} changes and {1} refused sales are not at {2} yet. Disconnecting loses them.", pending, refused, NameOf(connection)));
        }

        SyncService.Stop(connectionId);
        if (!connection.IsLocal && !connection.IsSignedOut && await Task.Run(() => ReadToken(connection)) is { } token)
        {
            await SignOutAtHostAsync(connection, token);
        }

        TokenStore.Delete(AccountOf(connection.Id));
        TapSaleStore.Write(store => store.RemoveConnection(connectionId));
        Log.Info($"Disconnected from {connection.Kind} {connection.Host}");
        DataEvents.Raise(DataChange.Connections);
    }

    /// <summary>The host answered 401: the token is of no use any more; everything else stays.</summary>
    internal static void SignedOut(Guid connectionId)
    {
        TokenStore.Delete(AccountOf(connectionId));
        TapSaleStore.Write(store =>
        {
            if (store.FindConnection(connectionId) is { } connection)
            {
                store.SaveProtectedToken(connectionId, "");
                store.SaveConnection(connection with { IsSignedOut = true });
            }
        });
        DataEvents.Raise(DataChange.Connections);
    }

    /// <summary>Takes over what <c>GET me</c> says (the name, the time zone, what the host can).</summary>
    internal static Connection Apply(StoreSession store, Connection connection, MeAnswer me) => Save(store, connection with
    {
        PersonId = me.Id,
        PersonName = me.Name.Length > 0 ? me.Name : me.Email,
        Email = me.Email,
        TimeZone = me.TimeZone,
        Features = me.Features,
        SalesPerBatch = Math.Clamp(me.Limits.SalesPerBatch, 1, Limits.SalesPerBatch),
        ImageBytes = Math.Clamp(me.Limits.ImageBytes, 1, Limits.ImageBytes),
    });

    internal static string? ReadToken(Connection connection) =>
        TokenStore.Read(AccountOf(connection.Id), TapSaleStore.Read(store => store.ProtectedToken(connection.Id)));

    /// <summary>Linux: this computer is signed in there, but the keyring with its sign-in is closed (a computer that signs in without a password).</summary>
    internal static bool IsLocked(Connection connection) => !connection.IsSignedOut && TokenStore.IsLocked(AccountOf(connection.Id));

    internal static string KeyringLocked => T("Schlüsselbund gesperrt – zum Entsperren die App neu starten", "Keyring locked – restart the app to unlock it");

    /// <summary>The address as it is kept: http(s), no trailing slash; MatCloud's default for an empty one.</summary>
    internal static string NormalizeUrl(ConnectionKind kind, string? serverUrl)
    {
        if (string.IsNullOrWhiteSpace(serverUrl))
        {
            return kind == ConnectionKind.MatCloud
                ? Connection.DefaultCloudUrl
                : throw new BusinessException(T("Bitte die Adresse des Servers angeben.", "Please enter the address of the server."), nameof(Connection.ServerUrl));
        }

        try
        {
            return MatCloudClient.NormalizeServerUrl(serverUrl);
        }
        catch (UriFormatException)
        {
            throw new BusinessException(T("Das ist keine gültige Adresse (z. B. https://kasse.example.com).", "That is not a valid address (e.g. https://till.example.com)."), nameof(Connection.ServerUrl));
        }
    }

    // ---- Inside ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// Keeps a new token. The outbox of a connection belongs to one person: a sign-in as somebody else never sends it – it makes a connection of its own.
    /// </summary>
    private static async Task<Connection> ConnectAsync(ConnectionKind kind, string url, string token, CancellationToken ct)
    {
        using var client = AppApiClient.Create(kind, url, token);
        var me = await client.MeAsync(ct);
        if (me.Id.Length == 0)
        {
            throw new BusinessException(T("Der Server hat nicht gesagt, wer angemeldet ist. Er braucht ein Update.", "The server did not say who is signed in. It needs an update."), nameof(Connection.ServerUrl));
        }

        var known = List().FirstOrDefault(connection => connection.Kind == kind && connection.PersonId == me.Id && connection.ServerUrl.Equals(url, StringComparison.OrdinalIgnoreCase));
        if (known is not null)
        {
            SyncService.Stop(known.Id);
        }

        var connection = TapSaleStore.Write(store =>
        {
            var saved = Apply(store, (known ?? new Connection { Id = Guid.NewGuid(), Kind = kind, ServerUrl = url, CreatedAt = AppClock.UtcNow, Reads = Connection.CurrentReads }) with { IsSignedOut = false, State = "" }, me);
            store.SaveProtectedToken(saved.Id, TokenStore.Save(AccountOf(saved.Id), token));
            return saved;
        });
        Log.Info($"Connected to {kind} {connection.Host}");
        DataEvents.Raise(DataChange.Connections);
        SyncService.Start(connection.Id);
        return connection;
    }

    private static async Task<string> WaitForServerAsync(PendingSignIn pending, CancellationToken ct)
    {
        var start = pending.Server ?? throw new ArgumentException("not a sign-in of a server", nameof(pending));
        using var client = AppApiClient.Create(ConnectionKind.Server, pending.ServerUrl, null);
        var until = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(start.ExpiresIn, 30, 3600));
        while (DateTimeOffset.UtcNow < until)
        {
            await Task.Delay(PollIntervalForTests ?? TimeSpan.FromSeconds(Math.Clamp(start.Interval, 1, 10)), ct);
            try
            {
                if (await client.PollSignInAsync(start.DeviceCode, ct) is { } token)
                {
                    return token.Token;
                }
            }
            catch (ApiException exception) when (exception.Failure is ApiFailure.Unreachable or ApiFailure.Later)
            {
                // a short break of the network does not end the sign-in: the code is good for minutes
                Log.Warning($"Sign-in: {exception.Message}");
            }
            catch (ApiException exception) when (exception.Code == "access_denied")
            {
                throw new BusinessException(T("Die Anmeldung wurde im Browser abgelehnt.", "The sign-in was refused in the browser."));
            }
            catch (ApiException exception) when (exception.Code == "expired_token")
            {
                throw CodeExpired();
            }
        }

        throw CodeExpired();
    }

    private static async Task<string> WaitForCloudAsync(PendingSignIn pending, CancellationToken ct)
    {
        var link = pending.Cloud ?? throw new ArgumentException("not a sign-in of MatCloud", nameof(pending));
        using var cloud = CloudClient(pending.ServerUrl);
        var until = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(link.ExpiresInSeconds, 30, 3600));
        while (DateTimeOffset.UtcNow < until)
        {
            await Task.Delay(PollIntervalForTests ?? TimeSpan.FromSeconds(Math.Clamp(link.IntervalSeconds, 1, 30)), ct);
            DeviceLinkPollResponse answer;
            try
            {
                answer = await cloud.PollLinkAsync(link.PollToken, ct);
            }
            catch (HttpRequestException exception)
            {
                Log.Warning($"Sign-in: {exception.Message}");
                continue;
            }

            switch (answer.State)
            {
                case DeviceLinkState.Approved when answer.Login is not null:
                    return answer.Login.Token;
                case DeviceLinkState.Denied:
                    throw new BusinessException(T("Die Anmeldung wurde im Browser abgelehnt.", "The sign-in was refused in the browser."));
                case DeviceLinkState.Expired:
                    throw CodeExpired();
            }
        }

        throw CodeExpired();
    }

    private static async Task SignOutAtHostAsync(Connection connection, string token)
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            if (connection.Kind == ConnectionKind.MatCloud)
            {
                using var cloud = new MatCloudClient(connection.ServerUrl, token, AppApiClient.UserAgent, AppApiClient.HandlerForTests?.Invoke());
                await cloud.LogoutAsync(limit.Token);
                return;
            }

            using var client = AppApiClient.Create(connection.Kind, connection.ServerUrl, token);
            await client.SignOutAsync(limit.Token);
        }
        catch (Exception exception) when (exception is ApiException or CloudException or HttpRequestException or OperationCanceledException)
        {
            Log.Warning($"Signing out at {connection.Host} failed ({exception.Message}); disconnecting here");
        }
    }

    private static Connection Save(StoreSession store, Connection connection)
    {
        store.SaveConnection(connection);
        return connection;
    }

    private static MatCloudClient CloudClient(string url) => new(url, null, AppApiClient.UserAgent, AppApiClient.HandlerForTests?.Invoke());

    private static string CloudDeviceName => SettingsService.DeviceName is var name && name.Length > CloudContract.MaxDeviceNameLength ? name[..CloudContract.MaxDeviceNameLength] : SettingsService.DeviceName;

    private static string AccountOf(Guid connectionId) => connectionId.ToString("D");

    private static string DefaultPersonName() => Environment.UserName is { Length: > 0 } user ? user : T("Kasse", "Till");

    private static string CleanPersonName(string name)
    {
        var clean = Limits.CleanName(name);
        return clean.Length switch
        {
            0 => throw new BusinessException(T("Bitte einen Namen angeben.", "Please enter a name."), nameof(Connection.PersonName)),
            > 80 => throw new BusinessException(T("Der Name ist zu lang (höchstens 80 Zeichen).", "The name is too long (at most 80 characters)."), nameof(Connection.PersonName)),
            _ => clean,
        };
    }

    private static bool IsHostFailure(Exception exception, CancellationToken ct) =>
        exception is ApiException or CloudException or HttpRequestException or System.Text.Json.JsonException || (exception is OperationCanceledException && !ct.IsCancellationRequested);

    private static BusinessException SignInFailed(Exception exception, string url) => exception switch
    {
        ApiException api => new BusinessException(api.Message, nameof(Connection.ServerUrl)),
        CloudException cloud => new BusinessException(cloud.Message.Length > 0 ? cloud.Message : T("MatCloud hat die Anmeldung abgelehnt.", "MatCloud refused the sign-in."), nameof(Connection.ServerUrl)),
        _ => new BusinessException(F("Unter {0} antwortet niemand. Stimmt die Adresse, und gibt es eine Verbindung?", "Nobody answers at {0}. Is the address right, and is there a connection?", url), nameof(Connection.ServerUrl)),
    };

    private static BusinessException CodeExpired() => new(T("Der Code ist abgelaufen. Bitte noch einmal anmelden.", "The code has expired. Please sign in again."));

    private static BusinessException Unknown() => new(T("Diese Verbindung gibt es nicht mehr.", "This connection no longer exists."));
}
