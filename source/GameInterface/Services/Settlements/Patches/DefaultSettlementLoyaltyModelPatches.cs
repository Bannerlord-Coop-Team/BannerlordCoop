using GameInterface.Services.Issues.Framework;
using GameInterface.Services.MobileParties.Extensions;
using HarmonyLib;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.Settlements.Patches;

[HarmonyPatch(typeof(DefaultSettlementLoyaltyModel))]
internal class DefaultSettlementLoyaltyModelPatches
{
    /// <summary>
    /// Replaces the IsMainParty party guard with IsPlayerParty to work with player parties.
    /// Without this, non-leader members of a player's party with the parade perk do not give a settlement the loyalty bonus.
    /// </summary>
    [HarmonyPatch(nameof(DefaultSettlementLoyaltyModel.GetSettlementLoyaltyChangeDueToGovernorPerks))]
    [HarmonyTranspiler]
    internal static IEnumerable<CodeInstruction> GovernorPerksTranspiler(IEnumerable<CodeInstruction> instructions) =>
        IssueTranspilerHelper.ReplaceSingleCall(instructions,
            AccessTools.PropertyGetter(typeof(MobileParty), nameof(MobileParty.IsMainParty)),
            AccessTools.Method(typeof(MobilePartyExtensions), nameof(MobilePartyExtensions.IsPlayerParty)));
}
