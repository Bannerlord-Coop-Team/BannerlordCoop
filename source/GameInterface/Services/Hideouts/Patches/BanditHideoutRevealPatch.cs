using GameInterface.Extentions;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.Hideouts.Patches;

/// <summary>
/// Native reveals a hideout when a bandit the main party can see enters it. The server reads every active
/// party as visible, so a player party must be within seeing range of the bandit instead, and it is the spotter.
/// Only runs on the server: <see cref="Bandits.Patches.DisableBanditsCampaignBehavior"/> gates RegisterEvents.
/// </summary>
[HarmonyPatch(typeof(BanditSpawnCampaignBehavior), nameof(BanditSpawnCampaignBehavior.OnSettlementEntered))]
internal static class BanditHideoutRevealPatch
{
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var isVisible = AccessTools.PropertyGetter(typeof(MobileParty), nameof(MobileParty.IsVisible));
        var isSeenByPlayer = AccessTools.Method(typeof(BanditHideoutRevealPatch), nameof(IsSeenByPlayer));
        var mainParty = AccessTools.PropertyGetter(typeof(MobileParty), nameof(MobileParty.MainParty));
        var findSpotter = AccessTools.Method(typeof(BanditHideoutRevealPatch), nameof(FindSpotter));

        var visibleReplaced = 0;
        var mainPartyReplaced = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(isVisible))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = isSeenByPlayer;
                visibleReplaced++;
            }
            else if (instruction.Calls(mainParty))
            {
                // Arg 1 is the bandit that entered.
                yield return new CodeInstruction(OpCodes.Ldarg_1).MoveLabelsFrom(instruction);
                instruction.operand = findSpotter;
                mainPartyReplaced++;
            }
            yield return instruction;
        }
        if (visibleReplaced != 1 || mainPartyReplaced != 1)
            throw new InvalidOperationException("BanditSpawnCampaignBehavior.OnSettlementEntered no longer reveals hideouts as expected");
    }

    private static bool IsSeenByPlayer(MobileParty bandit) => FindSpotter(bandit) != null;

    /// <summary>Returns the nearest active player party that has <paramref name="bandit"/> in seeing range, or null.</summary>
    internal static MobileParty FindSpotter(MobileParty bandit)
    {
        MobileParty spotter = null;
        var closest = float.MaxValue;
        foreach (var party in Campaign.Current.CampaignObjectManager.GetPlayerMobileParties())
        {
            if (!party.IsActive) continue;

            var distanceSquared = party.Position.DistanceSquared(bandit.Position);
            var range = party.SeeingRange;
            if (distanceSquared > range * range) continue;
            // Credit the nearest player in range as the spotter.
            if (distanceSquared >= closest) continue;

            closest = distanceSquared;
            spotter = party;
        }
        return spotter;
    }
}
