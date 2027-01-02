using Common;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using TaleWorlds.MountAndBlade;
using Quest = SandBox.Issues.FamilyFeudIssueBehavior.FamilyFeudIssueQuest;

namespace GameInterface.Services.Issues.Quests.FamilyFeud.Patches;

/// <summary>Send the owner's pickup choice or mission ending through the quest branch coordinator.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class FamilyFeudBranchPatches
{
    [HarmonyPatch(typeof(Quest), nameof(Quest.CulpritJoinedPlayersArmy))]
    [HarmonyPrefix]
    private static bool Recruit(Quest __instance)
    {
        if (!__instance.IsOngoing || __instance._culpritJoinedPlayerParty) return false;
        return !ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher) ||
            dispatcher.BeforeQuestBranch(__instance, (byte)FamilyFeudBranch.Recruit);
    }

    [HarmonyPatch(typeof(Quest), nameof(Quest.OnMissionEnd))]
    [HarmonyPrefix]
    private static bool MissionEnded(Quest __instance)
    {
        if (!__instance.IsOngoing || !__instance._checkForMissionEvents || ModInformation.IsServer) return false;
        __instance._notableAgent = null;
        __instance._culpritAgent = null;

        var ending = EndingOf(__instance, Agent.Main == null);
        if (ending != FamilyFeudBranch.None && ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher))
            dispatcher.BeforeQuestBranch(__instance, (byte)ending);
        return false;
    }

    internal static FamilyFeudBranch EndingOf(Quest quest, bool ownerKnockedOut)
    {
        if (ownerKnockedOut) return FamilyFeudBranch.OwnerKnockedOut;
        if (quest._isCulpritDiedInMissionFight)
            return quest._playerBetrayedCulprit ? FamilyFeudBranch.CulpritBetrayed : FamilyFeudBranch.CulpritDied;
        if (quest._persuationInDoneAndSuccessfull || quest._isNotableKnockedDownInMissionFight)
            return FamilyFeudBranch.Success;
        return FamilyFeudBranch.None;
    }
}
