using Common.Messaging;
using ProtoBuf;

namespace Missions.Messages;

/// <summary>The selected survivor returns its verified, untouched split to the host.</summary>
[ProtoContract(SkipConstructor = true)]
public class NetworkInitialArmyLayout : IEvent
{
    [ProtoMember(1)] public readonly string InstanceId;
    [ProtoMember(2)] public readonly string ControllerId;
    [ProtoMember(3)] public readonly int HostEpoch;
    [ProtoMember(4)] public readonly NetworkArmyDeployment InitialLayout;

    public NetworkInitialArmyLayout(string instanceId, string controllerId, int hostEpoch, NetworkArmyDeployment initialLayout)
    {
        InstanceId = instanceId;
        ControllerId = controllerId;
        HostEpoch = hostEpoch;
        InitialLayout = initialLayout;
    }
}
