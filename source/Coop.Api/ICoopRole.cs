namespace Coop.Api;

/// <summary>Which side of the session this process is. The server is authoritative and has no party of its own.</summary>
public interface ICoopRole
{
    /// <summary>True on the server, which owns the game state and replicates it to clients.</summary>
    bool IsServer { get; }

    /// <summary>True on a client, where a player plays with their own party.</summary>
    bool IsClient { get; }
}
