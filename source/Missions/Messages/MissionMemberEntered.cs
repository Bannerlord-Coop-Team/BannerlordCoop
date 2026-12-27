using Coop.Api.Messaging;
using System;

namespace Missions.Messages;

/// <summary>[Server, local, game thread] A controller entered after server membership was updated.</summary>
public readonly struct MissionMemberEntered : IEvent
{
    public readonly string ControllerId;
    public readonly string InstanceId;
    public readonly bool IsFirstMember;

    /// <summary>The battle start the controller got in from, or empty when the entry names none.</summary>
    public readonly Guid StartReservationId;

    public MissionMemberEntered(string controllerId, string instanceId, bool isFirstMember, Guid startReservationId = default)
    {
        ControllerId = controllerId;
        InstanceId = instanceId;
        IsFirstMember = isFirstMember;
        StartReservationId = startReservationId;
    }
}
