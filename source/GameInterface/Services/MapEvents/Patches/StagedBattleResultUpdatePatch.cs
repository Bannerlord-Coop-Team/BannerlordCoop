using Common;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.MapEvents.Participation;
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

    /// <summary>Whether a battle result encounter must stay open after its map event is destroyed.</summary>
    internal static bool HoldsBattleResultEncounter(PlayerEncounter encounter)
    {
        if (encounter?._mapEvent is not MapEvent mapEvent) return false;
        if (!encounter.IsBattleResultEncounter()) return false;

        return mapEvent.WaitsForServerResults() ||
            KeepsStagedResultBattle(encounter) ||
            IsSiegeAssaultDefender(encounter) ||
            WonByCapturingEnemy(encounter);
    }

    /// <summary>Whether a won raid simulation or a held siege capture still needs its battle at End.</summary>
    internal static bool KeepsStagedResultBattle(PlayerEncounter encounter) =>
        IsStagedRaidSimulationResult(encounter) || SiegeCaptureMenuHoldPatch.HoldsCaptureResult(encounter);

    // A defender gets the loot first; SiegeDefenderVictoryHandler opens the siege defeated menu once this encounter is over.
    private static bool IsSiegeAssaultDefender(PlayerEncounter encounter) =>
        encounter._mapEvent.IsSiegeAssault && encounter.PlayerSide == BattleSideEnum.Defender;

    // The server's result puts a winner on the first loot step and a loser on End, where nothing is left to show.
    private static bool WonByCapturingEnemy(PlayerEncounter encounter) =>
        encounter.EncounterState != PlayerEncounterState.End &&
        ContainerProvider.TryResolve<ICaptureEnemyTracker>(out var tracker) &&
        tracker.IsEnemyCaptured(encounter._mapEvent);

    private static bool IsStagedRaidSimulationResult(PlayerEncounter encounter) =>
        encounter?._mapEvent is MapEvent mapEvent &&
        mapEvent.IsRaidHostileAction() &&
        encounter.BattleSimulation != null &&
        mapEvent.WinningSide == encounter.PlayerSide;

    // A held send troops encounter waits on its result menu, because the server commits no loot for it.
    private static bool HasLootToResume(PlayerEncounter encounter) =>
        HoldsBattleResultEncounter(encounter) && !encounter._mapEvent.IsSendTroopsHideout();
}
