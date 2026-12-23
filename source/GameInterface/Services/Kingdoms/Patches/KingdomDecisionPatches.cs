using GameInterface.Services.Clans.Extensions;
using HarmonyLib;
using Common;
using SandBox.View.Map;
using System.Linq;
using TaleWorlds.CampaignSystem.Election;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.ScreenSystem;

namespace GameInterface.Services.Kingdoms.Patches;

[HarmonyPatch(typeof(KingdomDecision))]
internal class KingdomDecisionPatches
{
    [HarmonyPatch(nameof(KingdomDecision.NeedsPlayerResolution), MethodType.Getter)]
    [HarmonyPrefix]
    private static bool NeedsPlayerResolutionPrefix(KingdomDecision __instance, ref bool __result)
    {
        if (ModInformation.IsServer) return true;

        // Only the map auto-opens the screen; elsewhere a ballot reads this getter to decide whether to show Cancel.
        if (Mission.Current != null || (ScreenManager.TopScreen is MapScreen && InformationManager.IsAnyInquiryActive()))
        {
            __result = false;
            return false;
        }

        if (!KingdomDecisionsVMPatches.TryGetVoteManager(out var voteManager)) return true;
        if (!voteManager.IsSubmittedDecision(__instance) && !voteManager.ShouldSuppressLocalDecision(__instance)) return true;

        // MapScreen otherwise reopens a resolved or submitted vote before its ordered removal.
        __result = false;
        return false;
    }

    [HarmonyPatch(nameof(KingdomDecision.ShouldBeCancelled))]
    [HarmonyPrefix]
    private static bool ShouldBeCancelledPrefix(KingdomDecision __instance, ref bool __result)
    {
        if (__instance.Kingdom.IsEliminated)
        {
            __result = true;
            return false;
        }
        if (__instance.ProposerClan.Kingdom != __instance.Kingdom)
        {
            __result = true;
            return false;
        }
        if (!__instance.IsAllowed())
        {
            __result = true;
            return false;
        }
        if (__instance.ShouldBeCancelledInternal())
        {
            __result = true;
            return false;
        }
        if (__instance.ProposerClan.IsPlayerClan())
        {
            __result = false;
            return false;
        }
        MBList<DecisionOutcome> mblist = __instance.NarrowDownCandidates(__instance.DetermineInitialCandidates().ToMBList<DecisionOutcome>(), 3);
        DecisionOutcome queriedDecisionOutcome = __instance.GetQueriedDecisionOutcome(mblist);
        __instance.DetermineSponsors(mblist);
        Supporter.SupportWeights supportWeights;
        DecisionOutcome decisionOutcome = __instance.DetermineSupportOption(new Supporter(__instance.ProposerClan), mblist, out supportWeights, true);
        bool flag = __instance.ProposerClan.Influence < (float)__instance.GetInfluenceCostOfSupport(__instance.ProposerClan, Supporter.SupportWeights.SlightlyFavor) * 1.5f;
        bool flag2 = mblist.Any((DecisionOutcome t) => t.SponsorClan != null && t.SponsorClan.IsEliminated);
        bool flag3 = supportWeights == Supporter.SupportWeights.StayNeutral || decisionOutcome == null;
        bool flag4 = decisionOutcome != queriedDecisionOutcome || (decisionOutcome == queriedDecisionOutcome && flag3);
        __result =  flag2 || (mblist.Any((DecisionOutcome t) => t.SponsorClan == __instance.ProposerClan) && !flag && ((!__instance.CanProposerClanChangeOpinion() && flag4) || (__instance.CanProposerClanChangeOpinion() && flag3)));
        return false;
    }
}
