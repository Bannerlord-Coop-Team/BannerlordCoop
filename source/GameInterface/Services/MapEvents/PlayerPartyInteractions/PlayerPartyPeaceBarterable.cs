using GameInterface.Services.Villages.Interfaces;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Localization;

namespace GameInterface.Services.MapEvents.PlayerPartyInteractions;

internal class PlayerPartyPeaceBarterable : PlayerPartyAgreementBarterable
{
    public override TextObject Name => new TextObject("{=coop_player_party_peace_barterable}Peace");
    public override string StringID => "peace_barterable";

    public PlayerPartyPeaceBarterable(
        Hero ownerHero,
        Hero otherHero,
        PartyBase ownerParty,
        PartyBase otherParty) : base(ownerHero, otherHero, ownerParty, otherParty)
    {
    }

    public static bool CanOfferPeace(PartyBase ownerParty, PartyBase otherParty)
    {
        if (ownerParty?.LeaderHero == null || otherParty?.LeaderHero == null)
            return false;

        var ownerFaction = VillageHostileFactionStanceHelper.GetMapFaction(ownerParty);
        var otherFaction = VillageHostileFactionStanceHelper.GetMapFaction(otherParty);
        if (ownerFaction == null || otherFaction == null || ownerFaction == otherFaction)
            return false;

        if (!IsFactionLeader(ownerParty.LeaderHero, ownerFaction))
            return false;

        if (!IsFactionLeader(otherParty.LeaderHero, otherFaction))
            return false;

        return VillageHostileFactionStanceHelper.AreHostile(ownerFaction, otherFaction);
    }

    private static bool IsFactionLeader(Hero hero, IFaction faction)
    {
        if (hero == null || faction == null)
            return false;

        if (faction is Kingdom kingdom)
            return hero.IsKingdomLeader && hero.Clan == kingdom.RulingClan;

        if (faction is Clan clan)
            return clan.Leader == hero;

        return false;
    }
}