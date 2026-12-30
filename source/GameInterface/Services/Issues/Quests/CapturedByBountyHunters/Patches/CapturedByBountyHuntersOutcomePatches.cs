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
        if (!ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher))
        {
            return;
        }

        dispatcher.RunAsOwners<Quest>(quest =>
        {
            var owner = Hero.MainHero;
            var party = owner?.PartyBelongedTo;
            var atTarget = mapEvent.MapEventSettlement == quest._questHideout;

            // A defeated owner can lose their party before the assault ends.
            if (party == null && atTarget && WasCapturedLosingThisAssault(owner, mapEvent))
            {
                quest.AddLog(quest.PlayerLostTheFightLogText);
                quest.FailConsequences(isTimedOut: false);
                return;
            }

            // Retreat leaves the owner's party attached until the battle is finalized.
            var ownerRetreated = atTarget && party?.MapEvent == mapEvent &&
                ContainerProvider.TryResolve<IRetreatedMapEventPartyTracker>(out var tracker) &&
                tracker.IsRetreated(mapEvent, party.Party);

            // The winning raiders leave the hideout after OnMapEventEnded, so it isn't empty yet.
            var clearedByOthers = atTarget && mapEvent.Component is HideoutEventComponent &&
                mapEvent.BattleState == BattleState.AttackerVictory && (party?.MapEvent != mapEvent || ownerRetreated);
            if (clearedByOthers || (party == null && quest._questHideout.Parties.Count == 0))
            {
                quest.AddLog(quest.HideoutClearedBySomeoneElseLogText);
                quest.CompleteQuestWithFail();
                return;
            }

            if (party != null) quest.OnMapEventEnded(mapEvent);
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
