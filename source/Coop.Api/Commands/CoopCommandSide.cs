namespace Coop.Api.Commands;

/// <summary>Where a <see cref="ICoopCommand"/> may run. Running it on the other side fails with <c>command_wrong_side</c>.</summary>
public enum CoopCommandSide
{
    /// <summary>Runs on the server and on clients.</summary>
    Both = 0,
    /// <summary>Runs only on the server, the place for commands that change game state.</summary>
    Server,
    /// <summary>Runs only on a client.</summary>
    Client,
}
