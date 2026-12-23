using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;

namespace GameInterface.Services.MapEvents.PlayerPartyInteractions;

internal class PlayerPartyTroopBarterable : PlayerPartyRosterStackBarterable
{
    public PlayerPartyTroopBarterable(
        Hero ownerHero,
        Hero otherHero,
        PartyBase ownerParty,
        PartyBase otherParty,
        TroopRosterElement troopRosterElement) : base(ownerHero, otherHero, ownerParty, otherParty, troopRosterElement)
    {
    }
}
