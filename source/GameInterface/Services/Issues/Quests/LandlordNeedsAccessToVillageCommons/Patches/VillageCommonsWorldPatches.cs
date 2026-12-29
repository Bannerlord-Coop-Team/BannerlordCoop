using Common;
using HarmonyLib;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using Quest = TaleWorlds.CampaignSystem.Issues.LandlordNeedsAccessToVillageCommonsIssueBehavior.LandlordNeedsAccessToVillageCommonsIssueQuest;

namespace GameInterface.Services.Issues.Quests.LandlordNeedsAccessToVillageCommons.Patches;

/// <summary>Routes world events missing from the shared quest relay to the server.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class VillageCommonsWorldPatches
{
    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.HourlyTick))]
    [HarmonyPostfix]
    private static void Hourly() => Run(events => events.HourlyTick());

    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnMapEventStarted))]
    [HarmonyPostfix]
    private static void Started(MapEvent mapEvent) => Run(events => events.BattleStarted(mapEvent));

    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnMapEventEnded))]
    [HarmonyPostfix]
    private static void Ended(MapEvent mapEvent) => Run(events => events.BattleEnded(mapEvent));

    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnMobilePartyDestroyed))]
    [HarmonyPostfix]
    private static void Destroyed(MobileParty mobileParty, PartyBase destroyerParty) =>
        Run(events => events.PartyDestroyed(mobileParty, destroyerParty));

    // VillageCommonsWorldEventService replaces these listeners with BattleEnded, PartyDestroyed and Joined.
    [HarmonyPatch(typeof(Quest), nameof(Quest.OnMapEventEnded))]
    [HarmonyPrefix]
    private static bool NativeBattleEnded() => false;

    [HarmonyPatch(typeof(Quest), nameof(Quest.OnMobilePartyDestroyed))]
    [HarmonyPrefix]
    private static bool NativePartyDestroyed() => false;

    [HarmonyPatch(typeof(Quest), nameof(Quest.OnGameMenuOpened))]
    [HarmonyPrefix]
    private static bool NativeJoin() => false;

    [HarmonyPatch(typeof(Quest), nameof(Quest.OnFinalize))]
    [HarmonyPrefix]
    private static bool FinalizePrefix(Quest __instance)
    {
        Run(events => events.End(__instance));
        return false;
    }

    [HarmonyPatch(typeof(IssueBase), nameof(IssueBase.IssueFinalized))]
    [HarmonyPrefix]
    private static void Dismissed(IssueBase __instance)
    {
        if (ModInformation.IsServer && __instance.IssueQuest is Quest quest && quest.IsOngoing)
        {
            quest.RemoveAllTrackedObjects();
            quest.OnFinalize();
        }
    }

    private static void Run(Action<IVillageCommonsWorldEventService> action)
    {
        if (ModInformation.IsServer && ContainerProvider.TryResolve<IVillageCommonsWorldEventService>(out var events))
            action(events);
    }
}
