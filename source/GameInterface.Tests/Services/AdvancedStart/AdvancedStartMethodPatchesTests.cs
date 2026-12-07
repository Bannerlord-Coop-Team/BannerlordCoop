using GameInterface.Services.AdvancedStart.Patches;
using HarmonyLib;
using System.Linq;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using Xunit;

namespace GameInterface.Tests.Services.AdvancedStart;

// The transpiler throws when a start method stops reading the campaign seed, so these fail on a game update that would
// otherwise give every player with the same start the same town, castle or workshop.
public class AdvancedStartMethodPatchesTests
{
    [Theory]
    [InlineData(nameof(CampaignAdvancedStartingPlayerOptionsCampaignBehavior.StartGameAsRuler))]
    [InlineData(nameof(CampaignAdvancedStartingPlayerOptionsCampaignBehavior.StartGameAsVassal))]
    [InlineData(nameof(CampaignAdvancedStartingPlayerOptionsCampaignBehavior.StartGameAsMercenary))]
    [InlineData(nameof(CampaignAdvancedStartingPlayerOptionsCampaignBehavior.StartGameAsTrader))]
    [InlineData(nameof(CampaignAdvancedStartingPlayerOptionsCampaignBehavior.StartGameAsOutlaw))]
    [InlineData(nameof(CampaignAdvancedStartingPlayerOptionsCampaignBehavior.StartGameAsBeggar))]
    public void Transpiler_ReplacesEveryCampaignSeedRead(string methodName)
    {
        var method = AccessTools.Method(typeof(CampaignAdvancedStartingPlayerOptionsCampaignBehavior), methodName);

        var instructions = AdvancedStartMethodPatches.Transpiler(PatchProcessor.GetOriginalInstructions(method)).ToArray();

        var getSeed = AccessTools.PropertyGetter(typeof(CampaignOptions), nameof(CampaignOptions.Seed));
        Assert.DoesNotContain(instructions, instruction => instruction.Calls(getSeed));
        Assert.Contains(instructions, instruction => instruction.operand is MethodInfo { Name: "GetPlayerSeed" });
    }

    // Nothing throws when the swap finds no workshop call, so a game update would let two traders share a workshop.
    [Fact]
    public void Transpiler_TraderStart_GivesItsWorkshopThroughGiveStartWorkshop()
    {
        var method = AccessTools.Method(typeof(CampaignAdvancedStartingPlayerOptionsCampaignBehavior),
            nameof(CampaignAdvancedStartingPlayerOptionsCampaignBehavior.StartGameAsTrader));

        var instructions = AdvancedStartMethodPatches.Transpiler(PatchProcessor.GetOriginalInstructions(method)).ToArray();

        var applyByFree = AccessTools.Method(typeof(ChangeOwnerOfWorkshopAction), nameof(ChangeOwnerOfWorkshopAction.ApplyByFree));
        Assert.DoesNotContain(instructions, instruction => instruction.Calls(applyByFree));
        Assert.Contains(instructions, instruction => instruction.operand is MethodInfo { Name: "GiveStartWorkshop" });
    }
}
