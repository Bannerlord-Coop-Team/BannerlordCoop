using Common;
using GameInterface.Policies;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Initialization;
using HarmonyLib;
using SandBox.Missions.MissionLogics;
using System.Linq;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.Core;
using Behavior = SandBox.Issues.RivalGangMovingInIssueBehavior;
using Quest = SandBox.Issues.RivalGangMovingInIssueBehavior.RivalGangMovingInIssueQuest;

namespace GameInterface.Services.Issues.Quests.RivalGangMovingIn.Patches;

/// <summary>Keep the local combat mission out of the field battle result and encounter cleanup paths.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal static class RivalGangEncounterPatches
{
    [HarmonyPatch(typeof(Quest), nameof(Quest.StartAlleyBattle))]
    [HarmonyPrefix]
    private static bool Start(Quest __instance)
    {
        if (ModInformation.IsClient && ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher))
            dispatcher.BeforeQuestBranch(__instance, (byte)RivalGangMovingInBranch.StartFight);
        return false;
    }

    [HarmonyPatch(typeof(CombatMissionWithDialogueController), nameof(CombatMissionWithDialogueController.OnMissionTick))]
    [HarmonyPrefix]
    private static bool Tick(CombatMissionWithDialogueController __instance) =>
        !ContainerProvider.TryResolve<RivalGangEncounterHandler>(out var handler) || !handler.EndIfCancelled(__instance.Mission);

    [HarmonyPatch(typeof(CombatMissionWithDialogueController), nameof(CombatMissionWithDialogueController.IsSideDepleted))]
    [HarmonyPrefix]
    private static bool Depleted(CombatMissionWithDialogueController __instance, BattleSideEnum side, ref bool __result)
    {
        var mission = __instance.Mission;
        if (!ContainerProvider.TryResolve<RivalGangEncounterHandler>(out var handler) || !handler.OwnsMission(mission))
            return true;

        // There are no reinforcements. Vanilla counts the whole healthy campaign party when switching sides.
        __result = __instance._isMissionInitialized &&
            !mission.Teams.Any(team => team.Side == side && team.ActiveAgents.Any(agent => agent.IsHuman && agent.IsActive()));
        return false;
    }

    // MapEventSide only calls this for a rout, never for an ordered retreat. Report before the client suppresses it.
    [HarmonyPatch(typeof(MapEventParty), nameof(MapEventParty.OnTroopRouted))]
    [HarmonyPrefix]
    [HarmonyPriority(Priority.First)]
    private static void Routed(MapEventParty __instance, UniqueTroopDescriptor troopSeed)
    {
        if (ModInformation.IsClient && !CallOriginalPolicy.IsOriginalAllowed() &&
            ContainerProvider.TryResolve<RivalGangEncounterHandler>(out var handler))
            handler.ReportRout(__instance, troopSeed);
    }

    [HarmonyPatch(typeof(CampaignMissionComponent), nameof(CampaignMissionComponent.OnMissionResultReady))]
    [HarmonyPrefix]
    private static bool Result(CampaignMissionComponent __instance, MissionResult missionResult)
    {
        return !ContainerProvider.TryResolve<RivalGangEncounterHandler>(out var handler) ||
            !handler.RecordResult(__instance.Mission, missionResult);
    }

    // This mission returns directly to town and never opens a field battle's loot or prisoner screens.
    [HarmonyPatch(typeof(PostBattleScreens), nameof(PostBattleScreens.Enter))]
    [HarmonyPrefix]
    private static bool EnterScreens(MapEvent mapEvent) =>
        !ContainerProvider.TryResolve<IRivalGangBattleService>(out var battles) || !battles.IsGangFight(mapEvent);

    [HarmonyPatch(typeof(Behavior), nameof(Behavior.rival_gang_quest_after_fight_init))]
    [HarmonyPrefix]
    private static bool AfterFight()
    {
        if (ContainerProvider.TryResolve<RivalGangEncounterHandler>(out var handler)) handler.AfterFight();
        return false;
    }

    [HarmonyPatch(typeof(NearbyPartyReinforcer), nameof(NearbyPartyReinforcer.CanReinforce))]
    [HarmonyPrefix]
    private static bool KeepFighters(MapEvent mapEvent, ref bool __result)
    {
        if (!ContainerProvider.TryResolve<IRivalGangBattleService>(out var battles) || !battles.IsGangFight(mapEvent))
            return true;
        __result = false;
        return false;
    }

    // The creation commit reaches all clients before the owner gets the separate mission notice.
    [HarmonyPatch(typeof(MapEventManager), nameof(MapEventManager.OnMapEventCreated))]
    [HarmonyPrefix]
    private static void Created(MapEvent mapEvent)
    {
        if (ModInformation.IsServer && ContainerProvider.TryResolve<IRivalGangBattleService>(out var battles) &&
            battles.IsGangFight(mapEvent) && ContainerProvider.TryResolve<IMapEventInitializationBarrier>(out var barrier))
            barrier.MarkPrivateBattle(mapEvent);
    }

    // A player joining mid-fight loads the rival party from the campaign snapshot instead of the creation commit.
    [HarmonyPatch(typeof(Quest), nameof(Quest.InitializeQuestOnGameLoad))]
    [HarmonyPostfix]
    private static void Loaded(Quest __instance)
    {
        var battle = __instance._rivalGangLeaderParty?.MapEvent;
        if (battle != null && ContainerProvider.TryResolve<IMapEventInitializationBarrier>(out var barrier))
            barrier.MarkPrivateBattle(battle);
    }
}
