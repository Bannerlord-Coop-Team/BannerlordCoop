using Common;
using GameInterface.Services.MapEvents;
using HarmonyLib;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using Behavior = SandBox.Issues.SnareTheWealthyIssueBehavior;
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
        if (result && ModInformation.IsServer && ContainerProvider.TryResolve<SnareTheWealthyWorldEventHandler>(out var events))
            events.CanBecomePrisoner(hero, ref result);
    }

    [HarmonyPatch(typeof(MapEventBattleFactory), nameof(MapEventBattleFactory.CreateMapEvent))]
    [HarmonyPrefix]
    private static bool Creating(PartyBase attacker, PartyBase defender, out SnareTheWealthyBattleSetup __state)
    {
        __state = null;
        if (ModInformation.IsClient || !ContainerProvider.TryResolve<SnareTheWealthyWorldEventHandler>(out var events))
            return true;
        return events.BeginBattle(attacker, defender, out __state);
    }

    [HarmonyPatch(typeof(MapEventBattleFactory), nameof(MapEventBattleFactory.CreateMapEvent))]
    [HarmonyFinalizer]
    private static void Created(MapEvent __result, SnareTheWealthyBattleSetup __state, Exception __exception)
    {
        if (__result == null || __exception != null) __state?.RollBack();
    }

    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnMapEventStarted))]
    [HarmonyPostfix]
    private static void Started(MapEvent mapEvent) => Run(events => events.BattleStarted(mapEvent));

    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnMapEventEnded))]
    [HarmonyPostfix]
    private static void Ended(MapEvent mapEvent) => Run(events => events.BattleEnded(mapEvent));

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

    [HarmonyPatch(typeof(Behavior), nameof(Behavior.SyncData))]
    [HarmonyPostfix]
    private static void Save(IDataStore dataStore) => Run(events => events.SyncData(dataStore));

    private static void Run(Action<SnareTheWealthyWorldEventHandler> action)
    {
        if (ModInformation.IsServer && ContainerProvider.TryResolve<SnareTheWealthyWorldEventHandler>(out var events))
            action(events);
    }
}
