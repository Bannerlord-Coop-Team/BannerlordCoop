using GameInterface.Services;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MapEvents.PlayerPartyInteractions;

internal interface IPlayerPartyHostileEncounterService : IGameAbstraction
{
    bool CanStartHostileEncounter(PartyBase initiatorParty, PartyBase responderParty);
    bool TryStartHostileEncounter(string sessionId, string initiatorPartyId, string responderPartyId, bool responderSurrenders);
    bool CanStartPracticeBattle(PartyBase initiatorParty, PartyBase responderParty);
    // [Server] Creates and marks the battle, which can reach clients as it is created; only Started, sent once it has an id, opens it.
    bool TryPreparePracticeBattle(string sessionId, string initiatorPartyId, string responderPartyId, out string mapEventId);
    void SendPracticeBattleStarted(string sessionId, string initiatorPartyId, string responderPartyId, string mapEventId);
}
