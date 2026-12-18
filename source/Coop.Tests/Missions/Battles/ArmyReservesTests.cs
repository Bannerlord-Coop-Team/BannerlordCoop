using GameInterface.Services.MapEvents.TroopSupply;
using Missions.Battles;
using Missions.Messages;
using System;
using System.Collections.Generic;
using Xunit;

namespace Coop.Tests.Missions.Battles;

/// <summary>Checks that each party retains its own seeds across split waves and reentry.</summary>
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

    [Fact]
    public void RegrantUsesActualAdoptedSeedsWhileSurvivingSupplierMustMatchItsPrefix()
    {
        var entries = new[] { new TroopReserveEntry(1, "imperial_recruit", 0), new TroopReserveEntry(2, "imperial_recruit", 0) };
        var grants = new Dictionary<string, PartyReserve>
        {
            ["A"] = new PartyReserve("A", 2, entries),
            ["B"] = new PartyReserve("B", 1, entries, isReceiverPlayerParty: true),
        };
        var parties = new[] { "A", "B" };
        var remaining = new List<PartyReserve>();

        var result = ArmyReserves.Reconcile(parties, grants, new[] { ("A", 2), ("B", 1) }, remaining);

        Assert.Equal(ArmyRosterResult.Valid, result);
        Assert.Equal(1, Assert.Single(remaining[0].Entries).Seed);
        Assert.Equal(2, Assert.Single(remaining[1].Entries).Seed);
        Assert.Equal(ArmyRosterResult.SupplyMismatch,
            ArmyReserves.Reconcile(parties, grants, new[] { ("A", 2), ("B", 2) }, new()));
    }

    [Fact]
    public void OnlyAReturningLeaderCanFieldAReserveSeedAndOnlyOnce()
    {
        var layout = new NetworkArmyLayout("battle", "A", 1, Array.Empty<ArmyFormation>(),
            reserves: new[] { new ArmyReserveSlots("A", new[] { 7 }, new byte[] { 0 }) });
        var first = (Guid.NewGuid(), "A", 7);
        var second = (Guid.NewGuid(), "A", 7);

        Assert.Equal(ArmyRosterResult.Valid, ArmyReserves.ValidateCoverage(layout, new[] { first }, leaderPresent: true));
        Assert.Equal(ArmyRosterResult.UnlistedTroop, ArmyReserves.ValidateCoverage(layout, new[] { first }, leaderPresent: false));
        Assert.Equal(ArmyRosterResult.UnlistedTroop, ArmyReserves.ValidateCoverage(layout, new[] { first, second }, leaderPresent: true));
    }
}
