using Common;
using GameInterface.Extentions;
using HarmonyLib;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.Hideouts.Patches;

/// <summary>
/// Native reveals a hideout when a bandit the main party can see enters it. The server reads every active
/// party as visible, so a player party must be within seeing range of the bandit instead, and it is the spotter.
/// </summary>
[HarmonyPatch(typeof(BanditSpawnCampaignBehavior), nameof(BanditSpawnCampaignBehavior.OnSettlementEntered))]
internal static class BanditHideoutRevealPatch
{
    [ThreadStatic] private static MobileParty spotter;

    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var isVisible = AccessTools.PropertyGetter(typeof(MobileParty), nameof(MobileParty.IsVisible));
        var mainParty = AccessTools.PropertyGetter(typeof(MobileParty), nameof(MobileParty.MainParty));
        var visibleReplaced = 0;
        var mainPartyReplaced = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(isVisible))
            {
                instruction.opcode = System.Reflection.Emit.OpCodes.Call;
                instruction.operand = AccessTools.Method(typeof(BanditHideoutRevealPatch), nameof(IsSeenByPlayer));
                visibleReplaced++;
            }
            else if (instruction.Calls(mainParty))
            {
                instruction.operand = AccessTools.Method(typeof(BanditHideoutRevealPatch), nameof(TakeSpotter));
                mainPartyReplaced++;
            }
            yield return instruction;
        }
        if (visibleReplaced != 1 || mainPartyReplaced != 1)
            throw new InvalidOperationException("BanditSpawnCampaignBehavior.OnSettlementEntered no longer reveals hideouts as expected");
    }

    internal static bool IsSeenByPlayer(MobileParty bandit)
    {
        if (!ModInformation.IsServer)
        {
            spotter = bandit.IsVisible ? MobileParty.MainParty : null;
            return spotter != null;
        }

        spotter = null;
        var closest = float.MaxValue;
        foreach (var party in Campaign.Current.CampaignObjectManager.GetPlayerMobileParties())
        {
            if (!party.IsActive) continue;
            var distanceSquared = party.Position.DistanceSquared(bandit.Position);
            var range = party.SeeingRange;
            if (distanceSquared <= range * range && distanceSquared < closest)
            {
                closest = distanceSquared;
                spotter = party;
            }
        }
        return spotter != null;
    }

    private static MobileParty TakeSpotter()
    {
        var result = spotter ?? MobileParty.MainParty;
        spotter = null;
        return result;
    }
}
