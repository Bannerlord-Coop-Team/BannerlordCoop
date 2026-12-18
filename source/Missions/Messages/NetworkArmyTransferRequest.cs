using Common.Messaging;
using ProtoBuf;
using System;

namespace Missions.Messages;

/// <summary>The source commander selects formations and a count. Only the host selects the surviving agents.</summary>
[ProtoContract(SkipConstructor = true)]
public class NetworkArmyTransferRequest : ICommand
{
    [ProtoMember(1)] public readonly string InstanceId;
    [ProtoMember(2)] public readonly int HostEpoch;
    [ProtoMember(3)] public readonly string ControllerId;
    [ProtoMember(4)] public readonly Guid RequestId;
    [ProtoMember(5)] public readonly int[] Sources;
    [ProtoMember(6)] public readonly int Destination;
    [ProtoMember(7)] public readonly int Count;

    public NetworkArmyTransferRequest(string instanceId, int hostEpoch, string controllerId, int[] sources, int destination, int count)
    {
        InstanceId = instanceId;
        HostEpoch = hostEpoch;
        ControllerId = controllerId;
        RequestId = Guid.NewGuid();
        Sources = sources;
        Destination = destination;
        Count = count;
    }
}

/// <summary>The latest host-confirmed destination and ridden mount for one soldier.</summary>
[ProtoContract(SkipConstructor = true)]
public class ArmyTransfer
{
    [ProtoMember(1)] public readonly Guid AgentId;
    [ProtoMember(2)] public readonly int Slot;
    [ProtoMember(3)] public readonly long Revision;
    [ProtoMember(4)] public readonly Guid MountId;

    public ArmyTransfer(Guid agentId, int slot, long revision, Guid mountId)
    {
        AgentId = agentId;
        Slot = slot;
        Revision = revision;
        MountId = mountId;
    }
}
