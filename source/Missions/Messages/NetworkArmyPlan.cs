using Common.Messaging;
using ProtoBuf;
using System;

namespace Missions.Messages;

/// <summary>The host pairs each accepted layout with the claims still valid for its slots.</summary>
[ProtoContract(SkipConstructor = true)]
public class NetworkArmyPlan : IEvent
{
    [ProtoMember(1)] public readonly NetworkArmyDeployment Layout;
    [ProtoMember(2)] public readonly int HostEpoch;
    [ProtoMember(3)] public readonly int Revision;
    [ProtoMember(4)] public readonly ArmyClaim[] Claims;

    public NetworkArmyPlan(NetworkArmyDeployment layout, int hostEpoch, int revision, ArmyClaim[] claims)
    {
        Layout = layout;
        HostEpoch = hostEpoch;
        Revision = revision;
        Claims = claims;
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
