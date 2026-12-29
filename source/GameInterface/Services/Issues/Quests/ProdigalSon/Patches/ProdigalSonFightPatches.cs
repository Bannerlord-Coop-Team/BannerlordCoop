using Common.Logging;
using GameInterface.Services.Locations;
using GameInterface.Services.Locations.Conversations.Patches;
using GameInterface.Services.Locations.Patches;
using HarmonyLib;
using SandBox.Missions.MissionLogics;
using Serilog;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Quest = SandBox.Issues.ProdigalSonIssueBehavior.ProdigalSonIssueQuest;

namespace GameInterface.Services.Issues.Quests.ProdigalSon.Patches;

/// <summary>Let the owner start vanilla's house fight when the shared mission is ready and retry refused starts.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class ProdigalSonFightPatches
{
    private static readonly ILogger Logger = LogManager.GetLogger<ProdigalSonFightPatches>();

    [HarmonyPatch(typeof(Quest), nameof(Quest.OnMissionTick))]
    [HarmonyPrefix, HarmonyPriority(Priority.Last)]
    private static bool BeforeHouseTick(Quest __instance)
    {
        if (!__instance.IsOngoing || CampaignMission.Current?.Location != __instance._targetHouse ||
            Agent.Main == null) return false;

        if (__instance._isFirstMissionTick && !IsSonPresent(__instance)) return false;
        if (__instance._isHouseFightFinished) return __instance._isFirstMissionTick;
        if (__instance._isMissionFightInitialized) return false;

        var fight = LocationFightPatches.Current;
        if (fight == null || fight.Busy) return false;

        // StartCustomFight can refuse synchronously on this very tick.
        fight.StartRefused -= OnRefused;
        fight.StartRefused += OnRefused;
        return true;
    }

    private static void OnRefused(MissionFightHandler.OnFightEndDelegate callback)
    {
        if (callback?.Target is not Quest quest || callback != quest.HouseFightFinished) return;
        quest._isMissionFightInitialized = false;
        var fight = LocationFightPatches.Current;
        if (fight != null) fight.StartRefused -= OnRefused;
    }

    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnMissionEnded))]
    [HarmonyPrefix]
    private static void MissionEnded(IMission mission)
    {
        var fight = (mission as Mission)?.MissionBehaviors?.OfType<ILocationFightSource>().FirstOrDefault()?.Fight;
        if (fight != null) fight.StartRefused -= OnRefused;
    }

    [HarmonyPatch(typeof(Quest), nameof(Quest.HouseFightFinished))]
    [HarmonyPrefix]
    private static bool FightFinished(Quest __instance, bool isPlayerSideWon)
    {
        var fight = LocationFightPatches.Current;
        if (fight != null) fight.StartRefused -= OnRefused;

        // The quest can be cancelled while the starter is waiting for admission or still fighting.
        if (!__instance.IsOngoing) return false;
        if (!isPlayerSideWon) return true;

        ProdigalSonBranchPatches.BeforeBranch(__instance, ProdigalSonBranch.WonFight);
        if (Agent.Main != null && IsSonPresent(__instance)) return true;

        // Vanilla dereferences the son even when his agent is gone. Re-entry spawns just the rescued son.
        __instance._isHouseFightFinished = true;
        Logger.Warning("The rescue conversation for {quest} must wait for the next house visit", __instance.StringId);
        return false;
    }

    private static bool IsSonPresent(Quest quest) => Mission.Current?.Agents.Any(agent =>
        agent.Character == quest._prodigalSon.CharacterObject && agent.IsActive()) == true;

    [HarmonyPatch(typeof(Quest), nameof(Quest.OnTargetReached))]
    [HarmonyPrefix]
    private static bool StartRescueDialog(Quest __instance, Agent agent, ref Agent targetAgent, ref bool __result)
    {
        if (__instance.IsOngoing)
            LocationConversationPatches.RequestScriptedConversation(agent, () => __instance.IsOngoing);

        targetAgent = null;
        __result = false;
        return false;
    }

    [HarmonyPatch(typeof(Quest), nameof(Quest.OnEndHouseMissionDialog))]
    [HarmonyPrefix]
    private static bool EndHouseDialog(Quest __instance) =>
        __instance.IsOngoing && CampaignMission.Current?.Location == __instance._targetHouse;
}
