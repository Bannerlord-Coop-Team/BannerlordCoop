namespace Common.Network.Session;

/// <summary>Why a discovery-initiated join failed; the consumer renders the player-facing text.</summary>
public enum SessionJoinFailureReason
{
    LobbyJoinFailed,
    LobbyReadFailed,
    NotCoopLobby,
    HostNewerProtocol,
    HostModVersionMissing,
    /// <summary>HostModVersion carries the host's mod version.</summary>
    ModVersionMismatch,
    InvalidPort,
    NoJoinableAddress,
}
