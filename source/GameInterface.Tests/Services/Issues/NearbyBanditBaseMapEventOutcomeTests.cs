using GameInterface.Services.Issues.Quests.NearbyBanditBase;
using GameInterface.Services.Issues.Quests.NearbyBanditBase.Patches;
using Xunit;

namespace GameInterface.Tests.Services.Issues;

public class NearbyBanditBaseMapEventOutcomeTests
{
    [Theory]
    [InlineData(true, true, false, true, NearbyBanditBaseMapEventOutcome.RunVanilla)]
    [InlineData(true, false, false, false, NearbyBanditBaseMapEventOutcome.RunVanilla)]
    [InlineData(false, false, true, true, NearbyBanditBaseMapEventOutcome.None)]
    [InlineData(false, true, true, false, NearbyBanditBaseMapEventOutcome.Fail)]
    [InlineData(false, true, false, true, NearbyBanditBaseMapEventOutcome.Cancel)]
    [InlineData(false, true, false, false, NearbyBanditBaseMapEventOutcome.None)]
    public void ClassifiesTheHideoutBattleLikeVanilla(bool ownerHasParty, bool atTargetHideout,
        bool ownerCapturedLosingThisAssault, bool attackerVictory, NearbyBanditBaseMapEventOutcome expected)
    {
        Assert.Equal(expected, NearbyBanditBaseQuestEventPatches.Classify(
            ownerHasParty, atTargetHideout, ownerCapturedLosingThisAssault, attackerVictory));
    }
}
