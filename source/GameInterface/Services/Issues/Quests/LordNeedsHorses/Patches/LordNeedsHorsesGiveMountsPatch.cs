using Common;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using Quest = TaleWorlds.CampaignSystem.Issues.LordNeedsHorsesIssueBehavior.LordNeedsHorsesIssueQuest;

namespace GameInterface.Services.Issues.Quests.LordNeedsHorses.Patches;

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Quest), nameof(Quest.GiveMounts))]
internal class LordNeedsHorsesGiveMountsPatch
{
    // LordNeedsHorsesSuccessPatch skips the only caller on clients. This keeps GiveMounts itself server-only.
    [HarmonyPrefix]
    private static bool Prefix()
    {
        return ModInformation.IsServer;
    }
}
