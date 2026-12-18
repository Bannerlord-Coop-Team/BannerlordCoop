using Missions.Battles;
using Xunit;

namespace Coop.Tests.Missions.Battles;

/// <summary>Checks the host's allocation across uneven and empty transfer sources.</summary>
public class ArmyCommandTests
{
    [Theory]
    [InlineData(new[] { 6, 2, 4 }, 6, new[] { 3, 1, 2 })]
    [InlineData(new[] { 3, 0, 3, 0 }, 5, new[] { 2, 0, 3, 0 })]
    [InlineData(new[] { 2, 1, 3 }, 9, new[] { 2, 1, 3 })]
    public void TransferClampsToAvailableTroopsAndSplitsProportionallyWithRemainderInLastNonemptySource(
        int[] available, int requested, int[] expected)
    {
        Assert.Equal(expected, ArmyCommand.AllocateTransfer(available, requested));
    }
}
