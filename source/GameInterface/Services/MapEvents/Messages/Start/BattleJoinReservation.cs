using Common.Messaging;
using System;

namespace GameInterface.Services.MapEvents.Messages.Start;

public readonly struct BattleJoinAccepted : IEvent
{
    public readonly string InstanceId;
    public readonly string ControllerId;
    public readonly Guid ReservationId;
    public readonly bool MissionStartIssued;

    public BattleJoinAccepted(string instanceId, string controllerId, Guid reservationId, bool missionStartIssued = false)
    {
        InstanceId = instanceId;
        ControllerId = controllerId;
        ReservationId = reservationId;
        MissionStartIssued = missionStartIssued;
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

/// <summary>The last pending entrant backed out of a battle with no mission members or result to apply.</summary>
public readonly struct BattleMissionEntryAbandoned : IEvent
{
    public readonly string MapEventId;

    public BattleMissionEntryAbandoned(string mapEventId)
    {
        MapEventId = mapEventId;
    }
}
