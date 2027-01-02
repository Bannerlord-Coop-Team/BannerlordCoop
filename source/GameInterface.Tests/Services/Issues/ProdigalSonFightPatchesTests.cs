using static GameInterface.Services.Issues.Quests.ProdigalSon.Patches.ProdigalSonFightPatches;
using Xunit;

namespace GameInterface.Tests.Services.Issues;

/// <summary>The first house tick can both calm the son and request a fight.</summary>
public class ProdigalSonFightPatchesTests
{
    [Fact]
    public void ARefusedStartCanRetryAfterTheFirstTick()
    {
        Assert.Equal(HouseTick.Wait, Classify(firstTick: true, sonPresent: false, finished: false, fightFree: true));
        Assert.Equal(HouseTick.StartFight, Classify(firstTick: true, sonPresent: true, finished: false, fightFree: true));
        Assert.Equal(HouseTick.Wait, Classify(firstTick: false, sonPresent: false, finished: false, fightFree: false));
        Assert.Equal(HouseTick.StartFight, Classify(firstTick: false, sonPresent: false, finished: false, fightFree: true));
    }

    [Fact]
    public void ReturningAfterAWinCalmsTheSonWithoutStartingAnotherFight()
    {
        Assert.Equal(HouseTick.Wait, Classify(firstTick: true, sonPresent: false, finished: true, fightFree: true));
        Assert.Equal(HouseTick.CalmSon, Classify(firstTick: true, sonPresent: true, finished: true, fightFree: true));
        Assert.Equal(HouseTick.Wait, Classify(firstTick: false, sonPresent: false, finished: true, fightFree: true));
    }
}
