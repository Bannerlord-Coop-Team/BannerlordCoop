using Common.Logging;
using HarmonyLib;
using Serilog;
using TaleWorlds.CampaignSystem.MapEvents;

namespace GameInterface.Services.MapEvents.Patches;

/// <summary>
/// Ends outside battles and sally-outs that lost the defending camp before vanilla reads its siege.
/// <see cref="MapEventLoadCleaner"/> releases their parties once the save is loaded.
/// </summary>
[HarmonyPatch(typeof(MapEventManager), nameof(MapEventManager.OnAfterLoad))]
internal class SiegeBattleLoadPatch
{
    private static readonly ILogger Logger = LogManager.GetLogger<SiegeBattleLoadPatch>();

    [HarmonyPrefix]
    private static void Prefix(MapEventManager __instance)
    {
        foreach (var battle in __instance._mapEvents)
        {
            if (battle.IsFinalized) continue;
            var component = battle.Component;
            if (component is not (SiegeOutsideEventComponent or SiegeSallyOutEventComponent)) continue;
            if (battle.DefenderSide.LeaderParty?.SiegeEvent != null) continue;

            battle._state = MapEventState.WaitingRemoval;
            Logger.Warning("Ended loaded battle {MapEventId} ({Component}) at {SettlementId} because its siege ended",
                battle.StringId, component.GetType().Name, component.MapEventSettlement?.StringId);
        }
    }
}
