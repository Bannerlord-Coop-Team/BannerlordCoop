using Common;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.GameComponents;
using static TaleWorlds.CampaignSystem.ComponentInterfaces.MapWeatherModel;

namespace GameInterface.Services.Weather.Patches;

/// <summary>The server computes weather. Clients still run the node and visual update loops.</summary>
[HarmonyPatch]
internal static class WeatherPatches
{
    [HarmonyPrefix]
    [HarmonyPatch(typeof(MapWeatherCampaignBehavior), nameof(MapWeatherCampaignBehavior.OnSessionLaunchedEvent))]
    private static void BeginLaunch(out IWeatherGrid __state)
    {
        __state = null;
        if (ModInformation.IsServer && ContainerProvider.TryResolve(out __state))
            __state.BeginLaunch();
    }

    [HarmonyFinalizer]
    [HarmonyPatch(typeof(MapWeatherCampaignBehavior), nameof(MapWeatherCampaignBehavior.OnSessionLaunchedEvent))]
    private static void EndLaunch(IWeatherGrid __state, Exception __exception)
    {
        __state?.EndLaunch(__exception == null);
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(DefaultMapWeatherModel), nameof(DefaultMapWeatherModel.UpdateWeatherForPosition))]
    private static bool BeforeUpdate(DefaultMapWeatherModel __instance, CampaignVec2 position,
        ref WeatherEvent __result, out (IWeatherGrid Grid, int Index, WeatherEvent Previous) __state)
    {
        __state = default;
        if (!ContainerProvider.TryResolve<IWeatherGrid>(out var grid)) return true;

        // Even while loading or applying a received mission start, clients must never reroll the cache.
        if (ModInformation.IsClient)
        {
            __result = __instance.GetWeatherEventInPosition(position.ToVec2());
            return false;
        }

        int index = grid.Index(position.ToVec2());
        __state = (grid, index, __instance._weatherDataCache[index]);
        return true;
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(DefaultMapWeatherModel), nameof(DefaultMapWeatherModel.UpdateWeatherForPosition))]
    private static void AfterUpdate(WeatherEvent __result, (IWeatherGrid Grid, int Index, WeatherEvent Previous) __state)
    {
        if (__state.Grid != null && __state.Previous != __result)
            __state.Grid.Changed(__state.Index, __result);
    }

    // A battle can start between ticks. Use the cell that slowed the parties instead of sampling
    // snow at the exact battle position and changing the whole cell as the mission opens.
    [HarmonyTranspiler]
    [HarmonyPatch(typeof(DefaultMapWeatherModel), nameof(DefaultMapWeatherModel.GetAtmosphereModel))]
    private static IEnumerable<CodeInstruction> ReadCampaignWeather(IEnumerable<CodeInstruction> instructions)
    {
        var update = AccessTools.Method(typeof(MapWeatherModel), nameof(MapWeatherModel.UpdateWeatherForPosition));
        int replaced = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(update))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.Method(typeof(WeatherPatches), nameof(WeatherForMission));
                replaced++;
            }
            yield return instruction;
        }
        if (replaced != 1) throw new InvalidOperationException($"Expected one mission weather update, found {replaced}");
    }

    private static WeatherEvent WeatherForMission(MapWeatherModel model, CampaignVec2 position, CampaignTime time)
    {
        return ContainerProvider.TryResolve<IWeatherGrid>(out _)
            ? model.GetWeatherEventInPosition(position.ToVec2())
            : model.UpdateWeatherForPosition(position, time);
    }
}
