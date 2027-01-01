using Common;
using GameInterface.Configuration;
using GameInterface.Services.Clans.Extensions;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.MapEvents.Patches;
using GameInterface.Services.Players;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Election;
using TaleWorlds.CampaignSystem.GameComponents;

namespace GameInterface.Services.Clans.Patches;

[HarmonyPatch(typeof(DefaultClanPoliticsModel))]
internal class DefaultClanPoliticsModelPatches
{
    // Vanilla checks PlayerClan for both the ruler's support prices and the AI discount.
    [HarmonyPatch(nameof(DefaultClanPoliticsModel.GetInfluenceRequiredToOverrideKingdomDecision))]
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> OverridePriceTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        var playerClan = AccessTools.PropertyGetter(typeof(Clan), nameof(Clan.PlayerClan));
        var playerRuler = AccessTools.Method(typeof(DefaultClanPoliticsModelPatches), nameof(GetPlayerRuler));
        int replacements = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(playerClan))
            {
                yield return new CodeInstruction(OpCodes.Ldarg_3).MoveLabelsFrom(instruction);
                instruction.operand = playerRuler;
                replacements++;
            }
            yield return instruction;
        }

        if (replacements != 5)
            throw new InvalidOperationException($"Expected five Clan.PlayerClan reads in GetInfluenceRequiredToOverrideKingdomDecision, found {replacements}.");
    }

    private static Clan GetPlayerRuler(KingdomDecision decision)
    {
        Clan ruler = decision.Kingdom.RulingClan;
        // For AI rulers, keep vanilla's comparison against the local player clan.
        return ruler.IsPlayerClan() ? ruler : Clan.PlayerClan;
    }

    [HarmonyPatch(nameof(DefaultClanPoliticsModel.CanHeroBeGovernor))]
    [HarmonyPrefix]
    public static bool CanHeroBeGovernorPrefix(Hero hero, ref bool __result)
    {
        if (!hero.IsPlayerHero()) return true;

        __result = hero.Clan != null && hero.Clan.Leader != hero && hero.IsActive &&
            !hero.IsChild && hero.CanBeGovernorOrHavePartyRole();
        return false;
    }

    [HarmonyPatch(nameof(DefaultClanPoliticsModel.CalculateInfluenceChangeInternal))]
    [HarmonyPrefix]
    public static bool CalculateInfluenceChangeInternalPrefix(Clan clan, ref ExplainedNumber influenceChange)
    {
        // Calculate influence change for AI led clans normally
        if (clan.Leader == null || !clan.Leader.IsPlayerHero()) return true;

        if (!ContainerProvider.TryResolve<IPlayerManager>(out var playerManager)) return true;

        // Don't calculate influence change for disconnected players based on config
        if (ModInformation.IsServer
            && !ModConfigProvider.ModOptions.GoldFoodInfluenceChangeForDisconnectedPlayers
            && playerManager.IsOwnerOfHeroDisconnected(clan.Leader)) return false;

        // Don't calculate influence change when clan leader is in a settlement based on config
        if (clan.Leader.CurrentSettlement != null
            && !ModConfigProvider.ModOptions.GoldFoodInfluenceChangeInSettlements) return false;

        var clanLeaderMapEvent = clan.Leader.PartyBelongedTo?.MapEvent;

        // Clan leader not in a map event, calculate influence change normally
        if (clanLeaderMapEvent == null) return true;

        // Influence change is disabled in battles, skip this calculation
        if (ModConfigProvider.ModOptions.GoldFoodInfluenceChangeInBattles == GoldFoodChangeMode.Disabled) return false;

        // Use gold fold consumption window to determine if the influence change should be calculated based on config.
        // This way players only have an influence change at most once during a map event when set to OneDayMax.
        if (ModConfigProvider.ModOptions.GoldFoodInfluenceChangeInBattles == GoldFoodChangeMode.OneDayMax
            && !InteractionPatches.IsWithinGoldFoodConsumptionWindow(clanLeaderMapEvent)) return false;

        return true;
    }
}
