using Common;
using Common.Logging;
using GameInterface.Services.Locations;
using GameInterface.Services.Locations.Conversations.Patches;
using HarmonyLib;
using Serilog;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.MountAndBlade;
using Quest = SandBox.Issues.ProdigalSonIssueBehavior.ProdigalSonIssueQuest;

namespace GameInterface.Services.Issues.Quests.ProdigalSon.Patches;

/// <summary>Let the owner start vanilla's house fight when the shared mission is ready and retry refused starts.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class ProdigalSonFightPatches
{
    private static readonly ILogger Logger = LogManager.GetLogger<ProdigalSonFightPatches>();

    internal enum HouseTick
    {
        Wait,
        CalmSon,
        StartFight,
    }

    [HarmonyPatch(typeof(Quest), nameof(Quest.OnMissionTick))]
    [HarmonyPrefix]
    private static bool BeforeHouseTick(Quest __instance)
    {
        if (!__instance.IsOngoing || CampaignMission.Current?.Location != __instance._targetHouse ||
            Agent.Main == null) return false;
        if (ModInformation.IsClient && ContainerProvider.TryResolve<ILocationMissionCharacters>(out var characters) &&
            !characters.Ready(__instance)) return false;

        var fightFree = ContainerProvider.TryResolve<ILocationFightRegistry>(out var registry) &&
            registry.Current?.Busy == false;
        var firstTick = __instance._isFirstMissionTick;
        var tick = Classify(firstTick, firstTick && IsSonPresent(__instance), __instance._isHouseFightFinished, fightFree);
        if (tick == HouseTick.Wait) return false;

        // Busy covers a pending or active fight. A refused start can retry once the fight is free.
        if (tick == HouseTick.StartFight) __instance._isMissionFightInitialized = false;
        return true;
    }

    internal static HouseTick Classify(bool firstTick, bool sonPresent, bool finished, bool fightFree)
    {
        // Vanilla uses Agents.First to calm the son, even on a return visit after a win.
        if (firstTick && !sonPresent) return HouseTick.Wait;
        if (finished) return firstTick ? HouseTick.CalmSon : HouseTick.Wait;
        return fightFree ? HouseTick.StartFight : HouseTick.Wait;
    }

    [HarmonyPatch(typeof(Quest), nameof(Quest.HouseFightFinished))]
    [HarmonyPrefix]
    private static bool FightFinished(Quest __instance, bool isPlayerSideWon)
    {
        // The quest can be cancelled while the starter is waiting for admission or still fighting.
        if (!__instance.IsOngoing) return false;
        if (!isPlayerSideWon) return true;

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
