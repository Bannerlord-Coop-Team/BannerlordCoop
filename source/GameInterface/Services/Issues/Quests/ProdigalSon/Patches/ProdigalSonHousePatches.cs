using Common;
using GameInterface.Services.Locations;
using HarmonyLib;
using System;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Settlements;
using Issue = SandBox.Issues.ProdigalSonIssueBehavior.ProdigalSonIssue;
using Quest = SandBox.Issues.ProdigalSonIssueBehavior.ProdigalSonIssueQuest;

namespace GameInterface.Services.Issues.Quests.ProdigalSon.Patches;

/// <summary>The issue holds the reservation even on a client without a running quest.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class ProdigalSonHousePatches
{
    [HarmonyPatch(typeof(Quest), nameof(Quest.BeforeMissionOpened))]
    [HarmonyPrefix]
    private static void CaptureHouse(Quest __instance, out IDisposable __state)
    {
        __state = null;
        if (ModInformation.IsClient && ContainerProvider.TryResolve<ILocationMissionCharacters>(out var characters))
            __state = characters.Capture(__instance, () => __instance.IsOngoing);
    }

    [HarmonyPatch(typeof(Quest), nameof(Quest.BeforeMissionOpened))]
    [HarmonyFinalizer]
    private static void FinishCapture(IDisposable __state) => __state?.Dispose();

    [HarmonyPatch(typeof(DefaultSettlementAccessModel), nameof(DefaultSettlementAccessModel.CanMainHeroAccessLocation))]
    [HarmonyPostfix]
    private static void AllowEntry(Settlement settlement, string locationId, ref bool __result)
    {
        if (__result || ModInformation.IsServer || locationId is not ("house_1" or "house_2" or "house_3")) return;

        // Vanilla requires occupants. The owner's group is admitted only after entering the house.
        var house = settlement?.LocationComplex?.GetLocationWithId(locationId);
        if (house?.IsReserved != true) return;
        __result = Campaign.Current.IssueManager.Issues.Values.Any(issue =>
            issue is Issue rescue && rescue.IsSolvingWithQuest && rescue._targetHouse == house);
    }

    [HarmonyPatch(typeof(IssueBase), nameof(IssueBase.OnHeroCanMoveToSettlementInfoIsRequested))]
    [HarmonyPostfix]
    private static void KeepSonInHouse(IssueBase __instance, Hero hero, ref bool result)
    {
        // IssueManager sees the same issue on machines where QuestManager has no running rescue.
        if (__instance is Issue rescue && rescue.IsSolvingWithQuest && rescue._prodigalSon == hero)
            result = false;
    }

    // A rejected accept cancels a stray quest while the real issue still owns the house.
    [HarmonyPatch(typeof(Quest), nameof(Quest.OnFinalize))]
    [HarmonyPrefix]
    private static bool FinalizeQuest(Quest __instance)
    {
        // A war or timeout can end the rescue before the fight reports its result.
        if (ModInformation.IsClient && ContainerProvider.TryResolve<ILocationFightRegistry>(out var registry))
            registry.Current?.Cancel(__instance.HouseFightFinished);
        return false;
    }

    [HarmonyPatch(typeof(Issue), nameof(Issue.OnIssueFinalized))]
    [HarmonyPostfix]
    private static void ReleaseHouse(Issue __instance)
    {
        // A different giver may have reused the house while this ending waited for a conversation.
        if (Campaign.Current.IssueManager.Issues.Values.Any(issue =>
            issue is Issue rescue && rescue._targetHouse == __instance._targetHouse)) return;

        __instance._targetHouse.RemoveReservation();
    }
}
