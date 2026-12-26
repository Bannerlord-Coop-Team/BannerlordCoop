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
    [HarmonyPatch(nameof(DefaultSettlementLoyaltyModel.GetSettlementLoyaltyChangeDueToGovernorPerks))]
    [HarmonyTranspiler]
    internal static IEnumerable<CodeInstruction> GovernorPerksTranspiler(IEnumerable<CodeInstruction> instructions) =>
        IssueTranspilerHelper.ReplaceSingleCall(instructions,
            AccessTools.PropertyGetter(typeof(MobileParty), nameof(MobileParty.IsMainParty)),
            AccessTools.Method(typeof(MobilePartyExtensions), nameof(MobilePartyExtensions.IsPlayerParty)));
}
