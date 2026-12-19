using Coop.Api.Messaging;
using ProtoBuf;

namespace Missions.Messages;

/// <summary>Election reply. A null plan means this member received no decision.</summary>
[ProtoContract(SkipConstructor = true)]
public class NetworkArmyPlanSnapshot : IEvent
{
    [ProtoMember(1)] public readonly string InstanceId;
    [ProtoMember(2)] public readonly string ControllerId;
    [ProtoMember(3)] public readonly int HostEpoch;
    [ProtoMember(4)] public readonly NetworkArmyPlan LastPlan;

    public NetworkArmyPlanSnapshot(string instanceId, string controllerId, int hostEpoch, NetworkArmyPlan lastPlan)
    {
        InstanceId = instanceId;
        ControllerId = controllerId;
        HostEpoch = hostEpoch;
        LastPlan = lastPlan;
    }
}
