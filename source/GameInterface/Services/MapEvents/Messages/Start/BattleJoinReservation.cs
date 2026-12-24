using Coop.Api.Messaging;
using System;

namespace GameInterface.Services.MapEvents.Messages.Start;

public readonly struct BattleJoinAccepted : IEvent
{
    public readonly string InstanceId;
    public readonly string ControllerId;
    public readonly Guid ReservationId;
    /// <summary>Whether the server sends the player into the mission. False for a party that only joins the battle.</summary>
    public readonly bool MissionStartSent;

    public BattleJoinAccepted(string instanceId, string controllerId, Guid reservationId, bool missionStartSent = false)
    {
        InstanceId = instanceId;
        ControllerId = controllerId;
        ReservationId = reservationId;
        MissionStartSent = missionStartSent;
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
