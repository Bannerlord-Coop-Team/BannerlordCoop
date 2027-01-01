using GameInterface.Policies;
using GameInterface.Services.Kingdoms.Extentions;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.Election;

namespace GameInterface.Services.Kingdoms.Patches;

[HarmonyPatch]
internal class KingdomElectionPatches
{
    // Limit only the override at the point of payment. Vanilla still prices every supporter separately.
    [HarmonyPatch(typeof(KingdomElection), nameof(KingdomElection.HandleInfluenceCosts))]
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> HandleInfluenceCostsTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        var overridePrice = AccessTools.Method(typeof(ClanPoliticsModel), nameof(ClanPoliticsModel.GetInfluenceRequiredToOverrideKingdomDecision));
        foreach (var instruction in instructions)
        {
            yield return instruction;
            if (!instruction.Calls(overridePrice)) continue;

            yield return new CodeInstruction(OpCodes.Ldarg_0);
            yield return CodeInstruction.Call(typeof(KingdomElectionPatches), nameof(LimitOverrideCost));
        }
    }

    private static int LimitOverrideCost(int finalCost, KingdomElection election)
    {
        if (election is not CoopKingdomElection { OverrideCostLimit: int limit }) return finalCost;

        int available = Math.Max(0, (int)election._chooser.Influence);
        return Math.Min(finalCost, Math.Min(limit, available));
    }

    [HarmonyPatch(typeof(KingdomElection), nameof(KingdomElection.OnPlayerSupport))]
    [HarmonyPrefix]
    private static bool Prefix(KingdomElection __instance, DecisionOutcome decisionOutcome, Supporter.SupportWeights supportWeight)
    {
        bool isLocalPlayerChooser = __instance._chooser == Clan.PlayerClan;

        if (!isLocalPlayerChooser)
        {
            foreach (DecisionOutcome outcome in __instance._possibleOutcomes)
            {
                outcome.ResetSupport(__instance.PlayerAsSupporter);
            }
            __instance._hasPlayerVoted = true;
            if (decisionOutcome != null)
            {
                __instance.PlayerAsSupporter.SupportWeight = supportWeight;
                decisionOutcome.AddSupport(__instance.PlayerAsSupporter);
            }
        }
        else
        {
            __instance._chosenOutcome = decisionOutcome;
        }

        return false;
    }
    [HarmonyPatch(typeof(KingdomElection), nameof(KingdomElection.ApplySelection))]
    [HarmonyPrefix]
    private static bool Prefix(KingdomElection __instance)
    {
        if (CallOriginalPolicy.IsOriginalAllowed()) return true;
        if (!KingdomDecisionsVMPatches.TryGetVoteManager(out var voteManager)) return true;

        KingdomDecision decision = __instance?._decision;
        if (decision == null) return true;

        // already handled via the normal voting UI pipeline elsewhere;
        // block the native re-apply
        if (voteManager.HasLocalPlayerSubmittedVote(decision)) return false;

        bool published = voteManager.TryPublishFinalVoteForElection(__instance);
        return !published; // fall back to native if we couldn't route it
    }
}
