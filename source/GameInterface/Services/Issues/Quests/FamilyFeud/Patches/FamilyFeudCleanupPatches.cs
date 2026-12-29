using Common;
using GameInterface.Services.Locations.Conversations;
using GameInterface.Services.Locations.Patches;
using HarmonyLib;
using SandBox.Missions.MissionLogics;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.MountAndBlade;
using Quest = SandBox.Issues.FamilyFeudIssueBehavior.FamilyFeudIssueQuest;

namespace GameInterface.Services.Issues.Quests.FamilyFeud.Patches;

/// <summary>Dismissal also retires the temporary companion, without completing the issue a second time.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class FamilyFeudCleanupPatches
{
    [HarmonyPatch(typeof(IssueBase), nameof(IssueBase.IssueFinalized))]
    [HarmonyPrefix]
    private static void Dismissed(IssueBase __instance)
    {
        if (ModInformation.IsClient || __instance.IssueQuest is not Quest quest || !quest.IsOngoing) return;

        // Mark the quest finalized before removing the companion, otherwise OnCompanionRemoved charges a failure.
        quest.FinalizeQuest();
        quest.AfterFinalize();
    }

    [HarmonyPatch(typeof(Quest), nameof(Quest.OnFinalize))]
    [HarmonyPrefix]
    private static bool FinalizeFeud(Quest __instance)
    {
        if (ModInformation.IsServer)
        {
            FamilyFeudQuestSolutionAcceptStrategy.RemoveCulprit(__instance);
            return false;
        }

        var conversation = Campaign.Current.ConversationManager;
        conversation.ConversationEndOneShot -= __instance.CulpritJoinedPlayersArmy;
        conversation.ConversationEndOneShot -= __instance.PlayerAndCulpritKnockedDownNotableQuestSuccess;
        conversation.ConversationEndOneShot -= __instance.CulpritDiedInNotableFightFail;
        if (!__instance._culpritJoinedPlayerParty) return false;

        // The gang belongs to the mission character service. The accompanying culprit belongs to this party.
        PlayerEncounter.LocationEncounter?.RemoveAccompanyingCharacter(__instance._culprit);
        if (Mission.Current == null || !__instance._checkForMissionEvents) return false;

        var handler = Mission.Current.GetMissionBehavior<MissionFightHandler>();
        if (__instance._notableAgent != null && handler?.IsThereActiveFight() == true &&
            LocationFightPatches.Current?.CanHit(null, __instance._notableAgent) == true)
        {
            handler._finishTimer = null;
            handler.EndFight();
        }

        var agent = Mission.Current.Agents.FirstOrDefault(a => a.Character == __instance._culprit.CharacterObject && a.IsActive());
        if (agent == null) return false;
        if (ContainerProvider.TryResolve<ILocationConversationAgentGuard>(out var guard))
            guard.EndConversationWithAgent(agent);
        agent.FadeOut(false, false);
        return false;
    }
}
