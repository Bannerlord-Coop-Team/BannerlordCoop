using Common;
using HarmonyLib;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using Quest = SandBox.Issues.SnareTheWealthyIssueBehavior.SnareTheWealthyIssueQuest;

namespace GameInterface.Services.Issues.Quests.SnareTheWealthy.Patches;

/// <summary>Supplies the events the shared war and settlement ownership relays do not deliver.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class SnareTheWealthyWorldPatches
{
    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.HourlyTick))]
    [HarmonyPostfix]
    private static void Hourly() => Run(events => events.HourlyTick());

    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnSettlementLeft))]
    [HarmonyPostfix]
    private static void Left(MobileParty party, Settlement settlement) =>
        Run(events => events.SettlementLeft(party, settlement));

    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnVillageStateChanged))]
    [HarmonyPostfix]
    private static void VillageChanged(Village village, Village.VillageStates oldState,
        Village.VillageStates newState, MobileParty raiderParty) =>
        Run(events => events.VillageChanged(village, oldState, newState, raiderParty));

    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnPartyJoinedArmy))]
    [HarmonyPostfix]
    private static void Army(MobileParty mobileParty) => Run(events => events.JoinedArmy(mobileParty));

    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.CanHeroBecomePrisoner))]
    [HarmonyPostfix]
    private static void Prisoner(Hero hero, ref bool result)
    {
        if (result && ModInformation.IsServer && ContainerProvider.TryResolve<ISnareTheWealthyWorldEventService>(out var events))
            events.CanBecomePrisoner(hero, ref result);
    }

    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnMapEventStarted))]
    [HarmonyPostfix]
    private static void Started(MapEvent mapEvent)
    {
        if (ModInformation.IsServer && ContainerProvider.TryResolve<ISnareTheWealthyBattleService>(out var battles))
            battles.BattleStarted(mapEvent);
    }

    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnMapEventEnded))]
    [HarmonyPostfix]
    private static void Ended(MapEvent mapEvent)
    {
        if (ModInformation.IsServer && ContainerProvider.TryResolve<ISnareTheWealthyBattleService>(out var battles))
            battles.BattleEnded(mapEvent);
    }

    [HarmonyPatch(typeof(Quest), nameof(Quest.OnFinalize))]
    [HarmonyPrefix]
    private static bool QuestEnded(Quest __instance)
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

    private static void Run(Action<ISnareTheWealthyWorldEventService> action)
    {
        if (ModInformation.IsServer && ContainerProvider.TryResolve<ISnareTheWealthyWorldEventService>(out var events))
            action(events);
    }
}
