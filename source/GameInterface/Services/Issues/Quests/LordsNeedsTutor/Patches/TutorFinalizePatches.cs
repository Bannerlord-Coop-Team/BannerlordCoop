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
        // The server releases the pupil and removes the focus bonuses, then replicates both changes to clients.
        if (ModInformation.IsClient) return false;
        // Send the journal and dialog flags before the issue detaches, even if training never started.
        if (ContainerProvider.TryResolve<ILordsNeedsTutorProgress>(out var progress)) progress.SendJournal(__instance);
        // There are no pupil or focus changes to undo before the start log is written.
        if (__instance._startQuestLog == null) return false;
        if (ContainerProvider.TryResolve<ILordsNeedsTutorService>(out var tutor)) __state = tutor.EnterFinalizeScope(__instance);
        return true;
    }

    [HarmonyPatch(nameof(Quest.OnFinalize))]
    [HarmonyFinalizer]
    private static void FinalizeFinalizer(IDisposable __state) => __state?.Dispose();
}
