using Common;
using HarmonyLib;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Quests.LordsNeedsTutor.Patches;

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(LordsNeedsTutorIssueBehavior), nameof(LordsNeedsTutorIssueBehavior.OnCheckForIssue))]
internal class TutorIssueGenerationPatch
{
    // Only the server generates offers so every client receives the same pupil.
    private static bool Prefix() => ModInformation.IsServer;
}
