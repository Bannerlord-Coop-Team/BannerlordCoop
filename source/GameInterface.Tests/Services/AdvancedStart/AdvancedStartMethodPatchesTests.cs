using Common.Util;
using GameInterface.Services.AdvancedStart.Patches;
using HarmonyLib;
using System.Linq;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Workshops;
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

    [Theory]
    // No player owns vanilla's pick, so it stays.
    [InlineData(false, false, 0)]
    // Vanilla's pick is a player's, so the town's free visible workshop is given instead of the hidden one.
    [InlineData(true, false, 2)]
    // Players own every visible workshop.
    [InlineData(true, true, null)]
    public void PickStartWorkshop_NeverTakesAPlayersWorkshop(bool playerOwnsPick, bool playerOwnsSibling, int? expected)
    {
        var player = ObjectHelper.SkipConstructor<Hero>();
        var notable = ObjectHelper.SkipConstructor<Hero>();
        var settlement = ObjectHelper.SkipConstructor<Settlement>();
        settlement.Town = ObjectHelper.SkipConstructor<Town>();
        var workshops = new[]
        {
            CreateWorkshop(settlement, playerOwnsPick ? player : notable),
            CreateWorkshop(settlement, notable, isHidden: true),
            CreateWorkshop(settlement, playerOwnsSibling ? player : notable),
        };
        settlement.Town.Workshops = workshops;

        var picked = AdvancedStartMethodPatches.PickStartWorkshop(workshops[0], owner => owner == player);

        Assert.Same(expected == null ? null : workshops[expected.Value], picked);
    }

    private static Workshop CreateWorkshop(Settlement settlement, Hero owner, bool isHidden = false)
    {
        var type = ObjectHelper.SkipConstructor<WorkshopType>();
        type.IsHidden = isHidden;
        return new Workshop(settlement, "workshop") { _owner = owner, WorkshopType = type };
    }
}
