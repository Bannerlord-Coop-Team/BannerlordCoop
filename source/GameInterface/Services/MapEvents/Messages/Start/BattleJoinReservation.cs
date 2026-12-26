using Coop.Api.Messaging;
using LiteNetLib;
using System;

namespace GameInterface.Services.MapEvents.Messages.Start;

public readonly struct BattleJoinAccepted : IEvent
{
    public readonly string InstanceId;
    public readonly string ControllerId;
    public readonly Guid ReservationId;
    /// <summary>The joining player's connection.</summary>
    public readonly NetPeer Peer;
    /// <summary>Whether the player loads into the mission. False for a party that only joins the battle.</summary>
    public readonly bool EntersMission;

    public BattleJoinAccepted(string instanceId, string controllerId, Guid reservationId, NetPeer peer, bool entersMission)
    {
        InstanceId = instanceId;
        ControllerId = controllerId;
        ReservationId = reservationId;
        Peer = peer;
        EntersMission = entersMission;
    }
}

public readonly struct BattleJoinCancelled : IEvent
{
    public readonly string InstanceId;
    public readonly string ControllerId;
    public readonly Guid ReservationId;

    public BattleJoinCancelled(string instanceId, string controllerId, Guid reservationId = default)
    {
        InstanceId = instanceId;
        ControllerId = controllerId;
        ReservationId = reservationId;
    }
}
