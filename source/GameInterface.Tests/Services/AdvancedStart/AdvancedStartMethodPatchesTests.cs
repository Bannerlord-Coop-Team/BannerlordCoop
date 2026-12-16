using GameInterface.Services.AdvancedStart.Patches;
using HarmonyLib;
using System.Linq;
using System.Reflection;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using Xunit;

namespace GameInterface.Tests.Services.AdvancedStart;

public class AdvancedStartMethodPatchesTests
{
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
