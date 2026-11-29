using Common.Messaging;
using ProtoBuf;

namespace GameInterface.Services.MapEvents.Messages.Leave;

// [Server -> All] Apply a party's authoritative removal from its battle participation.
[ProtoContract(SkipConstructor = true)]
public readonly struct NetworkPartyLeftBattle : ICommand
{
    [ProtoMember(1)]
    public readonly string PartyId;
    [ProtoMember(2)]
    public readonly bool LeaveSiege;
    [ProtoMember(3)]
    public readonly bool FinishLocalMenus;

    [ProtoMember(4)]
    public readonly string ExpectedMapEventPartyId;

    public NetworkPartyLeftBattle(
        string partyId,
        bool leaveSiege = false,
        bool finishLocalMenus = true,
        string expectedMapEventPartyId = null)
    {
        PartyId = partyId;
        LeaveSiege = leaveSiege;
        FinishLocalMenus = finishLocalMenus;
        ExpectedMapEventPartyId = expectedMapEventPartyId;
    }
}
