using Coop.Api.Messaging;
using GameInterface.Services.MapEvents.TroopSupply;
using ProtoBuf;

namespace Missions.Messages;

/// <summary>The host supplies its regranted parties to one surviving layout provider.</summary>
[ProtoContract(SkipConstructor = true)]
public class NetworkRequestInitialArmyLayout : ICommand
{
    [ProtoMember(1)] public readonly string InstanceId;
    [ProtoMember(2)] public readonly int HostEpoch;
    [ProtoMember(3)] public readonly PartyReserve[] HostGrants;

    public NetworkRequestInitialArmyLayout(string instanceId, int hostEpoch, PartyReserve[] hostGrants)
    {
        InstanceId = instanceId;
        HostEpoch = hostEpoch;
        HostGrants = hostGrants;
    }
}
