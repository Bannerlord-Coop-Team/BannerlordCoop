using Common;
using GameInterface.Services.Locations.Conversations;
using HarmonyLib;
using System.Linq;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.MountAndBlade;
using Quest = SandBox.Issues.FamilyFeudIssueBehavior.FamilyFeudIssueQuest;

namespace GameInterface.Services.Issues.Quests.FamilyFeud.Patches;

/// <summary>Retire the server's companion and release the owner's mission agent.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Quest), nameof(Quest.OnFinalize))]
internal class FamilyFeudCleanupPatches
{
    [HarmonyPrefix]
    private static bool FinalizeFeud(Quest __instance)
    {
        if (ModInformation.IsServer)
        {
            if (!ContainerProvider.TryResolve<FamilyFeudQuestSolutionAcceptStrategy>(out var strategy)) return true;
            strategy.RemoveCreatedHeroes(__instance);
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
