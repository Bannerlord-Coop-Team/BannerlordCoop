using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.ObjectManager;
using Moq;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace GameInterface.Tests.Services.MapEvents;

public class TroopSelectionRulesTests
{
    private const string Hero = "player-hero";

    private readonly TroopSelectionRules rules = new(Mock.Of<IObjectManager>());
    private readonly Dictionary<string, int> healthy = new() { [Hero] = 1, ["recruit"] = 4, ["archer"] = 2 };

    [Fact]
    public void TryAccept_PutsTheHeroFirstWhetherOrNotItWasPicked()
    {
        Assert.True(rules.TryAccept(healthy, Hero, 5,
            new[] { new TroopSelectionEntry("recruit", 3), new TroopSelectionEntry(Hero, 1) },
            out var accepted, out var escorts));

        Assert.Equal(new[] { new TroopSelectionEntry(Hero, 1), new TroopSelectionEntry("recruit", 3) },
            accepted);
        Assert.Equal(3, escorts);
    }

    // Only the chosen counts stay, the first entries of each troop, in the order they were chosen.
    [Fact]
    public void TrimReserve_KeepsTheFirstChosenEntriesOfEachTroopInChosenOrder()
    {
        var entries = new List<TroopReserveEntry>
        {
            new(1, "recruit", 0), new(2, Hero, 0), new(3, "recruit", 0), new(4, "archer", 1), new(5, "recruit", 0),
        };

        rules.TrimReserve(entries, new[]
        {
            new TroopSelectionEntry(Hero, 1), new TroopSelectionEntry("recruit", 2),
            new TroopSelectionEntry("knight", 1),
        });

        Assert.Equal(new[] { 2, 1, 3 }, entries.Select(entry => entry.Seed));
    }
}
