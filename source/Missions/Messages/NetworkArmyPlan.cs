using Common.Messaging;
using ProtoBuf;
using System;

namespace Missions.Messages;

public enum ArmyPlanPhase
{
    Editing,
    Frozen,
    Active,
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

    public NetworkArmyPlan(NetworkArmyDeployment layout, int hostEpoch, int revision, ArmyClaim[] claims,
        ArmyPlanPhase phase = ArmyPlanPhase.Editing, string[] departed = null, string[] fallen = null,
        ArmyTransfer[] transfers = null)
    {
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

[ProtoContract(SkipConstructor = true)]
public class NetworkArmyClaimRequest : ICommand
{
    [ProtoMember(1)] public readonly string InstanceId;
    [ProtoMember(2)] public readonly string LeaderId;
    [ProtoMember(3)] public readonly int HostEpoch;
    [ProtoMember(4)] public readonly ArmyClaim Claim;

    public NetworkArmyClaimRequest(string instanceId, string leaderId, int hostEpoch, ArmyClaim claim)
    {
        InstanceId = instanceId;
        LeaderId = leaderId;
        HostEpoch = hostEpoch;
        Claim = claim;
    }
}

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

/// <summary>Members acknowledge the frozen revision. A successor asks them to attach their last host decision.</summary>
[ProtoContract(SkipConstructor = true)]
public class NetworkArmyReport : IEvent
{
    [ProtoMember(1)] public readonly string InstanceId;
    [ProtoMember(2)] public readonly string ControllerId;
    [ProtoMember(3)] public readonly int HostEpoch;
    [ProtoMember(4)] public readonly int AppliedRevision;
    [ProtoMember(5)] public readonly NetworkArmyPlan LastPlan;

    public NetworkArmyReport(string instanceId, string controllerId, int hostEpoch, int appliedRevision,
        NetworkArmyPlan lastPlan = null)
    {
        InstanceId = instanceId;
        ControllerId = controllerId;
        HostEpoch = hostEpoch;
        AppliedRevision = appliedRevision;
        LastPlan = lastPlan;
    }
}

[ProtoContract(SkipConstructor = true)]
public class NetworkRequestArmyPlan : ICommand
{
    [ProtoMember(1)] public readonly string InstanceId;
    [ProtoMember(2)] public readonly string HostId;
    [ProtoMember(3)] public readonly int HostEpoch;

    public NetworkRequestArmyPlan(string instanceId, string hostId, int hostEpoch)
    {
        InstanceId = instanceId;
        HostId = hostId;
        HostEpoch = hostEpoch;
    }
}
