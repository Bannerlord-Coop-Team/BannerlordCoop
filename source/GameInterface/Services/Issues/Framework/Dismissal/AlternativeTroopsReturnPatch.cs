using Common;
using Common.Messaging;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Dismissal;

/// <summary>The only patch on the troop return. The server notes the return, lets a quest replace vanilla's, then tells the quests.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(IssueManager), nameof(IssueManager.TryToMakeTroopsReturn))]
internal class AlternativeTroopsReturnPatch
{
    [HarmonyPrefix]
    private static bool Prefix(IssueBase issue)
    {
        if (ModInformation.IsClient || !ContainerProvider.TryResolve<IIssueEndingCoordinator>(out var endings)) return true;

        return endings.BeforeTroopReturn(issue);
    }

    [HarmonyPostfix]
    private static void Postfix(IssueBase issue)
    {
        if (ModInformation.IsServer) MessageBroker.Instance.Publish(issue, new AlternativeTroopsReturned(issue));
    }
}
