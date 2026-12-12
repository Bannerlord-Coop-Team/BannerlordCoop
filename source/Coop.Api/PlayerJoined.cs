using Common.Messaging;

namespace Coop.Api;

/// <summary>
/// Published on the server, on the game thread, when a player has finished loading into the campaign, including after
/// a reconnect. Use it to send the player state that isn't in the campaign save. The payload's
/// <see cref="MessagePayload{T}.Who"/> is that player's client, so pass it to <see cref="ICoopNetwork.SendTo"/> and
/// <see cref="ICoopPlayers.TryGetSenderHeroId"/>.
/// </summary>
public sealed record PlayerJoined : IEvent;
