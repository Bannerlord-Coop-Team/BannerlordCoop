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
    private static bool Prefix() => ModInformation.IsServer;
}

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
