using Coop.Api.Messaging;
using GameInterface.Services.Entity;
using GameInterface.Services.MapEvents;
using GameInterface.Services.Players;
using GameInterface.Services.MapEvents.TroopSupply;
using Missions;
using Missions.Battles;
using Missions.Messages;
using Moq;
using System;
using System.Collections.Generic;
using Xunit;

namespace Coop.Tests.Missions.Battles;

/// <summary>Checks fielded and reserve identities during initial layout recovery.</summary>
public class ArmyRecoveryTests
{
    [Fact]
    public void MissingGrantWaitsButReplayedSupplyWithDuplicateSeedsEndsDeployment()
    {
        var session = Mock.Of<IBattleSession>(s => s.OwnControllerId == "B" && s.IsOwn("B")
            && s.InstanceId == "battle" && s.HostEpoch == 1);
        using var registry = new NetworkAgentRegistry(Mock.Of<IControllerIdProvider>());
        var reserves = new ArmyReserves(registry, Mock.Of<ICasualtyAttributionMap>());
        int failures = 0;
        var members = new ArmyMembership(session, Mock.Of<IPlayerManager>());
        using var recovery = new ArmyRecovery(Mock.Of<IBattleNetwork>(), Mock.Of<IMessageBroker>(), session,
            members, registry, reserves, Mock.Of<IHostEpochPolicy>(), () => failures++);
        members.Enter(new[] { new BattleArmy("A", new[] { "A", "B" }, new[] { "a", "b" }) });
        members.Depart("A", ArmyDeparture.Disconnected);
        recovery.RecordRecovery(new NetworkArmyRecoveryRoster("battle", "B", null, null, new[] { "B" }));

        var own = new PartyReserve("b", 0, Array.Empty<TroopReserveEntry>());
        recovery.AcceptInitialRequest(new NetworkRequestInitialArmyLayout("battle", 1, new[] { own }));
        Assert.Null(recovery.TryPrepareInitial(Array.Empty<ArmyFormation>));
        Assert.Null(recovery.TryPrepareInitial(() => throw new InvalidOperationException("No new grant")));
        Assert.Equal(0, failures);

        var seed = new TroopReserveEntry(11, "imperial_recruit", 0);
        var regrant = new PartyReserve("a", 0, new[] { seed, seed });
        recovery.AcceptInitialRequest(new NetworkRequestInitialArmyLayout("battle", 1, new[] { own, regrant }));
        Assert.Null(recovery.TryPrepareInitial(Array.Empty<ArmyFormation>));
        Assert.Equal(1, failures);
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
        var (result, remaining) = ArmyRecovery.Reconcile(parties, grants, new[] { ("A", 2), ("B", 1) });

        Assert.Equal(ArmyRosterResult.Valid, result);
        Assert.Equal(1, Assert.Single(remaining[0].Entries).Seed);
        Assert.Equal(2, Assert.Single(remaining[1].Entries).Seed);
        Assert.Equal(ArmyRosterResult.SupplyMismatch,
            ArmyRecovery.Reconcile(parties, grants, new[] { ("A", 2), ("B", 2) }).Result);
    }

    [Fact]
    public void OnlyAReturningLeaderCanFieldAReserveSeedAndOnlyOnce()
    {
        var layout = new NetworkArmyLayout("battle", "A", 1, Array.Empty<ArmyFormation>(),
            reserves: new[] { new ArmyReserveSlots("A", new[] { 7 }, new byte[] { 0 }) });
        var first = (Guid.NewGuid(), "A", 7);
        var second = (Guid.NewGuid(), "A", 7);

        Assert.Equal(ArmyRosterResult.Valid, ArmyRecovery.ValidateCoverage(layout, new[] { first }, leaderPresent: true));
        Assert.Equal(ArmyRosterResult.UnlistedTroop, ArmyRecovery.ValidateCoverage(layout, new[] { first }, leaderPresent: false));
        Assert.Equal(ArmyRosterResult.UnlistedTroop, ArmyRecovery.ValidateCoverage(layout, new[] { first, second }, leaderPresent: true));
    }
}
