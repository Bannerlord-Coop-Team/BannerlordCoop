using GameInterface.Services.Issues.Quests.NearbyBanditBase;
using GameInterface.Services.Issues.Quests.NearbyBanditBase.Patches;
using Xunit;

namespace GameInterface.Tests.Services.Issues;

public class NearbyBanditBaseMapEventOutcomeTests
{
    [Theory]
    [InlineData(true, false, true, false, true, NearbyBanditBaseMapEventOutcome.RunVanilla)]
    [InlineData(true, false, false, false, false, NearbyBanditBaseMapEventOutcome.RunVanilla)]
    [InlineData(false, false, false, true, true, NearbyBanditBaseMapEventOutcome.None)]
    [InlineData(false, false, true, true, false, NearbyBanditBaseMapEventOutcome.Fail)]
    [InlineData(false, false, true, false, true, NearbyBanditBaseMapEventOutcome.Cancel)]
    [InlineData(false, false, true, false, false, NearbyBanditBaseMapEventOutcome.None)]
    [InlineData(true, true, true, false, true, NearbyBanditBaseMapEventOutcome.Cancel)]
    [InlineData(true, true, true, false, false, NearbyBanditBaseMapEventOutcome.RunVanilla)]
    public void ClassifiesTheHideoutBattleLikeVanilla(bool ownerHasParty, bool ownerRetreated, bool atTargetHideout,
        bool ownerCapturedLosingThisAssault, bool attackerVictory, NearbyBanditBaseMapEventOutcome expected)
    {
        Assert.Equal(expected, NearbyBanditBaseQuestEventPatches.Classify(
            ownerHasParty, ownerRetreated, atTargetHideout, ownerCapturedLosingThisAssault, attackerVictory));
    }
}
