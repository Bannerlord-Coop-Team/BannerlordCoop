using Common;
using GameInterface.Services.Locations.Conversations;
using HarmonyLib;
using System.Linq;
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

        FamilyFeudFight.Cancel(__instance);
        var encounter = PlayerEncounter.LocationEncounter;
        if (!__instance._culpritJoinedPlayerParty || encounter == null) return false;

        // The culprit can accompany the owner in any settlement, even while the mission is loading.
        var culprit = __instance._culprit;
        var agent = Mission.Current?.Agents?.FirstOrDefault(a => a.Character == culprit.CharacterObject && a.IsActive());
        if (agent != null && ContainerProvider.TryResolve<ILocationConversationAgentGuard>(out var guard))
            guard.EndConversationWithAgent(agent);
        encounter.RemoveAccompanyingCharacter(culprit);
        encounter.Settlement?.LocationComplex?.RemoveCharacterIfExists(culprit);
        if (agent?._isDeleted == false && agent.IsActive()) agent.FadeOut(false, false);
        return false;
    }
}
