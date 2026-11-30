using GameInterface.Services.MapEvents.Patches;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using Xunit;

namespace GameInterface.Tests.Services.MapEvents;

/// <summary>Checks that the damage rewrite refuses ambiguous or unsafe IL.</summary>
public class SimulatedTroopHitDifficultyPatchTests
{
    [Fact]
    public void Transpiler_TwoCompleteChecks_ReportsTheMatchCount()
    {
        var codes = PartyResolution();
        var generator = CreateLabelGenerator();
        codes.AddRange(EligibilityCheck(generator));
        codes.AddRange(EligibilityCheck(generator));

        var exception = Assert.Throws<InvalidOperationException>(() => SimulatedTroopHitDifficultyPatch.Transpiler(codes));

        Assert.Contains("found 2", exception.Message);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Transpiler_RemovedInstructionCarriesExceptionBoundary_RejectsRewrite(int instructionIndex)
    {
        var codes = PartyResolution();
        var check = EligibilityCheck(CreateLabelGenerator());
        check[instructionIndex].blocks.Add(new ExceptionBlock(ExceptionBlockType.BeginExceptionBlock));
        codes.AddRange(check);

        var exception = Assert.Throws<InvalidOperationException>(() => SimulatedTroopHitDifficultyPatch.Transpiler(codes));

        Assert.Contains("exception block boundaries", exception.Message);
    }

    private static List<CodeInstruction> PartyResolution()
    {
        var resolve = AccessTools.Method(typeof(MapEventSide), nameof(MapEventSide.GetAllocatedTroopParty));
        return new List<CodeInstruction>
        {
            new(OpCodes.Call, resolve),
            new(OpCodes.Stloc_0),
            new(OpCodes.Call, resolve),
            new(OpCodes.Stloc_1)
        };
    }

    private static ILGenerator CreateLabelGenerator() =>
        new DynamicMethod("DifficultyCheck", typeof(void), Type.EmptyTypes).GetILGenerator();

    private static CodeInstruction[] EligibilityCheck(ILGenerator generator)
    {
        var skip = generator.DefineLabel();
        var target = new CodeInstruction(OpCodes.Nop);
        target.labels.Add(skip);
        return new[]
        {
            new CodeInstruction(OpCodes.Ldarg_0),
            new CodeInstruction(OpCodes.Call, AccessTools.PropertyGetter(typeof(MapEvent), nameof(MapEvent.IsPlayerSimulation))),
            new CodeInstruction(OpCodes.Brfalse, skip),
            new CodeInstruction(OpCodes.Ldloc_1),
            new CodeInstruction(OpCodes.Call, AccessTools.PropertyGetter(typeof(PartyBase), nameof(PartyBase.MainParty))),
            new CodeInstruction(OpCodes.Bne_Un, skip),
            target
        };
    }
}
