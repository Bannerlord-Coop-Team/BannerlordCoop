using GameInterface.Services.MapEvents.TroopSupply;
using Missions.Battles;
using Missions.Messages;
using System;
using System.Linq;
using TaleWorlds.Core;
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

        var split = ArmyReserves.Project(parties, deployed, Array.Empty<ArmyFormation>());

        Assert.Equal(new byte[] { 5 }, split[0].Slots);
        Assert.Equal(new byte[] { 3, 5, 1 }, split[1].Slots);
        Assert.Equal(new[] { 1, 2, 3 }, split[1].Seeds);
    }

    [Fact]
    public void ClassWithNobodyDeployedGoesToTheLeadersSlotsForThatClass()
    {
        var archer = new TroopReserveEntry(1, "imperial_archer", (int)FormationClass.Ranged);
        var formations = new[]
        {
            new ArmyFormation((int)FormationClass.Ranged, Array.Empty<Guid>(), DeploymentFormationClass.Infantry, 0),
            new ArmyFormation(4, new Guid[3], DeploymentFormationClass.Ranged, 0),
            new ArmyFormation(6, new Guid[1], DeploymentFormationClass.InfantryAndRanged, 0),
        };

        var split = ArmyReserves.Project(new[] { new PartyReserve("A", 0, Enumerable.Repeat(archer, 4).ToArray()) },
            Array.Empty<(int, string, int)>(), formations);

        Assert.Equal(3, split[0].Slots.Count(slot => slot == 4));
        Assert.Equal(1, split[0].Slots.Count(slot => slot == 6));
    }
}
