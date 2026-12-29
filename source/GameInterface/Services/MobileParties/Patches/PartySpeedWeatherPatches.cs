using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Library;

namespace GameInterface.Services.MobileParties.Patches;

/// <summary>Use the dedicated server's clear weather for party speed without changing map or battle weather.</summary>
[HarmonyPatch]
internal static class PartySpeedWeatherPatches
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(DefaultPartySpeedCalculatingModel), nameof(DefaultPartySpeedCalculatingModel.CalculateLandBaseSpeed));
        yield return AccessTools.Method(typeof(DefaultPartySpeedCalculatingModel), nameof(DefaultPartySpeedCalculatingModel.CalculateFinalSpeed));

        // A local shower would also refresh the client's base speed between party version changes.
        yield return AccessTools.Method(typeof(MobileParty), nameof(MobileParty.IsBaseSpeedCacheInvalid));
        yield return AccessTools.Method(typeof(MobileParty), nameof(MobileParty.CalculateSpeedForPartyUnified));
    }

    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        bool checksSnow = original.Name == nameof(DefaultPartySpeedCalculatingModel.CalculateFinalSpeed);
        var read = AccessTools.Method(typeof(MapWeatherModel), checksSnow
            ? nameof(MapWeatherModel.GetWeatherEventInPosition)
            : nameof(MapWeatherModel.GetWeatherEffectOnTerrainForPosition));
        var replacement = AccessTools.Method(typeof(PartySpeedWeatherPatches), checksSnow ? nameof(ClearWeather) : nameof(DryTerrain));

        var codes = instructions.ToList();
        int matches = codes.Count(code => code.Calls(read) || code.Calls(replacement));
        if (matches != 1)
            throw new InvalidOperationException($"Expected one {read.Name} call in {original.Name}, found {matches}.");

        return codes.MethodReplacer(read, replacement);
    }

    private static MapWeatherModel.WeatherEvent ClearWeather(MapWeatherModel model, Vec2 position) =>
        MapWeatherModel.WeatherEvent.Clear;

    private static MapWeatherModel.WeatherEventEffectOnTerrain DryTerrain(MapWeatherModel model, Vec2 position) =>
        MapWeatherModel.WeatherEventEffectOnTerrain.Default;
}
