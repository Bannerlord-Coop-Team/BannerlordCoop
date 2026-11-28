using Common;
using Common.Messaging;
using GameInterface.Policies;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages;
using HarmonyLib;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;

namespace GameInterface.Services.Villages.Patches;

// Vanilla's Continue consequence grants rewards and finalizes locally; in co-op the server applies
// force-action outcomes when the map event finalizes with an attacker victory.
[HarmonyPatch]
internal class VillageForceActionSuccessConsequencePatch
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(
            typeof(VillageHostileActionCampaignBehavior),
            nameof(VillageHostileActionCampaignBehavior.village_force_supplies_ended_successfully_on_consequence));
        yield return AccessTools.Method(
            typeof(VillageHostileActionCampaignBehavior),
            nameof(VillageHostileActionCampaignBehavior.village_force_volunteers_ended_successfully_on_consequence));
    }

    [HarmonyPrefix]
    private static bool Prefix()
    {
        if (CallOriginalPolicy.IsOriginalAllowed()) return true;
        if (ModInformation.IsServer) return true;

        var mapEvent = PlayerEncounter.Battle ?? MapEvent.PlayerMapEvent;
        if (mapEvent != null && !mapEvent.IsFinalized)
        {
            HandleActiveForceAction(mapEvent);
            return false;
        }

        CloseLocalForceActionMenu();
        return false;
    }

    private static void HandleActiveForceAction(MapEvent mapEvent)
    {
        if (mapEvent.BattleState != BattleState.None)
            return;

        if (!mapEvent.IsForceHostileAction() || HasHealthyDefenders(mapEvent))
        {
            GameMenu.SwitchToMenu("encounter");
            return;
        }

        // Write the field directly so the managed BattleState setter does not log a client write error.
        mapEvent._battleState = BattleState.AttackerVictory;
        MessageBroker.Instance.Publish(mapEvent, new MapEventBattleStateChangeAttempted(mapEvent, BattleState.AttackerVictory));
    }

    private static bool HasHealthyDefenders(MapEvent mapEvent)
    {
        return mapEvent.PartiesOnSide(BattleSideEnum.Defender)
            .Any(party => party.Party.NumberOfHealthyMembers > 0);
    }

    private static void CloseLocalForceActionMenu()
    {
        var encounter = PlayerEncounter.Current;
        if (encounter == null)
        {
            GameMenu.ExitToLast();
            return;
        }

        encounter.ForceSupplies = false;
        encounter.ForceVolunteers = false;

        if (MobileParty.MainParty.CurrentSettlement?.IsVillage == true)
        {
            GameMenu.SwitchToMenu("village");
            return;
        }

        PlayerEncounter.Finish(true);
    }
}