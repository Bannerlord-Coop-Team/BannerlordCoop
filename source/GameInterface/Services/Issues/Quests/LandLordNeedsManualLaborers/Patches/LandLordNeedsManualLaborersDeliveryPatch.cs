using Common;
using GameInterface.Services.Issues.Quests.LandLordNeedsManualLaborers.Handlers;
using HarmonyLib;
using TaleWorlds.CampaignSystem.Roster;
using Quest = TaleWorlds.CampaignSystem.Issues.LandLordNeedsManualLaborersIssueBehavior.LandLordNeedsManualLaborersIssueQuest;

namespace GameInterface.Services.Issues.Quests.LandLordNeedsManualLaborers.Patches;

/// <summary>
/// Names the prisoners handed to the landowner before the prisoner screen's commit goes to the server, which
/// counts and pays for them. Vanilla's count runs on the owner first so the dialog goes on without waiting,
/// and the server's count replaces it when it arrives.
/// </summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Quest), nameof(Quest.OnDoneClicked))]
internal class LandLordNeedsManualLaborersDeliveryPatch
{
    [HarmonyPostfix]
    private static void Postfix(Quest __instance, TroopRoster leftPrisonRoster)
    {
        if (ModInformation.IsClient && ContainerProvider.TryResolve<ILandLordPrisonerDeliveries>(out var deliveries))
            deliveries.RequestDelivery(__instance, leftPrisonRoster);
    }
}
