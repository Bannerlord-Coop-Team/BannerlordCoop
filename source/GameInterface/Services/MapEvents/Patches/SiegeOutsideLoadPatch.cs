using Common.Logging;
using HarmonyLib;
using Serilog;
using TaleWorlds.CampaignSystem.MapEvents;

namespace GameInterface.Services.MapEvents.Patches;

/// <summary>
/// Ends battles that outlived their siege before vanilla derives the settlement from the defending camp.
/// <see cref="MapEventLoadCleaner"/> releases their parties once the save is loaded.
/// </summary>
[HarmonyPatch(typeof(MapEventManager), nameof(MapEventManager.OnAfterLoad))]
internal class SiegeOutsideLoadPatch
{
    private static readonly ILogger Logger = LogManager.GetLogger<SiegeOutsideLoadPatch>();

    [HarmonyPrefix]
    private static void Prefix(MapEventManager __instance)
    {
        foreach (var battle in __instance._mapEvents)
        {
            if (battle.IsFinalized || battle.Component is not SiegeOutsideEventComponent outside) continue;
            if (battle.DefenderSide.LeaderParty?.SiegeEvent != null) continue;

            battle._state = MapEventState.WaitingRemoval;
            Logger.Warning("Ended loaded outside battle {MapEventId} at {SettlementId} because its siege ended",
                battle.StringId, outside.MapEventSettlement?.StringId);
        }
    }
}
