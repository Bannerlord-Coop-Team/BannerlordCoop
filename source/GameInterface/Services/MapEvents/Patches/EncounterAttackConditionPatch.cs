using Common.Logging;
using GameInterface.Configuration;
using GameInterface.Services.MapEvents.Extensions;
using HarmonyLib;
using Helpers;
using Serilog;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Localization;

namespace GameInterface.Services.MapEvents.Patches;

/// <summary>
/// Allows wounded players to attack when configured or when they lead an army in a field battle.
/// </summary>
[HarmonyPatch(typeof(MenuHelper), nameof(MenuHelper.EncounterAttackCondition))]
public class EncounterAttackConditionPatch
{
    private static readonly ILogger Logger = LogManager.GetLogger<EncounterAttackConditionPatch>();

    // CheckEnemyAttackableHonorably can already have disabled Attack before the wound check.
    [HarmonyPrefix]
    private static void Prefix(MenuCallbackArgs args, out bool __state) => __state = args.IsEnabled;

    [HarmonyPostfix]
    private static void Postfix(MenuCallbackArgs args, bool __state)
    {
        if (!__state || !Hero.MainHero.IsWounded) return;
        if (!ModConfigProvider.ModOptions.PlayerWoundedBattleEntry &&
            !MapEvent.PlayerMapEvent.IsFieldBattleArmyLeader(MobileParty.MainParty)) return;

        Logger.Debug("Player is wounded and will be allowed to fight still.");
        AllowWoundedAttack(args);
    }

    // Vanilla returns before writing a tooltip when there is no player map event (the menu after a battle), and coop
    // patches may still show the option, so the tooltip is replaced rather than edited.
    internal static void AllowWoundedAttack(MenuCallbackArgs args)
    {
        args.IsEnabled = true;
        args.Tooltip = new TextObject("{=str_coop_encounter_wounded_can_fight}You are wounded - but you can still fight.");
    }
}
