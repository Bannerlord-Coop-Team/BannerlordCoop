using Common;
using GameInterface.Policies;
using GameInterface.Services.MapEvents.Extensions;
using HarmonyLib;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;

namespace GameInterface.Services.MapEvents.Patches;

/// <summary>
/// Joins a client to a village raid, force supplies or force volunteers event through the server's party add.
/// </summary>
[HarmonyPatch]
internal class VillageHostileActionJoinEncounterPatch
{
    private const string HelpAttackersConsequence = nameof(EncounterGameMenuBehavior.game_menu_join_encounter_help_attackers_on_consequence);
    private const string HelpDefendersConsequence = nameof(EncounterGameMenuBehavior.game_menu_join_encounter_help_defenders_on_consequence);

    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(EncounterGameMenuBehavior), HelpAttackersConsequence);
        yield return AccessTools.Method(typeof(EncounterGameMenuBehavior), HelpDefendersConsequence);
    }

    private enum JoinEncounterAction
    {
        RunVanilla,
        ShowRaidOccupied,
        JoinAndWait,
        JoinAndSwitchToEncounter,
        JoinAndSwitchToRaidingVillage,
    }

    [HarmonyPrefix]
    private static bool Prefix(MethodBase __originalMethod)
    {
        if (CallOriginalPolicy.IsOriginalAllowed() || ModInformation.IsServer) return true;

        var mapEvent = PlayerEncounter.Current.GetEncounteredBattleOrNull();
        var side = __originalMethod.Name == HelpAttackersConsequence ? BattleSideEnum.Attacker : BattleSideEnum.Defender;
        var action = ChooseAction(mapEvent, side, MobileParty.MainParty);

        switch (action)
        {
            case JoinEncounterAction.ShowRaidOccupied:
                GameMenu.SwitchToMenu("raid_occupied");
                return false;

            case JoinEncounterAction.JoinAndSwitchToEncounter:
                PlayerEncounter.JoinBattle(side);
                GameMenu.SwitchToMenu("encounter");
                return false;

            case JoinEncounterAction.JoinAndSwitchToRaidingVillage:
                PlayerEncounter.JoinBattle(side);
                GameMenu.SwitchToMenu("raiding_village");
                MobileParty.MainParty.SetMoveModeHold();
                return false;

            case JoinEncounterAction.JoinAndWait:
                // Encounter menu init reads the joiner's side, so the refresher opens it after the server's add.
                PlayerEncounter.JoinBattle(side);
                return false;

            case JoinEncounterAction.RunVanilla:
            default:
                return true;
        }
    }

    private static JoinEncounterAction ChooseAction(MapEvent mapEvent, BattleSideEnum side, MobileParty mainParty)
    {
        if (!mapEvent.IsVillageHostileAction())
            return JoinEncounterAction.RunVanilla;

        if (side == BattleSideEnum.Attacker && mapEvent.IsRaidHostileAction())
        {
            if (mapEvent.IsActiveSlowVillageRaid())
                return JoinEncounterAction.ShowRaidOccupied;

            // UpdateVillageHostileActionEncounterPrefix skips the side read for defended raids while surrender is pending.
            // That lets the attacker open encounter before the server add arrives.
            return mapEvent.DefenderSide.TroopCount > 0
                ? JoinEncounterAction.JoinAndSwitchToEncounter
                : JoinEncounterAction.JoinAndSwitchToRaidingVillage;
        }

        // Vanilla sends an undefended attacker that doesn't lead an army to army_wait or menu_siege_strategies, which never read its side.
        var vanillaSkipsEncounter = side == BattleSideEnum.Attacker &&
            mapEvent.DefenderSide.TroopCount == 0 && mainParty.Army?.LeaderParty != mainParty;
        return vanillaSkipsEncounter
            ? JoinEncounterAction.RunVanilla
            : JoinEncounterAction.JoinAndWait;
    }
}
