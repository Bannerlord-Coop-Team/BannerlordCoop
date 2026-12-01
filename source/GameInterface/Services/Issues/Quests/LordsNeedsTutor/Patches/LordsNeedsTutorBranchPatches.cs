using Common;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using System;
using System.Linq;
using System.Reflection;
using Quest = TaleWorlds.CampaignSystem.Issues.LordsNeedsTutorIssueBehavior.LordsNeedsTutorIssueQuest;

namespace GameInterface.Services.Issues.Quests.LordsNeedsTutor.Patches;

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Quest))]
internal class LordsNeedsTutorBranchPatches
{
    [HarmonyPatch(nameof(Quest.FirstConversationEndConsequence))]
    [HarmonyPrefix]
    private static bool FirstConversationEndConsequencePrefix(Quest __instance)
    {
        if (ModInformation.IsServer || !ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher)) return true;
        // Stops the introduction being offered again while the server confirms it
        __instance._firstConversationInitialized = true;
        return dispatcher.BeforeQuestBranch(__instance, (byte)LordsNeedsTutorBranch.Introduction);
    }
}

// The rejoin consequence is a lambda inside GetYoungHeroSecondDialogFlow
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class LordsNeedsTutorRejoinBranchPatch
{
    private static MethodBase TargetMethod()
    {
        const string dialog = nameof(Quest.GetYoungHeroSecondDialogFlow);
        var matches = typeof(Quest).GetMethods(AccessTools.all).Where(method =>
            method.Name.StartsWith($"<{dialog}>b__", StringComparison.Ordinal) &&
            !method.IsStatic && method.GetParameters().Length == 0).ToArray();
        if (matches.Length != 1)
            throw new InvalidOperationException($"Expected one Tutor rejoin consequence in {dialog}, found {matches.Length}.");
        return matches[0];
    }

    private static bool Prefix(Quest __instance)
    {
        return !ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher) ||
            dispatcher.BeforeQuestBranch(__instance, (byte)LordsNeedsTutorBranch.Rejoin);
    }
}
