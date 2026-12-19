using Coop.Api.Messaging;
using ProtoBuf;

namespace Missions.Messages;

/// <summary>A newly elected host asks each surviving member for its last decision.</summary>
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
