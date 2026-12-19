namespace TapSale.Core.Models;

public enum ConnectionState
{
    /// <summary>"Dieser Computer": nothing to send, nothing to ask.</summary>
    Local,

    /// <summary>The sync does not run (not started, or a policy turned the connection off).</summary>
    Off,

    Connecting,
    Syncing,
    Online,
    Offline,
    SignedOut,
}

/// <summary>What a connection does right now, in a word and a sentence (Einstellungen › Verbindungen, the foot of the menu, the tray).</summary>
/// <param name="Pending">How many calls wait to be sent.</param>
public sealed record ConnectionStatus(Guid ConnectionId, ConnectionState State, string Message, int Pending = 0, DateTimeOffset? LastSync = null);
