using Common;
using GameInterface.Services.Issues.Framework.Dispatch;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using SandBox.Issues;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.Core;
using Quest = SandBox.Issues.NotableWantsDaughterFoundIssueBehavior.NotableWantsDaughterFoundIssueQuest;

namespace GameInterface.Services.Issues.Quests.NotableWantsDaughterFound.Patches;

/// <summary>Keep the native world listeners and penalties on the server, including failures during timeout.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class NotableWantsDaughterFoundEventPatches
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(NotableWantsDaughterFoundIssueBehavior), nameof(NotableWantsDaughterFoundIssueBehavior.OnCheckForIssue));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnClanChangedKingdom));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnMapEventStarted));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnRaidCompleted));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnFailed));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnTimedOut));
    }

    private static bool Prefix() => ModInformation.IsServer;
}

/// <summary>Resolve war, expiry and raid events on unstarted server quests.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class NotableWantsDaughterFoundWorldPatches
{
    [HarmonyPatch(typeof(Quest), nameof(Quest.OnWarDeclared))]
    [HarmonyPrefix]
    private static bool WarDeclared(ref DeclareWarAction.DeclareWarDetail detail)
    {
        if (ModInformation.IsClient) return false;
        detail = QuestWarInitiatorPatches.DetailForOwner(detail, QuestWarInitiatorPatches.Initiator, Hero.MainHero);
        return true;
    }

    // The server's mirrors never enter the list that QuestManager.HourlyTick walks.
    [HarmonyPatch(typeof(QuestManager), nameof(QuestManager.HourlyTick))]
    [HarmonyPostfix]
    private static void Hourly()
    {
        if (ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher))
            dispatcher.RunAsOwners<Quest>(quest =>
            {
                if (quest.QuestDueTime.IsPast) quest.CompleteQuestWithTimeOut();
            });
    }

    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.RaidCompleted))]
    [HarmonyPostfix]
    private static void RaidCompleted(BattleSideEnum winnerSide, RaidEventComponent raidEvent)
    {
        if (ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher))
            dispatcher.RunAsOwners<Quest>(quest => quest.OnRaidCompleted(winnerSide, raidEvent));
    }

    // The pre-1.2.8 single-player migration compares every dead companion with Clan.PlayerClan.
    [HarmonyPatch(typeof(NotableWantsDaughterFoundIssueBehavior), nameof(NotableWantsDaughterFoundIssueBehavior.OnGameLoadFinished))]
    [HarmonyPrefix]
    private static bool SkipOldCompanionMigration() => false;
}
