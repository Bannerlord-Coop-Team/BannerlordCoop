using GameInterface.Configuration;
using GameInterface.Services.MapEvents.PlayerPartyInteractions;
using GameInterface.Services.MobileParties.Extensions;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Localization;

namespace GameInterface.Services.MapEvents;

/// <summary>Who may join a practice battle that has started: any number of players, on either side, and the AI parties of
/// their armies. The server asks before each join, and a client asks to show why its Help options are disabled.</summary>
internal static class PracticeBattleJoinRule
{
    // Built here and not read from the game texts, which the server doesn't load.
    private static readonly TextObject HostOff = new("{=str_coop_practice_battle_host_off}The host needs to turn on practice battles.");
    private static readonly TextObject AtWar = new("{=str_coop_practice_battle_at_war}You are at war with someone in this practice battle.");
    private static readonly TextObject Unavailable = new(
        "{=str_coop_practice_battle_unavailable}Not available right now, for example at sea, in a settlement, in a battle or while one of you is wounded.");

    internal static bool CanJoin(MapEvent practiceBattle, PartyBase party) => GetRefusal(practiceBattle, party) == null;

    /// <summary>Why the party can't join the practice battle, or null when it can.</summary>
    internal static TextObject GetRefusal(MapEvent practiceBattle, PartyBase party)
    {
        if (!ModConfigProvider.ModOptions.PracticeBattlesEnabled) return HostOff;

        var mobileParty = party?.MobileParty;
        if (mobileParty == null || mobileParty.IsCurrentlyAtSea || mobileParty.BesiegedSettlement != null) return Unavailable;

        // An army comes along with its leader, wounded players too. On their own only healthy players join, never an AI party.
        var followsLeader = mobileParty.AttachedTo?.MapEvent == practiceBattle;
        var isHealthyPlayer = mobileParty.IsPlayerParty() && mobileParty.LeaderHero?.IsWounded != true;
        if (!followsLeader && !isHealthyPlayer) return Unavailable;

        return practiceBattle.InvolvedParties.Any(other => PlayerPartyHostileEncounterService.AreHostile(party, other)) ? AtWar : null;
    }

    /// <summary>Whether the party may merge into the army now. Merging puts it on its leader's battle side, so only a player who
    /// may join merges while the leader is in a practice battle.</summary>
    internal static bool CanMergeInto(Army army, MobileParty party)
    {
        var battle = army.LeaderParty?.MapEvent;
        if (!PracticeBattles.IsPracticeBattle(battle)) return true;

        return party.IsPlayerParty() && party.MapEvent == null && CanJoin(battle, party.Party);
    }
}
