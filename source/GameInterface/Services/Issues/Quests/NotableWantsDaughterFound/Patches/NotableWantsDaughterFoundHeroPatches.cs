using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Party;
using Quest = SandBox.Issues.NotableWantsDaughterFoundIssueBehavior.NotableWantsDaughterFoundIssueQuest;

namespace GameInterface.Services.Issues.Quests.NotableWantsDaughterFound.Patches;

/// <summary>Apply the pair's restrictions on the server mirror and guard listeners without a party.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class NotableWantsDaughterFoundHeroPatches
{
    [HarmonyPatch(typeof(IssueBase), nameof(IssueBase.OnHeroCanHaveCampaignIssuesInfoIsRequested))]
    [HarmonyPostfix]
    private static void CanHaveIssues(IssueBase __instance, Hero hero, ref bool result)
    {
        if (__instance.IssueQuest is Quest quest) quest.OnHeroCanHaveCampaignIssuesInfoIsRequested(hero, ref result);
    }

    [HarmonyPatch(typeof(IssueBase), nameof(IssueBase.OnHeroCanMoveToSettlementInfoIsRequested))]
    [HarmonyPostfix]
    private static void CanMove(IssueBase __instance, Hero hero, ref bool result)
    {
        if (__instance.IssueQuest is Quest quest) quest.OnHeroCanMoveToSettlementInfoIsRequested(hero, ref result);
    }

    [HarmonyPatch(typeof(Quest), nameof(Quest.CanHeroDie))]
    [HarmonyPrefix]
    private static bool CanDie() => MobileParty.MainParty != null;

    [HarmonyPatch(typeof(Quest), nameof(Quest.OnSettlementLeft))]
    [HarmonyPrefix]
    private static bool Left(MobileParty party) => party != null && MobileParty.MainParty != null;
}
