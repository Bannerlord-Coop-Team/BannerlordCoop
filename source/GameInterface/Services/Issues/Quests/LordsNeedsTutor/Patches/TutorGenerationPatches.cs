using Common;
using GameInterface.Services.Clans.Extensions;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using Issue = TaleWorlds.CampaignSystem.Issues.LordsNeedsTutorIssueBehavior.LordsNeedsTutorIssue;

namespace GameInterface.Services.Issues.Quests.LordsNeedsTutor.Patches;

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(LordsNeedsTutorIssueBehavior), nameof(LordsNeedsTutorIssueBehavior.OnCheckForIssue))]
internal class TutorIssueGenerationPatch
{
    // Only the server generates offers so every client receives the same pupil.
    private static bool Prefix() => ModInformation.IsServer;
}

// Extend vanilla's local-clan exclusion to every player's clan for both the giver and the pupil.
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Issue), nameof(Issue.IssueStayAliveConditions))]
internal class TutorPlayerClanStayAlivePatch
{
    private static void Postfix(Issue __instance, ref bool __result)
    {
        if (__result && (__instance.IssueOwner.Clan.IsPlayerClan() || __instance._youngHero.Clan.IsPlayerClan()))
            __result = false;
    }
}
