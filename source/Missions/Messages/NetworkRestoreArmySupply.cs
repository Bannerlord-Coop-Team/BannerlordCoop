using Common.Messaging;
using GameInterface.Services.MapEvents.TroopSupply;
using ProtoBuf;

namespace Missions.Messages;

/// <summary>The first returning supplier can field parties whose private copies disappeared.</summary>
[ProtoContract(SkipConstructor = true)]
public class NetworkRestoreArmySupply : ICommand
{
    [ProtoMember(1)] public readonly string InstanceId;
    [ProtoMember(2)] public readonly int HostEpoch;
    [ProtoMember(3)] public readonly PartyReserve[] HostGrants;
    [ProtoMember(4)] public readonly string[] LostPreviews;

    public NetworkRestoreArmySupply(string instanceId, int hostEpoch, PartyReserve[] hostGrants, string[] lostPreviews)
    {
        InstanceId = instanceId;
        HostEpoch = hostEpoch;
        HostGrants = hostGrants;
        LostPreviews = lostPreviews;
    }
}
