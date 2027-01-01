using Common;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.MapEvents.Participation;
using HarmonyLib;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using Quest = TaleWorlds.CampaignSystem.Issues.NearbyBanditBaseIssueBehavior.NearbyBanditBaseIssueQuest;

namespace GameInterface.Services.Issues.Quests.NearbyBanditBase.Patches;

/// <summary>
/// The quest's listeners only run on the server, as the owning player: map-event-ended and hideout-cleared through the
/// postfixes here, map-event-started and war-declared through the framework's world event relay.
/// A client only ends its copy of the quest once the server announces it.
/// </summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class NearbyBanditBaseQuestEventPatches
{
    [ThreadStatic]
    private static Hero warInitiator;

    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnMapEventEnded))]
    [HarmonyPostfix]
    private static void MapEventEndedPostfix(MapEvent mapEvent)
    {
        if (!ContainerProvider.TryResolve<IOwnerCaptureValidator>(out var captureValidator) ||
            !ContainerProvider.TryResolve<IRetreatedMapEventPartyTracker>(out var retreatedPartyTracker))
        {
            return;
        }

        RunAsOwners(quest =>
        {
            var owner = Hero.MainHero;
            var outcome = Classify(
                ownerHasParty: owner.PartyBelongedTo != null,
                ownerRetreated: retreatedPartyTracker.IsRetreated(mapEvent, owner.PartyBelongedTo?.Party),
                atTargetHideout: mapEvent.MapEventSettlement == quest._targetHideout,
                ownerCapturedLosingThisAssault: captureValidator.WasCapturedLosingThisAssault(owner, mapEvent),
                attackerVictory: mapEvent.BattleState == BattleState.AttackerVictory);

            switch (outcome)
            {
                case NearbyBanditBaseMapEventOutcome.RunVanilla:
                    quest.OnMapEventEnded(mapEvent);
                    break;
                case NearbyBanditBaseMapEventOutcome.Fail:
                    quest.OnQuestFailed(isTimedOut: false);
                    break;
                case NearbyBanditBaseMapEventOutcome.Cancel:
                    quest.OnQuestCanceled();
                    break;
            }
        });
    }

    internal static NearbyBanditBaseMapEventOutcome Classify(bool ownerHasParty, bool ownerRetreated, bool atTargetHideout,
        bool ownerCapturedLosingThisAssault, bool attackerVictory)
    {
        // a retreated party stays in the battle until it is finalized, so vanilla would pay the owner for someone else's win
        if (ownerRetreated && atTargetHideout && attackerVictory)
        {
            return NearbyBanditBaseMapEventOutcome.Cancel;
        }

        if (ownerHasParty)
        {
            return NearbyBanditBaseMapEventOutcome.RunVanilla;
        }

        // an owner without a party would be checked against the party of whoever ended the battle, so their branches are decided here
        if (!atTargetHideout)
        {
            return NearbyBanditBaseMapEventOutcome.None;
        }

        // vanilla's DefenderVictory fail for the owner's own lost assault
        if (ownerCapturedLosingThisAssault)
        {
            return NearbyBanditBaseMapEventOutcome.Fail;
        }

        // vanilla's cancel when a battle the owner wasnt in clears the hideout
        if (attackerVictory)
        {
            return NearbyBanditBaseMapEventOutcome.Cancel;
        }

        return NearbyBanditBaseMapEventOutcome.None;
    }

    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnHideoutDeactivated))]
    [HarmonyPostfix]
    private static void HideoutDeactivatedPostfix(Settlement hideout) => RunAsOwners(quest => quest.OnHideoutCleared(hideout));

    // the relay runs each owner's listener inside this call with the owner swapped in, so the hero who started the war is kept here first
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

    // vanilla blames the owner for any hostility war, so only the one the owner started fails the quest
    [HarmonyPatch(typeof(Quest), nameof(Quest.OnWarDeclared))]
    [HarmonyPrefix]
    private static bool WarDeclaredPrefix(DeclareWarAction.DeclareWarDetail detail)
    {
        if (ModInformation.IsClient)
        {
            return false;
        }

        return detail != DeclareWarAction.DeclareWarDetail.CausedByPlayerHostility || warInitiator == Hero.MainHero;
    }

    [HarmonyPatch(typeof(Quest), nameof(Quest.OnMapEventEnded))]
    [HarmonyPrefix]
    private static bool MapEventEndedPrefix() => ModInformation.IsServer;

    [HarmonyPatch(typeof(Quest), nameof(Quest.OnHideoutCleared))]
    [HarmonyPrefix]
    private static bool HideoutClearedPrefix() => ModInformation.IsServer;

    [HarmonyPatch(typeof(Quest), nameof(Quest.OnMapEventStarted))]
    [HarmonyPrefix]
    private static bool MapEventStartedPrefix() => ModInformation.IsServer;

    // the server fails the quest when it times out, a client replaying the timeout only ends its copy
    [HarmonyPatch(typeof(Quest), nameof(Quest.OnTimedOut))]
    [HarmonyPrefix]
    private static bool TimedOutPrefix() => ModInformation.IsServer;

    private static void RunAsOwners(Action<Quest> listener)
    {
        if (ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher))
        {
            dispatcher.RunAsOwners(listener);
        }
    }
}
