using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem.Settlements;
using Issue = SandBox.Issues.NotableWantsDaughterFoundIssueBehavior.NotableWantsDaughterFoundIssue;
using Quest = SandBox.Issues.NotableWantsDaughterFoundIssueBehavior.NotableWantsDaughterFoundIssueQuest;

namespace GameInterface.Services.Issues.Quests.NotableWantsDaughterFound.Patches;

/// <summary>Both failure paths lower prosperity. Route the inlinable setter through a synced field write.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class NotableWantsDaughterFoundProsperityPatches
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnFailed));
        yield return AccessTools.Method(typeof(Issue), nameof(Issue.AlternativeSolutionEndWithFailureConsequence));
    }

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var prosperity = AccessTools.PropertySetter(typeof(Town), nameof(Town.Prosperity));
        var security = AccessTools.PropertySetter(typeof(Town), nameof(Town.Security));
        var prosperityWrites = 0;
        var securityWrites = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(prosperity))
            {
                prosperityWrites++;
                yield return CodeInstruction.Call(typeof(NotableWantsDaughterFoundProsperityPatches), nameof(SetProsperity)).MoveLabelsFrom(instruction);
            }
            else if (instruction.Calls(security))
            {
                securityWrites++;
                yield return CodeInstruction.Call(typeof(NotableWantsDaughterFoundProsperityPatches), nameof(SetSecurity)).MoveLabelsFrom(instruction);
            }
            else yield return instruction;
        }

        if (prosperityWrites != 1 || securityWrites != 1)
            throw new InvalidOperationException($"Expected one prosperity and one security write, found {prosperityWrites}, {securityWrites}");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void SetProsperity(Town town, float value) => town._prosperity = Math.Max(0f, value);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void SetSecurity(Town town, float value) => town.Security = value;
}
