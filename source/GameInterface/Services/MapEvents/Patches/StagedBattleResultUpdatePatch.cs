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
    // results on either side, a staged raid or siege capture result, a siege assault defender, or a win over parties
    // whose loot is still to come.
    internal static bool HoldsBattleResultEncounter(PlayerEncounter encounter)
    {
        if (encounter?._mapEvent is not MapEvent mapEvent || !encounter.IsBattleResultEncounter()) return false;

        bool defendsSiegeAssault = mapEvent.IsSiegeAssault && encounter.PlayerSide == BattleSideEnum.Defender;
        return mapEvent.WaitsForServerResults() ||
            KeepsStagedResultBattle(encounter) ||
            defendsSiegeAssault ||
            HasLootFromParties(encounter);
    }

    /// <summary>Whether a won raid simulation or a held siege capture still needs its battle at End.</summary>
    internal static bool KeepsStagedResultBattle(PlayerEncounter encounter) =>
        IsStagedRaidSimulationResult(encounter) || SiegeCaptureMenuHoldPatch.HoldsCaptureResult(encounter);

    /// <summary>
    /// Whether a winner still gets the server's loot without a simulation whose exit resumes it. The loser is staged straight
    /// to End, and an attack on a settlement keeps its own result flow.
    /// </summary>
    internal static bool HasLootFromParties(PlayerEncounter encounter)
    {
        var mapEvent = encounter._mapEvent;
        bool isOverVillage = mapEvent.IsVillageHostileAction();
        bool attacksSettlement = (mapEvent.IsSiegeAssault || isOverVillage) && encounter.PlayerSide == BattleSideEnum.Attacker;
        // Every village visitor's encounter starts on the defender side, so a raider's can still say that after the raid.
        attacksSettlement |= isOverVillage && mapEvent.WinningSide == BattleSideEnum.Attacker;
        return !attacksSettlement &&
            encounter.BattleSimulation == null &&
            encounter.EncounterState != PlayerEncounterState.End;
    }

    /// <summary>Whether the player won the mission and waits for the server to end the battle and send the loot.</summary>
    internal static bool WaitsForWonLoot(PlayerEncounter encounter) =>
        encounter.EncounterState == PlayerEncounterState.ApplyResults &&
        encounter._campaignBattleResult?.PlayerVictory == true &&
        HasLootFromParties(encounter);

    private static bool IsStagedRaidSimulationResult(PlayerEncounter encounter) =>
        encounter?._mapEvent is MapEvent mapEvent &&
        mapEvent.IsRaidHostileAction() &&
        encounter.BattleSimulation != null &&
        mapEvent.WinningSide == encounter.PlayerSide;

    // A held send troops encounter waits on its result menu, because the server commits no loot for it.
    private static bool HasLootToResume(PlayerEncounter encounter) =>
        HoldsBattleResultEncounter(encounter) && !encounter._mapEvent.IsSendTroopsHideout();
}
