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
using TaleWorlds.Core;
using TaleWorlds.Localization;

namespace GameInterface.Services.MapEvents.Patches;

/// <summary>
/// Gates client Help options while a battle is unready or a join reply is pending, and for hideouts and active slow raids.
/// In a practice battle the practice join rule decides whether they can be picked.
/// </summary>
[HarmonyPatch]
internal class JoinEncounterConditionPatch
{
    internal static readonly TextObject PendingJoinTooltip =
        new("{=str_coop_battle_join_pending}Waiting for the server to finish your battle join.");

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
        // Hideouts join through the shared troop selection.
        if (battle?.IsHideoutBattle == true)
        {
            __result = false;
            return false;
        }

        if (!HasLeaderParties(battle))
        {
            __result = false;
            args.IsEnabled = false;
            args.Tooltip = BattleModeEncounterOptionsPatch.BattleNotReadyTooltip;
            return false;
        }

        if (!PracticeBattles.IsPractice(battle)) return true;

        // Vanilla only offers Help against an enemy, and a practice battle is for players who are not at war.
        __result = true;
        SetPracticeHelp(args, battle);
        return false;
    }

    private static void SetPracticeHelp(MenuCallbackArgs args, MapEvent practiceBattle)
    {
        args.optionLeaveType = GameMenuOption.LeaveType.DefendAction;
        if (!ContainerProvider.TryResolve<IPracticeBattleService>(out var practiceBattles)) return;

        var refusal = practiceBattles.GetJoinRefusal(practiceBattle, PartyBase.MainParty);
        if (refusal == PracticeBattleRefusal.None) return;

        args.IsEnabled = false;
        args.Tooltip = GameTexts.FindText(refusal switch
        {
            PracticeBattleRefusal.HostOff => "str_coop_practice_battle_host_off",
            PracticeBattleRefusal.AtWar => "str_coop_practice_battle_at_war",
            _ => "str_coop_practice_battle_unavailable",
        });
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

        DisableIfMainPartyJoinIsPending(args);
    }

    // A join option must not send a second join while the server is deciding the first, even for another battle.
    internal static void DisableIfMainPartyJoinIsPending(MenuCallbackArgs args)
    {
        if (!ContainerProvider.TryResolve<IBattleJoinRequestTracker>(out var requests)) return;
        if (!requests.TryGetPendingJoin(PartyBase.MainParty, out _)) return;

        args.IsEnabled = false;
        args.Tooltip = PendingJoinTooltip;
    }
}
