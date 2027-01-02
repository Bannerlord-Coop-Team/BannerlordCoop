using GameInterface.Services.Clans.Extensions;
using HarmonyLib;
using Issue = SandBox.Issues.TheSpyPartyIssueQuestBehavior.TheSpyPartyIssue;

namespace GameInterface.Services.Issues.Quests.TheSpyParty.Patches;

/// <summary>Vanilla excludes the local clan. A giver who joins any player's clan loses the issue.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Issue), nameof(Issue.IssueStayAliveConditions))]
internal class TheSpyPartyStayAlivePatch
{
    private static void Postfix(Issue __instance, ref bool __result)
    {
        if (__result && __instance.IssueOwner.Clan.IsPlayerClan()) __result = false;
    }
}
