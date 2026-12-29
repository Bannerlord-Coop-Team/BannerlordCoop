using GameInterface.Services.Clans.Extensions;
using HarmonyLib;
using Issue = TaleWorlds.CampaignSystem.Issues.LordsNeedsTutorIssueBehavior.LordsNeedsTutorIssue;

namespace GameInterface.Services.Issues.Quests.LordsNeedsTutor.Patches;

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
