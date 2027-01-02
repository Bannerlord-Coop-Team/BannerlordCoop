using Common;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using Quest = TaleWorlds.CampaignSystem.Issues.LandlordTrainingForRetainersIssueBehavior.LandlordTrainingForRetainersIssueQuest;

namespace GameInterface.Services.Issues.Quests.LandlordTrainingForRetainers.Patches;

/// <summary>
/// Runs the raid and war endings on the server as the quest's owner, and fails the quest only for the player who caused the war.
/// </summary>
[HarmonyPatch]
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
internal static class LandlordTrainingForRetainersWorldEventPatches
{
    [ThreadStatic]
    private static Hero warInitiator;

    // The shared relay only forwards forced supplies and volunteers, and a raid on the giver's village fails the quest the same way
    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnMapEventStarted))]
    [HarmonyPostfix]
    private static void MapEventStartedPostfix(MapEvent mapEvent, PartyBase attackerParty, PartyBase defenderParty)
    {
        if (!mapEvent.IsRaid || !ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher))
        {
            return;
        }

        dispatcher.RunAsOwners<Quest>(quest =>
        {
            // A captive owner with no party cannot be the raider, and vanilla's PartyBase.MainParty would throw
            if (MobileParty.MainParty != null) quest.OnMapEventStarted(mapEvent, attackerParty, defenderParty);
        });
    }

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
    private static bool WarDeclaredPrefix(ref DeclareWarAction.DeclareWarDetail detail)
    {
        var initiator = warInitiator ?? ResolvedMainHeroContext.ResolvedMainHero;
        if (detail == DeclareWarAction.DeclareWarDetail.CausedByPlayerHostility && initiator != Hero.MainHero)
        {
            detail = DeclareWarAction.DeclareWarDetail.Default;
        }

        return ModInformation.IsServer;
    }
}

/// <summary>
/// Keeps the quest's own world event listeners off the clients.
/// </summary>
[HarmonyPatch]
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
internal static class LandlordTrainingForRetainersWorldListenerPatches
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        foreach (var name in new[] { nameof(Quest.OnMapEventStarted), nameof(Quest.OnClanChangedKingdom) })
        {
            yield return AccessTools.DeclaredMethod(typeof(Quest), name);
        }
    }

    // The server runs these as the owner, and the owner's client would apply the penalties again and ask for the ending itself
    private static bool Prefix() => ModInformation.IsServer;
}
