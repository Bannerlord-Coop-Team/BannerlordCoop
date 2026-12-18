using Common.Messaging;
using ProtoBuf;
using System;

namespace Missions.Messages;

public enum ArmyPlanPhase
{
    Initial = 3,
    Editing = 0,
    Frozen = 1,
    Active = 2,
}

/// <summary>The host pairs each accepted layout with the claims still valid for its slots.</summary>
[ProtoContract(SkipConstructor = true)]
public class NetworkArmyPlan : IEvent
{
    [ProtoMember(1)] public readonly NetworkArmyDeployment Layout;
    [ProtoMember(2)] public readonly int HostEpoch;
    [ProtoMember(3)] public readonly int Revision;
    [ProtoMember(4)] public readonly ArmyClaim[] Claims;

    [ProtoMember(5)] public readonly ArmyPlanPhase Phase;

    [ProtoMember(6)] public readonly string[] Departed;
    [ProtoMember(7)] public readonly string[] Fallen;

    [ProtoMember(8)] public readonly ArmyTransfer[] Transfers;

    // A fully disconnected army can commit to AI without anyone having created a layout.
    [ProtoMember(9)] private readonly string instanceId;
    [ProtoMember(10)] private readonly string leaderId;
    public string InstanceId => Layout?.InstanceId ?? instanceId;
    public string LeaderId => Layout?.LeaderId ?? leaderId;

    public bool IsNewerThan(NetworkArmyPlan other) =>
        other == null || HostEpoch > other.HostEpoch || (HostEpoch == other.HostEpoch && Revision > other.Revision);

    public NetworkArmyPlan WithMembership(string[] departed, string[] fallen) =>
        new(Layout, HostEpoch, Revision, Claims, Phase, departed, fallen, Transfers, InstanceId, LeaderId);

    public NetworkArmyPlan(NetworkArmyDeployment layout, int hostEpoch, int revision, ArmyClaim[] claims,
        ArmyPlanPhase phase = ArmyPlanPhase.Editing, string[] departed = null, string[] fallen = null,
        ArmyTransfer[] transfers = null, string instanceId = null, string leaderId = null)
    {
        if (layout == null)
        {
            this.instanceId = instanceId;
            this.leaderId = leaderId;
        }
        Layout = layout;
        HostEpoch = hostEpoch;
        Revision = revision;
        Claims = claims;
        Phase = phase;
        Departed = departed;
        Fallen = fallen;
        Transfers = transfers;
    }
}

/// <summary>A hero's captain or support seat, valid until the slot is rebuilt. A negative slot releases it.</summary>
[ProtoContract(SkipConstructor = true)]
public class ArmyClaim
{
    [ProtoMember(1)] public readonly string ControllerId;
    [ProtoMember(2)] public readonly Guid AgentId;
    [ProtoMember(3)] public readonly int Slot;
    [ProtoMember(4)] public readonly int Generation;
    [ProtoMember(5)] public readonly bool Captain;

    public ArmyClaim(string controllerId, Guid agentId, int slot, int generation, bool captain)
    {
        ControllerId = controllerId;
        AgentId = agentId;
        Slot = slot;
        Generation = generation;
        Captain = captain;
    }
}
