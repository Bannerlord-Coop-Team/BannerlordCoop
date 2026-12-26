using Coop.Api.Messaging;
using ProtoBuf;

namespace Missions.Messages;

/// <summary>A campaign disconnect while loading can precede membership in the mission mesh.</summary>
[ProtoContract(SkipConstructor = true)]
public class NetworkBattleMemberAbsent : IEvent
{
    [ProtoMember(1)] public readonly string InstanceId;
    [ProtoMember(2)] public readonly string ControllerId;

    public NetworkBattleMemberAbsent(string instanceId, string controllerId)
    {
        InstanceId = instanceId;
        ControllerId = controllerId;
    }
}
