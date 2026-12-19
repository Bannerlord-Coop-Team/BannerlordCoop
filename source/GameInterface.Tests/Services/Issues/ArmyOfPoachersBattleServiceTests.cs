using GameInterface.Services.Issues.Quests.ArmyOfPoachers;
using Xunit;

namespace GameInterface.Tests.Services.Issues;

public class ArmyOfPoachersBattleServiceTests
{
    [Theory]
    [InlineData(true, true, true, true, (int)ArmyOfPoachersBattleEnd.Won)]
    [InlineData(true, false, true, false, (int)ArmyOfPoachersBattleEnd.Lost)]
    [InlineData(false, false, true, true, (int)ArmyOfPoachersBattleEnd.Lost)]
    [InlineData(false, false, true, false, (int)ArmyOfPoachersBattleEnd.Lost)]
    [InlineData(false, false, false, true, (int)ArmyOfPoachersBattleEnd.Cancelled)]
    [InlineData(false, false, false, false, (int)ArmyOfPoachersBattleEnd.Ignored)]
    public void ClassifiesTheBattleOutcome(bool ownerInvolved, bool ownerWon, bool readyToBeFinalized,
        bool poachersLost, int expected)
    {
        Assert.Equal((ArmyOfPoachersBattleEnd)expected,
            ArmyOfPoachersBattleService.ClassifyBattleEnd(ownerInvolved, ownerWon, readyToBeFinalized, poachersLost));
    }
}
