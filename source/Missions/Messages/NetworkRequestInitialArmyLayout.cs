using Common.Messaging;
using GameInterface.Services.MapEvents.TroopSupply;
using ProtoBuf;

namespace Missions.Messages;

/// <summary>The host supplies its regranted parties to one surviving layout provider.</summary>
[ProtoContract(SkipConstructor = true)]
public class NetworkRequestInitialArmyLayout : ICommand
{
    [ProtoMember(1)] public readonly string InstanceId;
    [ProtoMember(2)] public readonly string HostId;
    [ProtoMember(3)] public readonly int HostEpoch;
    [ProtoMember(4)] public readonly PartyReserve[] HostGrants;

    public NetworkRequestInitialArmyLayout(string instanceId, string hostId, int hostEpoch, PartyReserve[] hostGrants)
    {
        InstanceId = instanceId;
        HostId = hostId;
        HostEpoch = hostEpoch;
        HostGrants = hostGrants;
    }
}
