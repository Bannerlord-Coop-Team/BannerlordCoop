using Common.Logging;
using HarmonyLib;
using Serilog;
using System;
using TaleWorlds.Library;
using TaleWorlds.SaveSystem.Save;

namespace GameInterface.Services.Save.Patches;

/// <summary>
/// Ends a save whose background write failed as a failed save. Vanilla's PrintStatus rethrows the faulted write
/// before Game clears its active save, so every tick threw again and the save never ended.
/// </summary>
[HarmonyPatch(typeof(SaveOutput), nameof(SaveOutput.PrintStatus))]
internal class SaveOutputPatches
{
    private static readonly ILogger Logger = LogManager.GetLogger<SaveOutputPatches>();

    [HarmonyFinalizer]
    internal static Exception Finalizer(SaveOutput __instance, Exception __exception)
    {
        if (__exception == null) return null;

        Logger.Error(__exception, "The game save failed");
        // Result keeps its default of Success when the write faults, so mark it failed for SaveHandler and the players
        __instance.Result = SaveResult.GeneralFailure;
        return null;
    }
}
