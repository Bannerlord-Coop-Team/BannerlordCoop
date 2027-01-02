using GameInterface.Services.Issues.Quests.LandlordNeedsAccessToVillageCommons;
using TaleWorlds.Core;
using Xunit;
using static TaleWorlds.Core.BattleSideEnum;

namespace GameInterface.Tests.Services.Issues;

/// <summary>Checks battle results after a party leaves.</summary>
public class VillageCommonsTests
{
    [Theory]
    // Owner, rival, winner, retreat, success. The last herdsman can die in a winning battle.
    [InlineData(Attacker, Defender, Attacker, false, true)]
    [InlineData(Defender, Attacker, Defender, false, true)]
    [InlineData(Attacker, Attacker, Attacker, false, false)]
    [InlineData(Defender, Attacker, Attacker, false, false)]
    [InlineData(Defender, None, Defender, false, false)]
    [InlineData(Defender, Attacker, Defender, true, false)]
    [InlineData(None, Attacker, Defender, false, false)]
    [InlineData(None, Attacker, None, false, false)]
    public void OwnerMustDefeatTheRivalWithoutRetreating(BattleSideEnum owner, BattleSideEnum rival,
        BattleSideEnum winner, bool retreated, bool won)
    {
        Assert.Equal(won, VillageCommonsWorldEventService.OwnerWon(owner, rival, winner, retreated));
    }
}
