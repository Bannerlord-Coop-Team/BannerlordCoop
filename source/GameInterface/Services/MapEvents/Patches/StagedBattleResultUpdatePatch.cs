using Common;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.SiegeEvents.Patches;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.MapEvents.Patches;

/// <summary>
/// Resumes staged battle results after the server removes the event and its presentation closes.
/// </summary>
[HarmonyPatch(typeof(MapState), "OnMapModeTick")]
internal static class StagedBattleResultUpdatePatch
{
    private static void Postfix(MapState __instance)
    {
        if (ModInformation.IsServer || Mission.Current != null || MissionState.Current != null ||
            Game.Current?.GameStateManager?.ActiveState != __instance) return;
        // A raid's menu init can run while the scoreboard is leaving; retry the preserved results once it closes.
        if (__instance.IsSimulationActive) return;
        var encounter = PlayerEncounter.Current;
        if (!HasLootToResume(encounter) ||
            Campaign.Current.MapEventManager.MapEvents.Contains(encounter._mapEvent)) return;
        // A captured lord conversation is open; updating now would reopen it every tick.
        if (Campaign.Current.ConversationManager?.IsConversationInProgress == true) return;

        // Custom hideout menus, the siege defeated menu and an empty map have no native menu init callback
        // to resume the loot flow.
        PlayerEncounter.Update();
    }

    // Whether a battle result encounter must stay open after its map event is destroyed: a battle that waits for server
    // results on either side, a staged raid or siege capture result, a siege assault defender, or an encounter
    // that gets the server's loot straight on the map.
    internal static bool HoldsBattleResultEncounter(PlayerEncounter encounter)
    {
        if (encounter?._mapEvent is not MapEvent mapEvent || !encounter.IsBattleResultEncounter()) return false;

        // Also held at End and with a simulation, which the map loot check leaves out.
        bool defendsSiegeAssault = mapEvent.IsSiegeAssault && encounter.PlayerSide == BattleSideEnum.Defender;
        return mapEvent.WaitsForServerResults() ||
            KeepsStagedResultBattle(encounter) ||
            defendsSiegeAssault ||
            // A loser is staged straight to End.
            (encounter.EncounterState != PlayerEncounterState.End && encounter.UsesMapLootFlow());
    }

    /// <summary>Whether a won raid simulation or a held siege capture still needs its battle at End.</summary>
    internal static bool KeepsStagedResultBattle(PlayerEncounter encounter) =>
        IsStagedRaidSimulationResult(encounter) || SiegeCaptureMenuHoldPatch.HoldsCaptureResult(encounter);

    private static bool IsStagedRaidSimulationResult(PlayerEncounter encounter) =>
        encounter?._mapEvent is MapEvent mapEvent &&
        mapEvent.IsRaidHostileAction() &&
        encounter.BattleSimulation != null &&
        mapEvent.WinningSide == encounter.PlayerSide;

    // A held send troops encounter waits on its result menu, because the server commits no loot for it.
    private static bool HasLootToResume(PlayerEncounter encounter) =>
        HoldsBattleResultEncounter(encounter) && !encounter._mapEvent.IsSendTroopsHideout();
}
