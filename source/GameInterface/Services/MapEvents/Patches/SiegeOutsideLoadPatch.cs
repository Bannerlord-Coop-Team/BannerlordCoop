using Common.Logging;
using HarmonyLib;
using Serilog;
using TaleWorlds.CampaignSystem.MapEvents;

namespace GameInterface.Services.MapEvents.Patches;

/// <summary>
/// Drops battles that outlived their siege before vanilla derives the settlement from the defending camp.
/// </summary>
[HarmonyPatch(typeof(MapEventManager), nameof(MapEventManager.OnAfterLoad))]
internal class SiegeOutsideLoadPatch
{
    private static readonly ILogger Logger = LogManager.GetLogger<SiegeOutsideLoadPatch>();

    [HarmonyPrefix]
    private static void Prefix(MapEventManager __instance)
    {
        var battles = __instance._mapEvents;
        for (int i = battles.Count - 1; i >= 0; i--)
        {
            var battle = battles[i];
            if (battle.IsFinalized || battle.Component is not SiegeOutsideEventComponent outside)
                continue;

            // The same party can besiege the same settlement again after the saved battle started.
            var siege = battle.DefenderSide.LeaderParty?.SiegeEvent;
            if (siege != null && siege.BesiegedSettlement?.SiegeEvent == siege &&
                (outside.MapEventSettlement == null || outside.MapEventSettlement == siege.BesiegedSettlement) &&
                siege.SiegeStartTime <= battle.BattleStartTime)
                continue;

            // Both sides load before registration. Break only this battle's links, without the casualties
            // and siege callbacks that HandleMapEventEnd and FinalizeEvent can apply.
            battle._state = MapEventState.WaitingRemoval;
            foreach (var side in battle._sides)
            {
                foreach (var participant in side.Parties)
                {
                    var party = participant?.Party;
                    if (party?.MapEvent != battle) continue;

                    party._mapEventSide = null;
                    if (party.IsMobile) party.MobileParty._eventPositionAdder = default;
                }
                side.Clear();
            }
            battles.RemoveAt(i);
            Logger.Warning("Removed loaded outside battle {MapEventId} at {SettlementId} because its siege ended",
                battle.StringId, outside.MapEventSettlement?.StringId);
        }
    }
}
