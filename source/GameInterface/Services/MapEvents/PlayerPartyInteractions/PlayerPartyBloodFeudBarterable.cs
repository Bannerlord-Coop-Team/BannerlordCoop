using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Localization;

namespace GameInterface.Services.MapEvents.PlayerPartyInteractions;

/// <summary>
/// Ends a blood feud between two player clans once both clan leaders offer it in a trade
/// </summary>
internal class PlayerPartyBloodFeudBarterable : PlayerPartyAgreementBarterable
{
    public const string Id = "end_blood_feud_barterable";

    public override TextObject Name => GameTexts.FindText("str_coop_player_party_blood_feud_barterable");
    public override string StringID => Id;

    public PlayerPartyBloodFeudBarterable(
        Hero ownerHero,
        Hero otherHero,
        PartyBase ownerParty,
        PartyBase otherParty) : base(ownerHero, otherHero, ownerParty, otherParty)
    {
    }

    // A client only has its own clan's feud flags, and a feud between player clans is on both of them
    public static bool CanOffer(PartyBase ownerParty, PartyBase otherParty)
    {
        if (!TryGetLeaderClans(ownerParty, otherParty, out var ownerClan, out var otherClan)) return false;

        return ownerClan.HasBloodFeudWithPlayer || otherClan.HasBloodFeudWithPlayer;
    }

    // Ending a feud is each clan's decision, so both players must lead the clans in it
    public static bool TryGetLeaderClans(PartyBase ownerParty, PartyBase otherParty, out Clan ownerClan, out Clan otherClan)
    {
        Hero ownerHero = ownerParty?.LeaderHero;
        Hero otherHero = otherParty?.LeaderHero;
        ownerClan = ownerHero?.Clan;
        otherClan = otherHero?.Clan;

        if (ownerClan == null || otherClan == null || ownerClan == otherClan) return false;

        return ownerHero.IsClanLeader && otherHero.IsClanLeader;
    }
}
