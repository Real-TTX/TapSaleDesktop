using TapSale.Core.Infrastructure;
using TapSale.Core.Models;

namespace TapSale.Core.Business;

/// <summary>
/// Keeps every connection in step with its host, each in a loop of its own, so a server that is off holds up nobody else: send the outbox in its order, take
/// the lists, read what is new of each feed, fetch missing pictures, then wait until the host says that something changed (or something changed here:
/// <see cref="Kick"/>). Without a network the loop tries again after 2, 4, 8 … 60 seconds. Selling never waits for any of this.
/// </summary>
public static class SyncService
{
    private static readonly Lock Gate = new();
    private static readonly Dictionary<Guid, ConnectionSync> Running = [];
    private static readonly Dictionary<Guid, ConnectionStatus> States = [];

    /// <summary>Raised when the state of a connection changes (any thread).</summary>
    public static event EventHandler<ConnectionStatus>? StatusChanged;

    /// <summary>False: the tests and the snapshots run the rounds themselves (<see cref="RoundAsync"/>).</summary>
    internal static bool RunsInBackground { get; set; } = true;

    /// <summary>Starts the loop of every connection (at the start of the app).</summary>
    public static void StartAll()
    {
        foreach (var connection in ConnectionService.List())
        {
            Start(connection.Id);
        }
    }

    public static void Start(Guid connectionId)
    {
        if (ConnectionService.Find(connectionId) is not { } connection)
        {
            return;
        }

        if (connection.IsLocal || connection.IsSignedOut || !AccessPolicy.IsConnectionAllowed(connection.Kind))
        {
            Report(RestingState(connection));
            return;
        }

        if (!RunsInBackground)
        {
            return;
        }

        lock (Gate)
        {
            if (!Running.TryGetValue(connectionId, out var running) || running.HasEnded)
            {
                Running[connectionId] = new ConnectionSync(connectionId);
                Running[connectionId].Start();
            }
        }
    }

    public static void Stop(Guid connectionId)
    {
        ConnectionSync? running;
        lock (Gate)
        {
            Running.Remove(connectionId, out running);
            States.Remove(connectionId);
        }

        running?.Stop();
    }

    public static void StopAll()
    {
        List<ConnectionSync> running;
        lock (Gate)
        {
            running = [.. Running.Values];
            Running.Clear();
            States.Clear();
        }

        running.ForEach(sync => sync.RequestStop());
        running.ForEach(sync => sync.Stop());
    }

    /// <summary>Something changed here, or the network is back: the loop goes on at once instead of waiting.</summary>
    public static void Kick(Guid connectionId)
    {
        ConnectionSync? running;
        lock (Gate)
        {
            Running.TryGetValue(connectionId, out running);
        }

        if (running is null || running.HasEnded)
        {
            Start(connectionId);
            return;
        }

        running.Kick();
    }

    public static void KickAll()
    {
        foreach (var connection in ConnectionService.List())
        {
            Kick(connection.Id);
        }
    }

    /// <summary>The state of a connection with what waits right now.</summary>
    public static ConnectionStatus StatusOf(Connection connection)
    {
        ConnectionStatus? known;
        lock (Gate)
        {
            known = States.GetValueOrDefault(connection.Id);
        }

        var pending = connection.IsLocal ? 0 : TapSaleStore.Read(store => store.PendingCount(connection.Id));
        if (connection.IsLocal || connection.IsSignedOut || known is null)
        {
            return RestingState(connection) with { Pending = pending };
        }

        return known with { Pending = pending, LastSync = connection.LastSync };
    }

    /// <summary>The sentence under a connection: what it does and what waits.</summary>
    public static string Describe(ConnectionStatus status) => status.Pending == 0 ? status.Message
        : $"{status.Message} · {(status.Pending == 1 ? T("1 Änderung wartet", "1 change waits") : F("{0} Änderungen warten", "{0} changes wait", status.Pending))}";

    /// <summary>One round of a connection: everything is sent and taken, without waiting afterwards (the tests).</summary>
    internal static async Task RoundAsync(Guid connectionId, CancellationToken ct = default)
    {
        var sync = new ConnectionSync(connectionId);
        using var client = sync.CreateClient() ?? throw new InvalidOperationException("The connection is signed out.");
        await sync.RoundAsync(client, ct);
    }

    internal static void Report(ConnectionStatus status)
    {
        lock (Gate)
        {
            if (States.GetValueOrDefault(status.ConnectionId) == status)
            {
                return;
            }

            States[status.ConnectionId] = status;
        }

        StatusChanged?.Invoke(null, status);
    }

    private static ConnectionStatus RestingState(Connection connection) => connection switch
    {
        { IsLocal: true } => new ConnectionStatus(connection.Id, ConnectionState.Local, T("Auf diesem Computer gespeichert", "Kept on this computer")),
        { IsSignedOut: true } => new ConnectionStatus(connection.Id, ConnectionState.SignedOut, SignedOutText, LastSync: connection.LastSync),
        _ when !AccessPolicy.IsConnectionAllowed(connection.Kind) => new ConnectionStatus(connection.Id, ConnectionState.Off, TurnedOffText, LastSync: connection.LastSync),
        _ => new ConnectionStatus(connection.Id, ConnectionState.Off, T("Noch nicht abgeglichen", "Not synced yet"), LastSync: connection.LastSync),
    };

    internal static string TurnedOffText => T("Durch Richtlinie deaktiviert", "Turned off by policy");

    internal static string SignedOutText => T("Abgemeldet – bitte neu anmelden", "Signed out – please sign in again");
}
