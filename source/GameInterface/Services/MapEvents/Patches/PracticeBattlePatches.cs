using HarmonyLib;
using SandBox.GameComponents;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MapEvents.Patches;

/// <summary>The sandbox model's chance that a downed agent dies is zero in a practice battle, so it knocks agents out.
/// A mod that replaces this model still decides deaths; the server then records their reported kills as wounds.</summary>
[HarmonyPatch(typeof(SandboxAgentDecideKilledOrUnconsciousModel), nameof(SandboxAgentDecideKilledOrUnconsciousModel.GetAgentStateProbability))]
internal static class PracticeBattleKnockoutPatch
{
    private static void Postfix(ref float __result)
    {
        if (PracticeBattles.IsPracticeBattle(PlayerEncounter.Battle))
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
        var battle = side1?.MapEvent ?? side2?.MapEvent;
        if ((side2?.MapEvent ?? battle) == battle && PracticeBattles.IsPracticeBattle(battle))
            __result = true;
    }
}
