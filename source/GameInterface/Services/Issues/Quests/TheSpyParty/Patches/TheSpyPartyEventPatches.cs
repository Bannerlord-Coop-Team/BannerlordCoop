using Common;
using GameInterface.Services.Clans.Extensions;
using GameInterface.Services.Heroes.Patches;
using HarmonyLib;
using SandBox.Issues;
using System;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using Issue = SandBox.Issues.TheSpyPartyIssueQuestBehavior.TheSpyPartyIssue;
using Quest = SandBox.Issues.TheSpyPartyIssueQuestBehavior.TheSpyPartyIssueQuest;

namespace GameInterface.Services.Issues.Quests.TheSpyParty.Patches;

/// <summary>The framework relays world events as the owner and replays the resulting ending on clients.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class TheSpyPartyServerPatches
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(TheSpyPartyIssueQuestBehavior), nameof(TheSpyPartyIssueQuestBehavior.OnCheckForIssue));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnMapEventStarted));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnClanChangedKingdom));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnSettlementOwnerChanged));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnTimedOut));
    }

    private static bool Prefix() => ModInformation.IsServer;
}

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

/// <summary>Remember who started hostilities before the relay substitutes each quest's owner.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class TheSpyPartyWarPatches
{
    [ThreadStatic] private static Hero initiator;

    [HarmonyPrefix]
    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnWarDeclared))]
    private static void CaptureInitiator(out Hero __state)
    {
        __state = initiator;
        initiator = ResolvedMainHeroContext.ResolvedMainHero;
    }

    [HarmonyFinalizer]
    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnWarDeclared))]
    private static void RestoreInitiator(Hero __state) => initiator = __state;

    [HarmonyPrefix]
    [HarmonyPatch(typeof(Quest), nameof(Quest.OnWarDeclared))]
    private static bool WarDeclared(ref DeclareWarAction.DeclareWarDetail detail)
    {
        if (ModInformation.IsClient) return false;
        if ((detail == DeclareWarAction.DeclareWarDetail.CausedByPlayerHostility ||
            detail == DeclareWarAction.DeclareWarDetail.CausedByCrimeRatingChange) && initiator != Hero.MainHero)
            detail = DeclareWarAction.DeclareWarDetail.Default;
        return true;
    }
}
