using Common;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.MapEvents.Participation;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.Core;
using Quest = TaleWorlds.CampaignSystem.Issues.CapturedByBountyHuntersIssueBehavior.CapturedByBountyHuntersIssueQuest;

namespace GameInterface.Services.Issues.Quests.CapturedByBountyHunters.Patches;

/// <summary>
/// Only the server finalizes map events, so it checks every running quest's hideout battle as its owning player
/// and applies the consequences there. A client only ends its copy of the quest once the server announces it.
/// </summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class CapturedByBountyHuntersOutcomePatches
{
    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnMapEventEnded))]
    [HarmonyPostfix]
    private static void OnMapEventEndedPostfix(MapEvent mapEvent)
    {
        if (!ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher) ||
            !ContainerProvider.TryResolve<IRetreatedMapEventPartyTracker>(out var tracker))
        {
            return;
        }

        dispatcher.RunAsOwners<Quest>(quest =>
        {
            var owner = Hero.MainHero;
            var party = owner?.PartyBelongedTo;
            var atTarget = mapEvent.MapEventSettlement == quest._questHideout;

            // Retreat leaves the owner's party attached until the battle is finalized.
            var ownerStillFighting = party?.MapEvent == mapEvent && !tracker.IsRetreated(mapEvent, party.Party);
            var raidersWonAtTarget = atTarget && mapEvent.Component is HideoutEventComponent &&
                mapEvent.BattleState == BattleState.AttackerVictory;

            var outcome = CapturedByBountyHuntersBattleService.ClassifyBattleEnd(
                ownerCapturedLosing: party == null && atTarget && WasCapturedLosingThisAssault(owner, mapEvent),
                raidersWonAtTarget: raidersWonAtTarget,
                ownerStillFighting: ownerStillFighting,
                ownerHasParty: party != null,
                hideoutEmpty: quest._questHideout.Parties.Count == 0);

            switch (outcome)
            {
                case CapturedByBountyHuntersBattleEnd.OwnerLost:
                    quest.AddLog(quest.PlayerLostTheFightLogText);
                    quest.FailConsequences(isTimedOut: false);
                    break;
                case CapturedByBountyHuntersBattleEnd.ClearedByOthers:
                    quest.AddLog(quest.HideoutClearedBySomeoneElseLogText);
                    quest.CompleteQuestWithFail();
                    break;
                case CapturedByBountyHuntersBattleEnd.RunVanilla:
                    quest.OnMapEventEnded(mapEvent);
                    break;
            }
        });
    }

    // Taken prisoner during this battle by the defenders who beat the assault, not merely held by someone who fought it
    private static bool WasCapturedLosingThisAssault(Hero owner, MapEvent mapEvent)
    {
        var captor = owner?.IsPrisoner == true ? owner.PartyBelongedToAsPrisoner : null;

        return captor?.MapEvent == mapEvent &&
            captor.Side == BattleSideEnum.Defender &&
            mapEvent.DefeatedSide == BattleSideEnum.Attacker &&
            owner.CaptivityStartTime >= mapEvent.BattleStartTime;
    }

    [HarmonyPatch(typeof(Quest), nameof(Quest.OnMapEventEnded))]
    [HarmonyPrefix]
    private static bool OnMapEventEndedPrefix()
    {
        return ModInformation.IsServer;
    }

    [HarmonyPatch(typeof(Quest), nameof(Quest.SuccessConsequences))]
    [HarmonyPrefix]
    private static bool SuccessConsequencesPrefix()
    {
        return ModInformation.IsServer;
    }

    // The client replaying a timeout reaches this too, the server already applied it
    [HarmonyPatch(typeof(Quest), nameof(Quest.FailConsequences))]
    [HarmonyPrefix]
    private static bool FailConsequencesPrefix()
    {
        return ModInformation.IsServer;
    }
}
