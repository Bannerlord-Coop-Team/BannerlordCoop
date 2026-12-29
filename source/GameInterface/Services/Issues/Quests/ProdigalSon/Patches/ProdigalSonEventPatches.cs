using Common;
using GameInterface.Services.Heroes.Patches;
using HarmonyLib;
using SandBox.Issues;
using System;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Party;
using Issue = SandBox.Issues.ProdigalSonIssueBehavior.ProdigalSonIssue;
using Quest = SandBox.Issues.ProdigalSonIssueBehavior.ProdigalSonIssueQuest;

namespace GameInterface.Services.Issues.Quests.ProdigalSon.Patches;

/// <summary>The framework relays the world events as the owner. Client replays must not apply penalties again.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class ProdigalSonEventPatches
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(ProdigalSonIssueBehavior), nameof(ProdigalSonIssueBehavior.CheckForIssue));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnTimedOut));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnClanChangedKingdom));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnHeroKilled));
    }

    private static bool Prefix() => ModInformation.IsServer;
}

/// <summary>Remember who started the war before the event relay substitutes each quest owner.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal static class ProdigalSonWarPatches
{
    [ThreadStatic]
    private static Hero warInitiator;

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
}

/// <summary>Relay coercion only with a party, and keep the son's movement restriction on the mirror too.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class ProdigalSonPartyPatches
{
    [HarmonyPatch(typeof(Quest), nameof(Quest.OnMapEventStarted))]
    [HarmonyPrefix]
    private static bool Coercion() => ModInformation.IsServer && MobileParty.MainParty != null;

    [HarmonyPatch(typeof(IssueBase), nameof(IssueBase.OnHeroCanMoveToSettlementInfoIsRequested))]
    [HarmonyPostfix]
    private static void KeepSonInHouse(IssueBase __instance, Hero hero, ref bool result)
    {
        // IssueManager sees the same issue on machines where QuestManager has no running rescue.
        if (__instance is Issue rescue && rescue.IsSolvingWithQuest && rescue._prodigalSon == hero)
            result = false;
    }
}
