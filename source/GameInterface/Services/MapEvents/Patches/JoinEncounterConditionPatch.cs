using Common;
using GameInterface.Services.MapEvents.Extensions;
using HarmonyLib;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Localization;

namespace GameInterface.Services.MapEvents.Patches;

/// <summary>
/// Decides the help attackers and defenders join options on a client while the battle is not ready, a join request awaits the server reply, or the battle is an active slow raid.
/// </summary>
[HarmonyPatch]
internal class JoinEncounterConditionPatch
{
    internal static readonly TextObject PendingTooltip = new("{=str_coop_battle_join_pending}Waiting for the server to finish your battle join.");

    private const string HelpAttackersCondition = nameof(EncounterGameMenuBehavior.game_menu_join_encounter_help_attackers_on_condition);
    private const string HelpDefendersCondition = nameof(EncounterGameMenuBehavior.game_menu_join_encounter_help_defenders_on_condition);

    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(EncounterGameMenuBehavior), HelpAttackersCondition);
        yield return AccessTools.Method(typeof(EncounterGameMenuBehavior), HelpDefendersCondition);
    }

    // Refuses the join option while vanilla's condition would throw, before the server sets the battle up on this
    // client or after the encounter closes.
    [HarmonyPrefix]
    private static bool Prefix(MenuCallbackArgs args, ref bool __result)
    {
        if (ModInformation.IsServer) return true;

        var battle = PlayerEncounter.Current.GetEncounteredBattleOrNull();
        if (HasLeaderParties(battle)) return true;

        __result = false;
        args.IsEnabled = false;
        args.Tooltip = BattleModeEncounterOptionsPatch.BattleNotReadyTooltip;
        return false;
    }

    // Vanilla reads the leader of the side not being joined, and a client's sides and leaders arrive after the battle.
    private static bool HasLeaderParties(MapEvent battle) =>
        battle?.AttackerSide?.LeaderParty != null && battle.DefenderSide?.LeaderParty != null;

    // Refuses helping the attackers of an active slow village raid, and disables Help while the main party awaits a server join reply.
    [HarmonyPostfix]
    private static void Postfix(MethodBase __originalMethod, MenuCallbackArgs args, ref bool __result)
    {
        if (__originalMethod.Name == HelpAttackersCondition &&
            PlayerEncounter.Current.GetEncounteredBattleOrNull().IsActiveSlowVillageRaid())
        {
            __result = false;
            args.IsEnabled = false;
            args.Tooltip = TextObject.GetEmpty();
            return;
        }

        if (ModInformation.IsServer || !__result) return;

        if (ContainerProvider.TryResolve<IBattleJoinRequestTracker>(out var requests) && requests.IsWaiting(PartyBase.MainParty))
            DisableWhileWaiting(args);
    }

    internal static bool IsJoinPendingForEncounter()
    {
        var encounter = PlayerEncounter.Current;
        // Use the stored battle even if the encountered party has since detached from it.
        var battle = encounter?._mapEvent ?? encounter.GetEncounteredBattleOrNull();
        return battle != null && ContainerProvider.TryResolve<IBattleJoinRequestTracker>(out var requests) &&
            requests.IsWaitingFor(PartyBase.MainParty, battle);
    }

    internal static void DisableWhileWaiting(MenuCallbackArgs args)
    {
        args.IsEnabled = false;
        args.Tooltip = PendingTooltip;
    }
}
