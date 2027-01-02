using Common;
using HarmonyLib;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Party;
using Quest = TaleWorlds.CampaignSystem.Issues.LandlordNeedsAccessToVillageCommonsIssueBehavior.LandlordNeedsAccessToVillageCommonsIssueQuest;

namespace GameInterface.Services.Issues.Quests.LandlordNeedsAccessToVillageCommons.Patches;

/// <summary>Keeps the quest dialogue on the owner and checks the unstarted server mirror for the headman.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class VillageCommonsPatches
{
    [HarmonyPatch(typeof(Quest), nameof(Quest.SetDialogs))]
    [HarmonyPrefix]
    private static bool Dialogs() => ModInformation.IsClient;

    // Other players' parties can contain the same villager troops and come from the same village.
    [HarmonyPatch(typeof(Quest), nameof(Quest.HerdersTalkOnCondition))]
    [HarmonyPrefix]
    private static bool Herders(Quest __instance) => MobileParty.ConversationParty == __instance._herdersMobileParty;

    [HarmonyPatch(typeof(Quest), nameof(Quest.RivalPartyTalkOnCondition))]
    [HarmonyPrefix]
    private static bool Rival(Quest __instance) => MobileParty.ConversationParty == __instance._rivalMobileParty;

    // Vanilla also spawns the herdsmen here. The server does that in the accept strategy.
    [HarmonyPatch(typeof(Quest), nameof(Quest.QuestAcceptedConsequences))]
    [HarmonyPrefix]
    private static bool Accepted(Quest __instance)
    {
        if (ModInformation.IsServer) return false;
        __instance.StartQuest();
        __instance.AddLog(__instance.PlayerStartsQuestLogText);
        __instance.AddTrackedObject(__instance._targetSettlement);
        return false;
    }

    [HarmonyPatch(typeof(QuestManager), nameof(QuestManager.CanHaveCampaignIssues))]
    [HarmonyPostfix]
    private static void CheckHeadman(Hero hero, ref bool result)
    {
        if (!result || ModInformation.IsClient || !hero.IsHeadman) return;
        foreach (var issue in Campaign.Current.IssueManager.Issues.Values)
        {
            if (issue.IssueQuest is Quest quest && quest.IsOngoing)
                quest.OnHeroCanHaveCampaignIssuesInfoIsRequested(hero, ref result);
            if (!result) return;
        }
    }
}

/// <summary>Prevents local world changes and duplicate rewards during ending replay.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class VillageCommonsServerMethodsPatch
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(LandlordNeedsAccessToVillageCommonsIssueBehavior),
            nameof(LandlordNeedsAccessToVillageCommonsIssueBehavior.OnCheckForIssue));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnMapEventStarted));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnWarDeclared));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnClanChangedKingdom));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnVillageRaided));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnHeroKilled));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnCompleteWithSuccess));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnFailed));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnTimedOut));
    }

    private static bool Prefix() => ModInformation.IsServer;
}
