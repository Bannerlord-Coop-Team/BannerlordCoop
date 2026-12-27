using Common;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using Quest = TaleWorlds.CampaignSystem.Issues.LordNeedsHorsesIssueBehavior.LordNeedsHorsesIssueQuest;

namespace GameInterface.Services.Issues.Quests.LordNeedsHorses.Patches;

/// <summary>The server already replicated the mounts, gold, renown and journal before the owner's replay.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Quest), nameof(Quest.OnCompleteWithSuccess))]
internal class LordNeedsHorsesSuccessPatch
{
    [HarmonyPrefix]
    private static bool Prefix() => ModInformation.IsServer;
}
