using GameInterface.Services.MapEvents.TroopSupply;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace GameInterface.Tests.Services.MapEvents;

/// <summary>Selection of missing troops from the server's ordered reserve.</summary>
public class CoopTroopSupplierTests
{
    [Fact]
    public void SelectRecoverable_PrefersWaitingTroopsAndCountsNativeSpawnsTowardTheLimit()
    {
        var entries = Enumerable.Range(1, 5).Select(seed => new TroopReserveEntry(seed, "recruit", 0)).ToArray();
        var needed = new Dictionary<string, int> { ["recruit"] = 3 };

        var selected = CoopTroopSupplier.SelectRecoverable(entries, supplied: 3, needed, _ => false,
            activeRosterSeeds: new HashSet<int> { 1, 2, 3 }, nativeSeeds: new HashSet<int> { 3 });

        Assert.Equal(new[] { 4, 5 }, entries.Where((_, index) => selected[index]).Select(entry => entry.Seed));
    }
}
