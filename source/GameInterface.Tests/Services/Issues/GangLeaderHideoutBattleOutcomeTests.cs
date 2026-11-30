using GameInterface.Services.Issues.Quests.GangLeaderNeedsToOffloadStolenGoods;
using TaleWorlds.Core;
using Xunit;

namespace GameInterface.Tests.Services.Issues;

public class GangLeaderHideoutBattleOutcomeTests
{
    [Theory]
    // Won at the quest's hideout
    [InlineData(BattleSideEnum.Attacker, BattleSideEnum.Attacker, true, false, (int)GangLeaderHideoutBattleOutcome.GoodsTaken)]
    // Won after already buying the goods
    [InlineData(BattleSideEnum.Attacker, BattleSideEnum.Attacker, true, true, (int)GangLeaderHideoutBattleOutcome.None)]
    // Won at another hideout
    [InlineData(BattleSideEnum.Attacker, BattleSideEnum.Attacker, false, false, (int)GangLeaderHideoutBattleOutcome.None)]
    // Lost
    [InlineData(BattleSideEnum.Attacker, BattleSideEnum.Defender, true, false, (int)GangLeaderHideoutBattleOutcome.Lost)]
    // Retreated, or taken out of the battle by a defeat
    [InlineData(BattleSideEnum.None, BattleSideEnum.Attacker, true, false, (int)GangLeaderHideoutBattleOutcome.Lost)]
    public void ClassifiesTheHideoutBattleLikeVanilla(BattleSideEnum ownerSide, BattleSideEnum winnerSide,
        bool atQuestHideout, bool hasGoods, int expected)
    {
        Assert.Equal((GangLeaderHideoutBattleOutcome)expected,
            GangLeaderHideoutBattleService.Classify(ownerSide, winnerSide, atQuestHideout, hasGoods));
    }
}
