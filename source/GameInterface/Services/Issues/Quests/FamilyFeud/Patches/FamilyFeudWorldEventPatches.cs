using Common;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using SandBox.Issues;
using System;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using Issue = SandBox.Issues.FamilyFeudIssueBehavior.FamilyFeudIssue;
using Quest = SandBox.Issues.FamilyFeudIssueBehavior.FamilyFeudIssueQuest;

namespace GameInterface.Services.Issues.Quests.FamilyFeud.Patches;

/// <summary>Run the listeners missing from the shared relay on the server's unstarted quest as its owner.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(CampaignEventDispatcher))]
internal class FamilyFeudWorldEventPatches
{
    [HarmonyPatch(nameof(CampaignEventDispatcher.OnHeroPrisonerTaken))]
    [HarmonyPostfix]
    private static void Captured(PartyBase capturer, Hero prisoner) =>
        Run(quest => quest.OnPrisonerTaken(capturer, prisoner));

    [HarmonyPatch(nameof(CampaignEventDispatcher.OnVillageBeingRaided))]
    [HarmonyPostfix]
    private static void Raid(Village village) => Run(quest => quest.OnVillageRaid(village));

    [HarmonyPatch(nameof(CampaignEventDispatcher.OnCompanionRemoved))]
    [HarmonyPostfix]
    private static void Removed(Hero companion, RemoveCompanionAction.RemoveCompanionDetail detail) =>
        Run(quest => quest.OnCompanionRemoved(companion, detail));

    [HarmonyPatch(nameof(CampaignEventDispatcher.OnMapEventEnded))]
    [HarmonyPostfix]
    private static void BattleEnded(MapEvent mapEvent) => Run(quest =>
    {
        if (MobileParty.MainParty != null) quest.OnMapEventEnded(mapEvent);
    });

    [HarmonyPatch(nameof(CampaignEventDispatcher.OnNewCompanionAdded))]
    [HarmonyPostfix]
    private static void Added(Hero newCompanion) => Run(quest =>
    {
        if (newCompanion != quest._culprit) quest.OnNewCompanionAdded(newCompanion);
    });

    [HarmonyPatch(nameof(CampaignEventDispatcher.OnPerkReset))]
    [HarmonyPostfix]
    private static void PerksReset(Hero hero, PerkObject perk) => Run(quest => quest.OnPerksReset(hero, perk));

    [HarmonyPatch(nameof(CampaignEventDispatcher.OnGameLoadFinished))]
    [HarmonyPostfix]
    private static void Loaded() => Run(quest => quest.OnGameLoadFinished());

    private static void Run(Action<Quest> listener)
    {
        if (ModInformation.IsServer && ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher))
            dispatcher.RunAsOwners(listener);
    }
}

/// <summary>Keep the owner's mission and menu listeners local. Campaign outcomes and timeout costs run once.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class FamilyFeudWorldListenerPatches
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(FamilyFeudIssueBehavior), nameof(FamilyFeudIssueBehavior.OnCheckForIssue));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnTimedOut));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnHeroKilled));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnMapEventStarted));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnPrisonerTaken));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnVillageRaid));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnCompanionRemoved));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnMapEventEnded));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.CheckCompanionLimit));
    }

    private static bool Prefix() => ModInformation.IsServer;
}

/// <summary>IssueManager also checks these restrictions on machines without a running quest in QuestManager.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class FamilyFeudRestrictionPatches
{
    [HarmonyPatch(typeof(IssueBase), nameof(IssueBase.OnHeroCanDieInfoIsRequested))]
    [HarmonyPostfix]
    private static void ProtectNotable(IssueBase __instance, Hero hero, ref bool result)
    {
        if (__instance is not Issue feud || !feud.IsSolvingWithQuest) return;
        // QuestManager never asks the server's unstarted QuestBase to protect its notable giver.
        if (hero == feud._targetNotable || (hero == feud.IssueOwner && hero.IsNotable)) result = false;
    }

    [HarmonyPatch(typeof(IssueBase), nameof(IssueBase.OnHeroCanMoveToSettlementInfoIsRequested))]
    [HarmonyPostfix]
    private static void KeepInVillage(IssueBase __instance, Hero hero, ref bool result)
    {
        if (__instance is Issue feud && feud.IsSolvingWithQuest && hero == feud._targetNotable) result = false;
        if (__instance.IssueQuest is Quest quest && hero == quest._culprit) result = false;
    }

    [HarmonyPatch(typeof(Issue), nameof(Issue.CommonResrictionInfoIsRequested))]
    [HarmonyPostfix]
    private static void RestrictCulprit(Issue __instance, Hero hero, ref bool result)
    {
        if (__instance.IssueQuest is Quest quest && hero == quest._culprit) result = false;
    }
}
