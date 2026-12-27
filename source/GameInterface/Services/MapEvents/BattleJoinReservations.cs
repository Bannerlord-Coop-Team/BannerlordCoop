using Coop.Api.Messaging;
using GameInterface.Services.MapEvents.Messages.Start;
using LiteNetLib;
using System;

namespace GameInterface.Services.MapEvents;

/// <summary>[Server] Makes a battle wait for a player who is joining it, until they enter its mission or the join is taken
/// back (BR-017).</summary>
public interface IBattleJoinReservations
{
    /// <summary>Reserves a join and returns its id. <paramref name="entersMission"/> is false for a party that only joins
    /// the battle.</summary>
    Guid Reserve(string mapEventId, string controllerId, NetPeer peer, bool entersMission);

    /// <summary>Takes back one of the player's joins for the battle, or all of them without a reservation id.</summary>
    void Cancel(string mapEventId, string controllerId, Guid reservationId = default);
}

/// <inheritdoc cref="IBattleJoinReservations"/>
internal class BattleJoinReservations : IBattleJoinReservations
{
    private readonly IMessageBroker messageBroker;

    public BattleJoinReservations(IMessageBroker messageBroker)
    {
        this.messageBroker = messageBroker;
    }

    public Guid Reserve(string mapEventId, string controllerId, NetPeer peer, bool entersMission)
    {
        var reservationId = Guid.NewGuid();
        messageBroker.Publish(this, new BattleJoinAccepted(mapEventId, controllerId, reservationId, peer, entersMission));
        return reservationId;
    }

    public void Cancel(string mapEventId, string controllerId, Guid reservationId = default) =>
        messageBroker.Publish(this, new BattleJoinCancelled(mapEventId, controllerId, reservationId));
}
