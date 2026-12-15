using GameInterface.AutoSync;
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
/// Native reveals a hideout when a bandit the main party can see enters it. The server reads every active party
/// as visible, so instead the nearest player party with the bandit in seeing range reveals the hideout and is
/// credited as its spotter. Only runs on the server: <see cref="Bandits.Patches.DisableBanditsCampaignBehavior"/>
/// gates RegisterEvents.
/// </summary>
internal static class BanditHideoutRevealPatch
{
    internal static void AddPatches(IAutoSyncPatchCollector collector)
    {
        collector.AddTranspiler(
            AccessTools.Method(typeof(BanditSpawnCampaignBehavior), nameof(BanditSpawnCampaignBehavior.OnSettlementEntered)),
            AccessTools.Method(typeof(BanditHideoutRevealPatch), nameof(Transpiler)));
    }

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
            throw new InvalidOperationException(
                $"Expected one MobileParty.IsVisible and one MobileParty.MainParty call in OnSettlementEntered, found {visibleReplaced} and {mainPartyReplaced}.");
    }

    private static bool IsSeenByPlayer(MobileParty bandit) => FindSpotter(bandit) != null;

    private static MobileParty FindSpotter(MobileParty bandit) =>
        Campaign.Current.CampaignObjectManager.GetNearestPlayerPartyInSeeingRange(bandit.Position);
}
