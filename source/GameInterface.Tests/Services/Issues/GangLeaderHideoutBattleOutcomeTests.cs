using GameInterface.Services.Issues.Quests.GangLeaderNeedsToOffloadStolenGoods;
using TaleWorlds.Core;
using Xunit;

namespace GameInterface.Tests.Services.Issues;

public class GangLeaderHideoutBattleOutcomeTests
{
    [Theory]
    // Won at the quest's hideout
    [InlineData(BattleSideEnum.Attacker, BattleSideEnum.Attacker, true, false, GangLeaderHideoutBattleOutcome.GoodsTaken)]
    // Won after already buying the goods
    [InlineData(BattleSideEnum.Attacker, BattleSideEnum.Attacker, true, true, GangLeaderHideoutBattleOutcome.None)]
    // Won at another hideout
    [InlineData(BattleSideEnum.Attacker, BattleSideEnum.Attacker, false, false, GangLeaderHideoutBattleOutcome.None)]
    // Lost
    [InlineData(BattleSideEnum.Attacker, BattleSideEnum.Defender, true, false, GangLeaderHideoutBattleOutcome.Lost)]
    // Lost at another hideout
    [InlineData(BattleSideEnum.Attacker, BattleSideEnum.Defender, false, false, GangLeaderHideoutBattleOutcome.Lost)]
    // Retreated, or taken out of the battle by a defeat
    [InlineData(BattleSideEnum.None, BattleSideEnum.Attacker, true, false, GangLeaderHideoutBattleOutcome.Lost)]
    public void ClassifiesTheHideoutBattleLikeVanilla(BattleSideEnum ownerSide, BattleSideEnum winnerSide,
        bool atQuestHideout, bool hasGoods, GangLeaderHideoutBattleOutcome expected)
    {
        Assert.Equal(expected,
            GangLeaderHideoutBattleService.Classify(ownerSide, winnerSide, atQuestHideout, hasGoods));
    }
}
