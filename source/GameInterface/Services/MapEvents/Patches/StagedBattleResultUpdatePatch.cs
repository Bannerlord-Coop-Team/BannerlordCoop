using Common;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.SiegeEvents.Patches;
using HarmonyLib;
using System.Runtime.CompilerServices;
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
    // Battles the server ended for "Capture the enemy.".
    private static readonly ConditionalWeakTable<MapEvent, object> capturedBattles = new();

    internal static void HoldCapturedBattle(MapEvent mapEvent) => capturedBattles.GetOrCreateValue(mapEvent);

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
    // results on either side, a staged raid or siege capture result, a siege assault defender, or a win by
    // "Capture the enemy.".
    internal static bool HoldsBattleResultEncounter(PlayerEncounter encounter) =>
        encounter?._mapEvent is MapEvent mapEvent &&
        (mapEvent.WaitsForServerResults() ||
         KeepsStagedResultBattle(encounter) ||
         (mapEvent.IsSiegeAssault && encounter.PlayerSide == BattleSideEnum.Defender) ||
         WonByCapture(encounter)) &&
        encounter.IsBattleResultEncounter();

    /// <summary>Whether a won raid simulation or a held siege capture still needs its battle at End.</summary>
    internal static bool KeepsStagedResultBattle(PlayerEncounter encounter) =>
        IsStagedRaidSimulationResult(encounter) || SiegeCaptureMenuHoldPatch.HoldsCaptureResult(encounter);

    // The server's result puts a winner on the first loot step and a loser on End, where nothing is left to show.
    private static bool WonByCapture(PlayerEncounter encounter) =>
        capturedBattles.TryGetValue(encounter._mapEvent, out _) && encounter.EncounterState != PlayerEncounterState.End;

    private static bool IsStagedRaidSimulationResult(PlayerEncounter encounter) =>
        encounter?._mapEvent is MapEvent mapEvent &&
        mapEvent.IsRaidHostileAction() &&
        encounter.BattleSimulation != null &&
        mapEvent.WinningSide == encounter.PlayerSide;

    // A held send troops encounter waits on its result menu, because the server commits no loot for it.
    private static bool HasLootToResume(PlayerEncounter encounter) =>
        HoldsBattleResultEncounter(encounter) && !encounter._mapEvent.IsSendTroopsHideout();
}
