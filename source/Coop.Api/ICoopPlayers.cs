using System;
using System.Collections.Generic;

namespace Coop.Api;

/// <summary>
/// Finds which heroes, parties and clans belong to players, and which player sent a message. It also acts on a player:
/// runs code as them, shows them a message or disconnects them. Heroes are passed by network id, which
/// <see cref="ICoopObjects"/> converts to and from the game object.
/// </summary>
public interface ICoopPlayers
{
    /// <summary>The network ids of every player's hero, connected or not.</summary>
    IReadOnlyCollection<string> HeroIds { get; }

    /// <summary>True when the hero, party or clan belongs to a player instead of the AI.</summary>
    bool IsPlayerControlled(object obj);

    /// <summary>
    /// True when the player who owns the hero is connected. Only the server tracks connections, so this is always
    /// false on a client.
    /// </summary>
    bool IsConnected(string heroId);

    /// <summary>
    /// On the server, checks that the client that sent a message controls the hero, so a handler can ignore a request
    /// made for another player's hero. Pass the message's payload <see cref="Coop.Api.Messaging.MessagePayload{T}.Who"/>
    /// as <paramref name="sender"/>. Logs a warning when it doesn't.
    /// </summary>
    bool IsSenderControllingHero(object sender, string heroId);

    /// <summary>
    /// On the server, checks that the client that sent a message controls the party. Pass the message's payload
    /// <see cref="Coop.Api.Messaging.MessagePayload{T}.Who"/> as <paramref name="sender"/>. Logs a warning when it doesn't.
    /// </summary>
    bool IsSenderControllingParty(object sender, string mobilePartyId);

    /// <summary>
    /// On the server, gets the network id of the hero controlled by the client that sent a message. Pass the message's
    /// payload <see cref="Coop.Api.Messaging.MessagePayload{T}.Who"/> as <paramref name="sender"/>.
    /// </summary>
    bool TryGetSenderHeroId(object sender, out string heroId);

    /// <summary>
    /// On the server, runs code as the player who owns the hero until <paramref name="scope"/> is disposed, so
    /// <c>Hero.MainHero</c>, <c>Clan.PlayerClan</c> and <c>MobileParty.MainParty</c> mean that player. Use it on the
    /// game thread, in a <c>using</c>. False when the hero isn't a player's.
    /// </summary>
    bool TryActAsPlayer(string heroId, out IDisposable scope);

    /// <summary>
    /// On the server, shows <paramref name="text"/> in the message list of the player who owns the hero. False when
    /// that player isn't connected.
    /// </summary>
    bool ShowMessage(string heroId, string text);

    /// <summary>
    /// On the server, disconnects the player who owns the hero and shows them <paramref name="reason"/>. A reason
    /// longer than 120 characters is cut to fit. False when that player isn't connected.
    /// </summary>
    bool Disconnect(string heroId, string reason);
}
