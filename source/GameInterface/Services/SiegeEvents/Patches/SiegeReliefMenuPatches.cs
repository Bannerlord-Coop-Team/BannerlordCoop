using Common;
using Common.Logging;
using Common.Messaging;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.BesiegerCamps.Extensions;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.SiegeEvents.Messages;
using HarmonyLib;
using Serilog;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;

namespace GameInterface.Services.SiegeEvents.Patches;

/// <summary>Checks relief options during a battle and routes camp attacks to the ongoing fight or the server.</summary>
[HarmonyPatch]
internal class SiegeReliefMenuPatches
{
    private static readonly ILogger Logger = LogManager.GetLogger<SiegeReliefMenuPatches>();

    [HarmonyPatch(typeof(EncounterGameMenuBehavior), nameof(EncounterGameMenuBehavior.attack_besieger_side_on_condition))]
    [HarmonyPostfix]
    private static void AttackConditionPostfix(MenuCallbackArgs args, bool __result)
    {
        if (__result) SiegeEntryFlowPatches.CheckActiveBattle(args, breakIn: false);
    }

    [HarmonyPatch(typeof(EncounterGameMenuBehavior), nameof(EncounterGameMenuBehavior.break_in_to_help_defender_side_on_condition))]
    [HarmonyPostfix]
    private static void BreakInConditionPostfix(MenuCallbackArgs args, bool __result)
    {
        if (__result) SiegeEntryFlowPatches.CheckActiveBattle(args, breakIn: true);
    }

    // The same consequence also handles ordinary field and village encounters.
    [HarmonyPatch(typeof(EncounterGameMenuBehavior), nameof(EncounterGameMenuBehavior.game_menu_join_encounter_help_defenders_on_consequence))]
    [HarmonyPrefix]
    private static bool AttackCampPrefix(MenuCallbackArgs args)
    {
        if (ModInformation.IsServer || args?.MenuContext?.GameMenu?.StringId != "join_siege_event") return true;

        var settlement = Settlement.CurrentSettlement;
        var camp = settlement?.SiegeEvent?.BesiegerCamp;
        if (camp == null)
        {
            Logger.Warning("Cannot attack the camp at {Settlement}: the siege camp is gone", settlement?.StringId);
            MessageBroker.Instance.Publish(null, new ShowLocalizedInformation(SiegeTexts.SiegeChanged));
            return false;
        }
        var battle = SiegeEntryFlowPatches.ActiveBattle;
        if (battle != null && battle.ContainsPlayerParty())
        {
            SiegeEntryFlowPatches.JoinBattle(battle, battle.CampSide().GetOppositeSide());
            return false;
        }
        if (!camp.HasPlayer()) return true;

        MessageBroker.Instance.Publish(null, new CampAssaultAttempted(MobileParty.MainParty, settlement));
        return false;
    }
}
