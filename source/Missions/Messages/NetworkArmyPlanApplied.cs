using Coop.Api.Messaging;
using ProtoBuf;

namespace Missions.Messages;

/// <summary>Confirms application of the host's initial or frozen revision.</summary>
[ProtoContract(SkipConstructor = true)]
public class NetworkArmyPlanApplied : IEvent
{
    [ProtoMember(1)] public readonly string InstanceId;
    [ProtoMember(2)] public readonly string ControllerId;
    [ProtoMember(3)] public readonly int HostEpoch;
    [ProtoMember(4)] public readonly int AppliedRevision;

    public NetworkArmyPlanApplied(string instanceId, string controllerId, int hostEpoch, int appliedRevision)
    {
        InstanceId = instanceId;
        ControllerId = controllerId;
        HostEpoch = hostEpoch;
        AppliedRevision = appliedRevision;
    }
}
