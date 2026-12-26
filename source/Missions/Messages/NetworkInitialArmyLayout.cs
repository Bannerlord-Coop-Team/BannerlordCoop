using Coop.Api.Messaging;
using ProtoBuf;

namespace Missions.Messages;

/// <summary>The selected survivor returns its verified, untouched split to the host.</summary>
[ProtoContract(SkipConstructor = true)]
public class NetworkInitialArmyLayout : IEvent
{
    [ProtoMember(1)] public readonly string InstanceId;
    [ProtoMember(2)] public readonly string ControllerId;
    [ProtoMember(3)] public readonly int HostEpoch;
    [ProtoMember(4)] public readonly NetworkArmyLayout InitialLayout;

    public NetworkInitialArmyLayout(string instanceId, string controllerId, int hostEpoch, NetworkArmyLayout initialLayout)
    {
        InstanceId = instanceId;
        ControllerId = controllerId;
        HostEpoch = hostEpoch;
        InitialLayout = initialLayout;
    }
}
