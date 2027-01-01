using GameInterface.Services.Issues.Quests.CapturedByBountyHunters;
using Xunit;
using BattleEnd = GameInterface.Services.Issues.Quests.CapturedByBountyHunters.CapturedByBountyHuntersBattleEnd;

namespace GameInterface.Tests.Services.Issues;

/// <summary>Checks which battle results take precedence over the hideout's remaining occupants.</summary>
public class CapturedByBountyHuntersBattleServiceTests
{
    [Theory]
    [InlineData(true, false, false, false, false, (int)BattleEnd.OwnerLost)]
    [InlineData(false, true, false, true, false, (int)BattleEnd.ClearedByOthers)]
    [InlineData(false, true, false, false, false, (int)BattleEnd.ClearedByOthers)]
    [InlineData(false, true, true, true, false, (int)BattleEnd.RunVanilla)]
    [InlineData(false, false, true, true, false, (int)BattleEnd.RunVanilla)]
    [InlineData(false, false, false, true, true, (int)BattleEnd.RunVanilla)]
    [InlineData(false, false, false, false, true, (int)BattleEnd.ClearedByOthers)]
    [InlineData(false, false, false, false, false, (int)BattleEnd.Ignored)]
    public void ClassifiesTheBattleEnd(bool ownerCapturedLosing, bool raidersWonAtTarget, bool ownerStillFighting,
        bool ownerHasParty, bool hideoutEmpty, int expected)
    {
        Assert.Equal((BattleEnd)expected, CapturedByBountyHuntersBattleService.ClassifyBattleEnd(
            ownerCapturedLosing, raidersWonAtTarget, ownerStillFighting, ownerHasParty, hideoutEmpty));
    }
}
