using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;

namespace GameInterface.Services.MapEvents.PlayerPartyInteractions;

// A stack of regular prisoners offered in a player trade, because vanilla's TransferPrisonerBarterable only holds a hero.
internal class PlayerPartyPrisonerBarterable : PlayerPartyRosterStackBarterable
{
    public PlayerPartyPrisonerBarterable(
        Hero ownerHero,
        Hero otherHero,
        PartyBase ownerParty,
        PartyBase otherParty,
        TroopRosterElement troopRosterElement) : base(ownerHero, otherHero, ownerParty, otherParty, troopRosterElement)
    {
    }
}
