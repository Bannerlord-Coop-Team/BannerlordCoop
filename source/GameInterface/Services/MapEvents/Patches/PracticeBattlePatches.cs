using HarmonyLib;
using Helpers;
using SandBox.GameComponents;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MapEvents.Patches;

/// <summary>The sandbox model's chance that a downed agent dies is zero in a practice battle, so it knocks agents out.
/// A mod that replaces this model still decides deaths; the server then records their reported kills as wounds.</summary>
[HarmonyPatch(typeof(SandboxAgentDecideKilledOrUnconsciousModel), nameof(SandboxAgentDecideKilledOrUnconsciousModel.GetAgentStateProbability))]
internal static class PracticeBattleKnockoutPatch
{
    private static void Postfix(ref float __result)
    {
        if (PracticeBattles.IsInPracticeMission)
            __result = 0f;
    }
}

/// <summary>
/// Parties in the same practice battle do nothing hostile to each other, nor does a party that is only joining it, so the
/// battle menu doesn't warn of a war.
/// </summary>
[HarmonyPatch(typeof(DefaultEncounterModel), nameof(DefaultEncounterModel.IsEncounterExemptFromHostileActions))]
internal static class PracticeBattleNoHostileActionPatch
{
    private static void Postfix(PartyBase side1, PartyBase side2, ref bool __result)
    {
        var battle1 = side1?.MapEvent;
        var battle2 = side2?.MapEvent;
        if (battle1 != null && battle2 != null && battle1 != battle2) return;

        if (PracticeBattles.IsPractice(battle1 ?? battle2))
            __result = true;
    }
}

/// <summary>
/// The sides can go to war and make peace again while they practise. The game would then mark their battle as over and hold
/// its attackers. The rest of the method only stops sieges, raids and chases, and nobody in a practice battle is at one: a
/// besieger can't take part, only players lead, and the AI parties with them just follow.
/// </summary>
[HarmonyPatch(typeof(FactionHelper), nameof(FactionHelper.FinishAllRelatedHostileActionsOfNobleToFaction))]
internal static class PracticeBattlePeacePatch
{
    private static bool Prefix(Hero noble) => !PracticeBattles.IsPractice(noble.PartyBelongedTo?.MapEvent);
}

/// <summary>Skips every campaign listener that would reward, heal or count a battle, when a practice battle ends.</summary>
[HarmonyPatch]
internal static class PracticeBattleEndListenersPatch
{
    // Harmony stops the patching with an error when a listener here is not found.
    private static IEnumerable<MethodBase> TargetMethods()
    {
        // Relations for a real win: Oratory, Warlord, a defended raid, helped villagers and caravans.
        yield return AccessTools.Method(typeof(CharacterRelationCampaignBehavior), nameof(CharacterRelationCampaignBehavior.OnMapEventEnded));
        // XP for the wounded and horses for the dead, with the right medicine perks.
        yield return AccessTools.Method(typeof(CampaignBattleRecoveryBehavior), nameof(CampaignBattleRecoveryBehavior.OnMapEventEnded));
        // The casualties of a war between the sides, which may start during a practice battle.
        yield return AccessTools.Method(typeof(CampaignWarManagerBehavior), nameof(CampaignWarManagerBehavior.MapEventEnded));
        // Both sides slower on the map after losses.
        yield return AccessTools.Method(typeof(DisorganizedStateCampaignBehavior), nameof(DisorganizedStateCampaignBehavior.OnMapEventEnd));
        // An AI lord's gold spent on upgrades.
        yield return AccessTools.Method(typeof(PartyUpgraderCampaignBehavior), nameof(PartyUpgraderCampaignBehavior.MapEventEnded));
        // Healing for the winner, who would end up healthier than before.
        yield return AccessTools.Method(typeof(PartyHealCampaignBehavior), nameof(PartyHealCampaignBehavior.OnBattleEndCheckPerkEffects));
    }

    private static bool Prefix(MapEvent mapEvent) => !PracticeBattles.IsPractice(mapEvent);
}
