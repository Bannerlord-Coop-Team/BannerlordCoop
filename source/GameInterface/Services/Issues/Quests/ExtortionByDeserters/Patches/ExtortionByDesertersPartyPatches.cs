using Common;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.MapEvents;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using Quest = TaleWorlds.CampaignSystem.Issues.ExtortionByDesertersIssueBehavior.ExtortionByDesertersIssueQuest;

namespace GameInterface.Services.Issues.Quests.ExtortionByDeserters.Patches;

/// <summary>Guards early party tracking and cleans up dismissed quest parties.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class ExtortionByDesertersPartyPatches
{
    [HarmonyPatch(typeof(QuestBase), nameof(QuestBase.AddTrackedObject))]
    [HarmonyPrefix]
    internal static bool AddTrackedObjectPrefix(QuestBase __instance, ITrackableCampaignObject trackedObject)
    {
        // The quest constructor runs before the server's party binding arrives.
        return !(__instance is Quest) || trackedObject != null;
    }

    [HarmonyPatch(typeof(IssueBase), nameof(IssueBase.IssueFinalized))]
    [HarmonyPrefix]
    // Dismissing an issue drops its running quest unfinished, which would leave the deserters and defenders on the map.
    internal static void IssueFinalizedPrefix(IssueBase __instance)
    {
        if (ModInformation.IsClient || !(__instance.IssueQuest is Quest quest) || !quest.IsOngoing ||
            !ContainerProvider.TryResolve<IQuestPartyCleanup>(out var cleanup)) return;

        quest.RemoveAllTrackedObjects();
        var defenders = quest._defenderMobileParty;
        quest._defenderMobileParty = null;
        cleanup.RemoveWhenFree(defenders);

        var deserters = quest._deserterMobileParty;
        if (deserters?.MapEvent.ContainsPlayerParty() == true)
        {
            // Remove survivors after the fight instead of releasing them, so cleanup survives a reload.
            quest._deserterMobileParty = null;
            cleanup.RemoveWhenFree(deserters);
        }
        else
        {
            quest.ReleaseDeserterParty();
        }
    }
}
