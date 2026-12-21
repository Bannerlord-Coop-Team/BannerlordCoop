using Coop.Api.Messaging;
using GameInterface.Services.Inventory.Data;
using GameInterface.Services.MapEvents.Data;
using GameInterface.Services.TroopRosters.Data;
using ProtoBuf;

namespace GameInterface.Services.MapEvents.Messages.Conversation;

[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkPlayerPartyTradeOfferUpdated : ICommand
{
    [ProtoMember(1)]
    public readonly string SessionId;
    [ProtoMember(2)]
    public readonly string PartyId;
    [ProtoMember(3)]
    public readonly ItemRosterElementData[] OfferedItems;
    [ProtoMember(4)]
    public readonly TroopRosterElementData[] OfferedTroops;
    [ProtoMember(5)]
    public readonly int OfferedGold;
    [ProtoMember(6)]
    public readonly string[] OfferedFiefs;
    [ProtoMember(7)]
    public readonly TroopRosterElementData[] OfferedPrisoners;
    [ProtoMember(8)]
    public readonly bool OfferedPeace;
    [ProtoMember(9)]
    public readonly PlayerPartyMarriageOfferData[] OfferedMarriages;
    [ProtoMember(10)]
    public readonly bool OfferedBloodFeudSettlement;
    [ProtoMember(11)]
    public readonly string[] OfferedShips;

    public NetworkPlayerPartyTradeOfferUpdated(
        string sessionId,
        string partyId,
        ItemRosterElementData[] offeredItems,
        TroopRosterElementData[] offeredTroops,
        int offeredGold = 0,
        string[] offeredFiefs = null,
        TroopRosterElementData[] offeredPrisoners = null,
        bool offeredPeace = false,
        PlayerPartyMarriageOfferData[] offeredMarriages = null,
        bool offeredBloodFeudSettlement = false,
        string[] offeredShips = null)
    {
        SessionId = sessionId;
        PartyId = partyId;
        OfferedItems = offeredItems ?? new ItemRosterElementData[0];
        OfferedTroops = offeredTroops ?? new TroopRosterElementData[0];
        OfferedGold = offeredGold;
        OfferedFiefs = offeredFiefs ?? new string[0];
        OfferedPrisoners = offeredPrisoners ?? new TroopRosterElementData[0];
        OfferedPeace = offeredPeace;
        OfferedMarriages = offeredMarriages ?? System.Array.Empty<PlayerPartyMarriageOfferData>();
        OfferedBloodFeudSettlement = offeredBloodFeudSettlement;
        OfferedShips = offeredShips ?? System.Array.Empty<string>();
    }
}
