using Common;
using Common.Messaging;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Roster;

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
        if (!ModInformation.IsServer) return;
        if (ContainerProvider.TryResolve<IIssueEndingClaimRegistry>(out var claims))
            claims.NoteTroopReturnHandled(issue);
        MessageBroker.Instance.Publish(issue, new AlternativeTroopsReturned(issue));
    }
}

/// <summary>Marks the transfer after vanilla activates the companions and before it can add any troops.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(IssueManager), nameof(IssueManager.MakeAlternativeTroopsReturn))]
internal static class AlternativeTroopTransferPatch
{
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var add = AccessTools.Method(typeof(TroopRoster), nameof(TroopRoster.Add), new[] { typeof(TroopRoster) });
        var code = instructions.ToList();
        var transfers = code.Where(instruction => instruction.Calls(add)).ToArray();
        if (transfers.Length != 1)
            throw new InvalidOperationException($"Expected one alternative troop roster transfer, found {transfers.Length}.");

        transfers[0].opcode = OpCodes.Call;
        transfers[0].operand = AccessTools.Method(typeof(AlternativeTroopTransferPatch), nameof(Transfer));
        return code;
    }

    private static void Transfer(TroopRoster destination, TroopRoster troops)
    {
        if (ModInformation.IsServer && ContainerProvider.TryResolve<IIssueEndingClaimRegistry>(out var claims))
            claims.NoteTroopTransferStarted(troops);
        destination.Add(troops);
    }
}
