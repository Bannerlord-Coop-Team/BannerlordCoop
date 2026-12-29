using Common;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using SandBox.Issues;
using System;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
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

/// <summary>Run raid completion and the two temporary heroes' restrictions on unstarted server quests.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class DaughterFoundWorldPatches
{
    [ThreadStatic] private static Hero warInitiator;

    // The relay substitutes each quest owner after this event. Keep the hero who actually attacked.
    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnWarDeclared))]
    [HarmonyPrefix]
    private static void CaptureWarInitiator(out Hero __state)
    {
        __state = warInitiator;
        warInitiator = ResolvedMainHeroContext.ResolvedMainHero;
    }

    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnWarDeclared))]
    [HarmonyFinalizer]
    private static void RestoreWarInitiator(Hero __state) => warInitiator = __state;

    [HarmonyPatch(typeof(Quest), nameof(Quest.OnWarDeclared))]
    [HarmonyPrefix]
    private static bool WarDeclared(ref DeclareWarAction.DeclareWarDetail detail)
    {
        if (ModInformation.IsClient) return false;
        if (detail == DeclareWarAction.DeclareWarDetail.CausedByPlayerHostility && warInitiator != Hero.MainHero)
            detail = DeclareWarAction.DeclareWarDetail.Default;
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

    // The pre-1.2.8 single-player migration compares every dead companion with Clan.PlayerClan.
    [HarmonyPatch(typeof(NotableWantsDaughterFoundIssueBehavior), nameof(NotableWantsDaughterFoundIssueBehavior.OnGameLoadFinished))]
    [HarmonyPrefix]
    private static bool SkipOldCompanionMigration() => false;

    // Issue-only endings detach an ongoing quest without calling QuestBase.FinalizeQuest.
    [HarmonyPatch(typeof(IssueBase), nameof(IssueBase.IssueFinalized))]
    [HarmonyPrefix]
    private static void IssueEnding(IssueBase __instance)
    {
        if (ModInformation.IsServer && __instance.IssueQuest is Quest quest && quest.IsOngoing)
            NotableWantsDaughterFoundDescriptor.RemoveHeroes(quest);
    }

    [HarmonyPatch(typeof(Quest), nameof(Quest.CanHeroDie))]
    [HarmonyPrefix]
    private static bool CanDie() => MobileParty.MainParty != null;

    [HarmonyPatch(typeof(Quest), nameof(Quest.OnSettlementLeft))]
    [HarmonyPrefix]
    private static bool Left(MobileParty party) => party != null && MobileParty.MainParty != null;
}

/// <summary>An inquiry may remain on screen while a cancellation or a change of settlement arrives.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class DaughterFoundSearchPatches
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.SearchTheVillage));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.TalkWithDaughterAfterRaid));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnBeforeMissionOpened));
    }

    private static bool Prefix(Quest __instance) => __instance.IsOngoing &&
        MobileParty.MainParty != null && Settlement.CurrentSettlement == __instance._targetVillage.Settlement;
}
