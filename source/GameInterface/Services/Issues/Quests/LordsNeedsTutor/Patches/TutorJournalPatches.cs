using Common;
using HarmonyLib;
using Quest = TaleWorlds.CampaignSystem.Issues.LordsNeedsTutorIssueBehavior.LordsNeedsTutorIssueQuest;

namespace GameInterface.Services.Issues.Quests.LordsNeedsTutor.Patches;

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Quest))]
internal class TutorJournalPatches
{
    [HarmonyPatch(nameof(Quest.OnTimedOut))]
    [HarmonyPrefix]
    private static bool TimeoutPrefix(Quest __instance)
    {
        // The server writes the failure state and penalty. The owner's client opens the farewell conversation.
        if (ModInformation.IsServer)
        {
            __instance.AddLog(__instance.FailTimedOutQuestLogText);
            __instance.RelationshipChangeWithQuestGiver = -10;
            __instance._showQuestFailedConversation = true;
            return false;
        }

        if (ContainerProvider.TryResolve<ITutorFarewellConversation>(out var farewell) && farewell.CanOpen())
            farewell.Open(__instance._youngHero);
        return false;
    }
}
