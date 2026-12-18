using Common.Messaging;
using ProtoBuf;
using System;
using TaleWorlds.Core;

namespace Missions.Messages;

[ProtoContract(SkipConstructor = true)]
public class NetworkArmyRoster : IEvent
{
    [ProtoMember(1)] public readonly string InstanceId;
    [ProtoMember(2)] public readonly string ControllerId;
    [ProtoMember(3)] public readonly Guid[] Agents;

    public NetworkArmyRoster(string instanceId, string controllerId, Guid[] agents)
    {
        InstanceId = instanceId;
        ControllerId = controllerId;
        Agents = agents;
    }
}

[ProtoContract(SkipConstructor = true)]
public class NetworkArmyDeployment : IEvent
{
    [ProtoMember(1)] public readonly string InstanceId;
    [ProtoMember(2)] public readonly string LeaderId;
    [ProtoMember(3)] public readonly int Revision;
    [ProtoMember(4)] public readonly ArmyFormation[] Formations;

    public NetworkArmyDeployment(string instanceId, string leaderId, int revision, ArmyFormation[] formations)
    {
        InstanceId = instanceId;
        LeaderId = leaderId;
        Revision = revision;
        Formations = formations;
    }
}

[ProtoContract(SkipConstructor = true)]
public class ArmyFormation
{
    [ProtoMember(1)] public readonly int Slot;
    [ProtoMember(2)] public readonly Guid[] Agents;

    [ProtoMember(3)] public readonly DeploymentFormationClass Class;

    public ArmyFormation(int slot, Guid[] agents, DeploymentFormationClass formationClass)
    {
        Slot = slot;
        Class = formationClass;
        Agents = agents;
    }
}
