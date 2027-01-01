#if COOP_NAVAL
using GameInterface.Services.AdvancedStart.Patches;
using HarmonyLib;
using NavalDLC.CampaignBehaviors;
using System.Linq;
using System.Reflection;
using TaleWorlds.CampaignSystem.Actions;
using Xunit;

namespace Coop.Tests.Naval;

public class NavalAdvancedStartMethodPatchesTests
{
    // Nothing throws when the swap finds no workshop call, so a War Sails update would let two merchant venturers share a workshop.
    [Fact]
    public void Transpiler_RoutesTheMerchantVenturerWorkshopThroughThePlayerOwnedCheck()
    {
        var method = AccessTools.Method(typeof(NavalAdvancedStartingPlayerOptionsCampaignBehavior),
            nameof(NavalAdvancedStartingPlayerOptionsCampaignBehavior.StartGameAsMerchantVenturer));

        var instructions = AdvancedStartMethodPatches.Transpiler(PatchProcessor.GetOriginalInstructions(method)).ToArray();

        var applyByFree = AccessTools.Method(typeof(ChangeOwnerOfWorkshopAction), nameof(ChangeOwnerOfWorkshopAction.ApplyByFree));
        Assert.DoesNotContain(instructions, instruction => instruction.Calls(applyByFree));
        Assert.Contains(instructions, instruction => instruction.operand is MethodInfo { Name: "GiveStartWorkshop" });
    }
}
#endif
