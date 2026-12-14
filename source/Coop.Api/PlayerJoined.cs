using Coop.Api.Messaging;

namespace Coop.Api;

/// <summary>
/// Published on the server, on the game thread, when a player has finished loading into the campaign, including after
/// a reconnect. Use it to send the player state that isn't in the campaign save. The payload's
/// <see cref="MessagePayload{T}.Who"/> is that player's client, so pass it to <see cref="ICoopNetwork.SendTo"/>.
/// </summary>
public sealed record PlayerJoined : IEvent
{
    /// <summary>Co-op creates this when a player joins. An addon only receives it.</summary>
    public PlayerJoined(string heroId)
    {
        HeroId = heroId;
    }

    /// <summary>The network id of the hero of the player who joined.</summary>
    public string HeroId { get; }
}
