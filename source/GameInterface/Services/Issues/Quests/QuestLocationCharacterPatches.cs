using Common;
using GameInterface.Services.Locations;
using HarmonyLib;
using SandBox.Issues;
using System;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using Feud = SandBox.Issues.FamilyFeudIssueBehavior.FamilyFeudIssueQuest;
using Son = SandBox.Issues.ProdigalSonIssueBehavior.ProdigalSonIssueQuest;

namespace GameInterface.Services.Issues.Quests;

/// <summary>Collect only the owner's mission placements. The location host still builds ordinary town population.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class QuestLocationCharacterPatches
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Son), nameof(Son.BeforeMissionOpened));
        yield return AccessTools.Method(typeof(Feud), nameof(Feud.OnBeforeMissionOpened));
        yield return AccessTools.Method(typeof(NotableWantsDaughterFoundIssueBehavior.NotableWantsDaughterFoundIssueQuest),
            nameof(NotableWantsDaughterFoundIssueBehavior.NotableWantsDaughterFoundIssueQuest.OnBeforeMissionOpened));
    }

    private static void Prefix(object __instance, out IDisposable __state)
    {
        __state = null;
        if (ModInformation.IsServer || !ContainerProvider.TryResolve<ILocationMissionCharacters>(out var characters)) return;
        __state = characters.Capture();
        // Only the population host gets the ready-to-spawn event, which would omit the culprit on a guest.
        if (__instance is Feud feud)
            feud.LocationCharactersAreReadyToSpawn(null);
    }

    private static void Finalizer(IDisposable __state) => __state?.Dispose();
}

/// <summary>The owner's village placement was already collected before opening the mission.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Feud), nameof(Feud.LocationCharactersAreReadyToSpawn))]
internal class FamilyFeudPopulationPatch
{
    private static bool Prefix()
        => !ContainerProvider.TryResolve<ILocationNpcAuthorityState>(out var authority) || !authority.IsReplayingNativePopulation;
}

/// <summary>The first house tick searches for the son and takes the entire enemy list in one pass.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Son), nameof(Son.OnMissionTick))]
internal class ProdigalSonPopulationPatch
{
    private static bool Prefix(Son __instance)
    {
        if (!__instance._isFirstMissionTick || CampaignMission.Current?.Location != __instance._targetHouse) return true;
        return !ContainerProvider.TryResolve<ILocationMissionCharacters>(out var characters) ||
            !characters.WaitingForAgents(__instance._targetHouse);
    }
}
