using GameInterface.Services.MapEvents.TroopSupply;
using Missions.Battles;
using Xunit;

namespace Coop.Tests.Missions.Battles;

/// <summary>Checks how the deployed split projects onto the remaining seeds of each party.</summary>
public class ArmyReservesTests
{
    [Fact]
    public void LatePartyUsesTheNextSlotInTheSameSplitAndUnseenTypesFollowTheirClass()
    {
        var recruit = new TroopReserveEntry(1, "imperial_recruit", 0);
        var veteran = new TroopReserveEntry(2, "imperial_legionary", 0);
        var archers = new TroopReserveEntry(3, "imperial_archer", 1);
        var parties = new[]
        {
            new PartyReserve("A", 0, new[] { recruit }),
            new PartyReserve("B", 0, new[] { recruit, veteran, archers }),
        };
        var deployed = new[] { (3, recruit.CharacterId, 0), (5, recruit.CharacterId, 0), (5, recruit.CharacterId, 0) };

        var split = ArmyReserves.Project(parties, deployed);

        Assert.Equal(new byte[] { 5 }, split[0].Slots);
        Assert.Equal(new byte[] { 3, 5, 1 }, split[1].Slots);
        Assert.Equal(new[] { 1, 2, 3 }, split[1].Seeds);
    }
}
