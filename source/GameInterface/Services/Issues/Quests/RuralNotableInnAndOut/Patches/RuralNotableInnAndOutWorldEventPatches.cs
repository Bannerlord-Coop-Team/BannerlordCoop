using Common;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.CampaignSystem.Siege;
using Quest = SandBox.Issues.RuralNotableInnAndOutIssueBehavior.RuralNotableInnAndOutIssueQuest;

namespace GameInterface.Services.Issues.Quests.RuralNotableInnAndOut.Patches;

/// <summary>
/// Runs the raid, siege and war endings on the server as the quest's owner, and fails the quest only for the player who caused the war.
/// </summary>
[HarmonyPatch]
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
internal static class RuralNotableInnAndOutWorldEventPatches
{
    [ThreadStatic]
    private static Hero warInitiator;

    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnVillageBeingRaided))]
    [HarmonyPostfix]
    private static void VillageBeingRaidedPostfix(Village village) => RunAsOwners(quest => quest.OnVillageBeingRaided(village));

    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnSiegeEventStarted))]
    [HarmonyPostfix]
    private static void SiegeEventStartedPostfix(SiegeEvent siegeEvent) => RunAsOwners(quest => quest.OnSiegeStarted(siegeEvent));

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

    // The server decides a war as the owner, and CausedByPlayerHostility must only fail the quest of the player who caused it
    [HarmonyPatch(typeof(Quest), nameof(Quest.OnWarDeclared))]
    [HarmonyPrefix]
    private static void WarDeclaredPrefix(ref DeclareWarAction.DeclareWarDetail detail)
    {
        var initiator = warInitiator ?? ResolvedMainHeroContext.ResolvedMainHero;
        if (detail == DeclareWarAction.DeclareWarDetail.CausedByPlayerHostility && initiator != Hero.MainHero)
        {
            detail = DeclareWarAction.DeclareWarDetail.Default;
        }
    }

    // Co-op time runs on during a battle, so the quest can end inside a mission that has no tavern to unmark the Game Host in
    [HarmonyPatch(typeof(Quest), nameof(Quest.OnFinalize))]
    [HarmonyPrefix]
    private static bool FinalizePrefix() => LocationComplex.Current != null;

    private static void RunAsOwners(Action<Quest> listener)
    {
        if (ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher)) dispatcher.RunAsOwners(listener);
    }
}

/// <summary>
/// Keeps the quest's own world event listeners off the clients.
/// </summary>
[HarmonyPatch]
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
internal static class RuralNotableInnAndOutWorldListenerPatches
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        foreach (var name in new[]
        {
            nameof(Quest.OnMapEventStarted),
            nameof(Quest.OnWarDeclared),
            nameof(Quest.OnClanChangedKingdom),
            nameof(Quest.OnVillageBeingRaided),
            nameof(Quest.OnSiegeStarted),
        })
        {
            yield return AccessTools.DeclaredMethod(typeof(Quest), name);
        }
    }

    // The server runs these as the owner, and the owner's client would apply the penalties again and ask for the ending itself
    private static bool Prefix() => ModInformation.IsServer;
}
