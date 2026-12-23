using Coop.Api.Messaging;

namespace Coop.Api;

/// <summary>
/// Published on the server, on the game thread, when a player's client disconnects, including one that was still
/// joining. Use it to drop state kept for that player. Their client is gone, so there's nobody to reply to.
/// </summary>
public sealed record PlayerLeft : IEvent
{
    /// <summary>Co-op creates this when a player leaves. An addon only receives it.</summary>
    public PlayerLeft(string heroId)
    {
        HeroId = heroId;
    }

    /// <summary>The network id of the hero of the player who left.</summary>
    public string HeroId { get; }
}
