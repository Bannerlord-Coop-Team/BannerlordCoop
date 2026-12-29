using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.Issues.Quests.RivalGangMovingIn.Messages;

/// <summary>A fighter fled the owner's dialogue mission before the result was sent.</summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct RequestRivalGangRout : ICommand
{
    [ProtoMember(1)] public readonly string MapEventPartyId;
    [ProtoMember(2)] public readonly int TroopSeed;

    public RequestRivalGangRout(string mapEventPartyId, int troopSeed)
    {
        MapEventPartyId = mapEventPartyId;
        TroopSeed = troopSeed;
    }
}
