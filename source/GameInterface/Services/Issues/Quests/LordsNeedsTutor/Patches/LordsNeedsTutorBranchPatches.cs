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
        if (ModInformation.IsServer) return true;
        if (!ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher)) return false;
        // Stops the introduction being offered again while the server confirms it
        __instance._firstConversationInitialized = true;
        return dispatcher.BeforeQuestBranch(__instance, (byte)LordsNeedsTutorBranch.Introduction);
    }

    [HarmonyPatch(nameof(Quest.QuestCompletedWithSuccessAfterConversation))]
    [HarmonyPrefix]
    private static bool QuestCompletedWithSuccessAfterConversationPrefix(Quest __instance)
    {
        if (ModInformation.IsServer)
            return __instance.IsOngoing && __instance._youngHero.IsAlive && __instance._firstConversationInitialized &&
                __instance._youngHero.HeroDeveloper.GetTotalSkillPoints() >= __instance._targetSkillGain;
        return ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher) &&
            dispatcher.BeforeQuestBranch(__instance, (byte)LordsNeedsTutorBranch.Success);
    }
}

// The rejoin consequence is a lambda inside GetYoungHeroSecondDialogFlow
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class LordsNeedsTutorRejoinBranchPatch
{
    private static MethodBase TargetMethod() => typeof(Quest).GetMethods(AccessTools.all).Single(method =>
        method.Name.StartsWith("<GetYoungHeroSecondDialogFlow>b__", StringComparison.Ordinal) &&
        !method.IsStatic && method.GetParameters().Length == 0);

    private static bool Prefix(Quest __instance) =>
        ModInformation.IsServer || (ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher) &&
            dispatcher.BeforeQuestBranch(__instance, (byte)LordsNeedsTutorBranch.Rejoin));
}
