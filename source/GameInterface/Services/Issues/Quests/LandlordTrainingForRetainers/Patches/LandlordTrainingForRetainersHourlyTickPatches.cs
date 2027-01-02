using Common;
using HarmonyLib;
using Quest = TaleWorlds.CampaignSystem.Issues.LandlordTrainingForRetainersIssueBehavior.LandlordTrainingForRetainersIssueQuest;

namespace GameInterface.Services.Issues.Quests.LandlordTrainingForRetainers.Patches;

/// <summary>
/// Makes the hourly tick of the owner's client the only place that looks for lost troops or offers the choice.
/// </summary>
[HarmonyPatch]
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
internal class LandlordTrainingForRetainersHourlyTickPatches
{
    [HarmonyPatch(typeof(Quest), nameof(Quest.HourlyTick))]
    [HarmonyPrefix]
    private static bool HourlyTickPrefix(Quest __instance)
    {
        // A hosted single player save can still hold a started quest on the server, which has no party of its own to count
        if (ModInformation.IsClient && ContainerProvider.TryResolve<ILandlordTrainingForRetainersHourlyTick>(out var hourlyTick))
        {
            hourlyTick.Tick(__instance);
        }

        return false;
    }

    // Vanilla also checks when a settlement is left, a battle ends or troops change hands, where a client may be replaying
    // the server's change before its own roster is up to date
    [HarmonyPatch(typeof(Quest), nameof(Quest.CheckFail))]
    [HarmonyPrefix]
    private static bool CheckFailPrefix() => false;

    // Inside such a replay the popup's time stop would also go out as a pause request
    [HarmonyPatch(typeof(Quest), nameof(Quest.CheckSuccess))]
    [HarmonyPrefix]
    private static bool CheckSuccessPrefix() => false;
}
