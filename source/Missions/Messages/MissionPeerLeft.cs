using Coop.Api.Messaging;
using ProtoBuf;

namespace Missions.Messages;

/// <summary>
/// The server tells the remaining members which controller left the mission. A naval disconnect also counts as a leave.
/// </summary>
[ProtoContract]
public readonly struct MissionPeerLeft : IEvent
{
    [ProtoMember(1)]
    public readonly string ControllerId;

    [ProtoMember(2)]
    public readonly string InstanceId;

    public MissionPeerLeft(string controllerId, string instanceId)
    {
        ControllerId = controllerId;
        InstanceId = instanceId;
    }
}
