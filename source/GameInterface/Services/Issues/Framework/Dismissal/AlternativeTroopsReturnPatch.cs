using Common;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Dismissal;

/// <summary>Tracks the server's troop return, supports quest-specific returns and notifies the quests.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(IssueManager), nameof(IssueManager.TryToMakeTroopsReturn))]
internal class AlternativeTroopsReturnPatch
{
    [HarmonyPrefix]
    private static bool Prefix(IssueBase issue, out IIssueEndingCoordinator __state)
    {
        __state = null;
        if (!ModInformation.IsServer || !ContainerProvider.TryResolve<IIssueEndingCoordinator>(out var endings)) return true;

        var decision = endings.BeforeTroopReturn(issue);
        if (decision == TroopReturnDecision.NoDestination) return false;

        // Harmony also runs the postfix when the quest returned the troops and vanilla is skipped.
        __state = endings;
        return decision == TroopReturnDecision.RunVanilla;
    }

    [HarmonyPostfix]
    private static void Postfix(IssueBase issue, IIssueEndingCoordinator __state) =>
        __state?.AfterTroopReturn(issue);
}
