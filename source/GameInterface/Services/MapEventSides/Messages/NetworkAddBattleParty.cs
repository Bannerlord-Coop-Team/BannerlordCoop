using Common.Messaging;
using ProtoBuf;

namespace GameInterface.Services.MapEventSides.Messages;

[ProtoContract]
public readonly struct NetworkAddBattleParty : ICommand
{
    [ProtoMember(1)]
    public readonly string MapEventSideId;
    [ProtoMember(2)]
    public readonly string MapEventPartyId;
    [ProtoMember(3)]
    public readonly string PartyId;

    [ProtoMember(4)]
    public readonly string JoinRequestId;

    public NetworkAddBattleParty(string mapEventSideId, string mapEventPartyId, string partyId, string joinRequestId = null)
    {
        MapEventSideId = mapEventSideId;
        MapEventPartyId = mapEventPartyId;
        PartyId = partyId;
        JoinRequestId = joinRequestId;
    }
}
