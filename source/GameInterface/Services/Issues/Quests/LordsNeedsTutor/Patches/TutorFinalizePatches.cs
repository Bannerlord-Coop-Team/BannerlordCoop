using Common;
using HarmonyLib;
using System;
using Quest = TaleWorlds.CampaignSystem.Issues.LordsNeedsTutorIssueBehavior.LordsNeedsTutorIssueQuest;

namespace GameInterface.Services.Issues.Quests.LordsNeedsTutor.Patches;

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Quest))]
internal class TutorFinalizePatches
{
    [HarmonyPatch(nameof(Quest.OnFinalize))]
    [HarmonyPrefix]
    private static bool FinalizePrefix(Quest __instance, out IDisposable __state)
    {
        __state = null;
        if (ModInformation.IsClient) return false;
        // Nothing was given to the pupil before the quest was accepted
        if (__instance._startQuestLog == null) return false;
        // Send the final journal and dialog flags while the owner can still apply them to the running quest.
        if (ContainerProvider.TryResolve<ILordsNeedsTutorProgress>(out var progress)) progress.SendJournal(__instance);
        if (ContainerProvider.TryResolve<ILordsNeedsTutorService>(out var tutor)) __state = tutor.EnterFinalizeScope(__instance);
        return true;
    }

    [HarmonyPatch(nameof(Quest.OnFinalize))]
    [HarmonyFinalizer]
    private static void FinalizeFinalizer(IDisposable __state) => __state?.Dispose();
}
