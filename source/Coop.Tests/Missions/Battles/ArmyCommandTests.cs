using Missions.Battles;
using Xunit;

namespace Coop.Tests.Missions.Battles;

/// <summary>Checks formation command and transfer allocation without a native team.</summary>
public class ArmyCommandTests
{
    [Fact]
    public void EmptySlotKeepsItsCommanderButOnlyTheHostOrdersOccupiedOrphans()
    {
        Assert.Equal(ArmyOrderOwner.Captain, ArmyCommand.OrderOwner("B", hasPlayerCaptain: true, localHost: false, occupied: false));
        Assert.Equal(ArmyOrderOwner.Leader, ArmyCommand.OrderOwner("A", hasPlayerCaptain: false, localHost: true, occupied: true));

        // Losing the captain leaves the slot to AI without giving the leader another command.
        Assert.Equal(ArmyOrderOwner.AI, ArmyCommand.OrderOwner(null, hasPlayerCaptain: true, localHost: true, occupied: true));
        Assert.Equal(ArmyOrderOwner.None, ArmyCommand.OrderOwner(null, hasPlayerCaptain: true, localHost: false, occupied: true));
        Assert.Equal(ArmyOrderOwner.None, ArmyCommand.OrderOwner(null, hasPlayerCaptain: true, localHost: true, occupied: false));
    }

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
