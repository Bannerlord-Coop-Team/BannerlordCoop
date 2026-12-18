using Common.Messaging;
using GameInterface.Services.Entity;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.TroopSupply;
using Missions;
using Missions.Battles;
using Missions.Messages;
using Moq;
using System;
using Xunit;

namespace Coop.Tests.Missions.Battles;

/// <summary>Checks the boundary between slow owners and failed local registration.</summary>
public class ArmyRosterTests
{
    [Fact]
    public void MissingGrantWaitsButReplayedSupplyWithDuplicateSeedsEndsDeployment()
    {
        var session = Mock.Of<IBattleSession>(s => s.OwnControllerId == "B" && s.IsOwn("B")
            && s.InstanceId == "battle" && s.HostEpoch == 1);
        using var registry = new NetworkAgentRegistry(Mock.Of<IControllerIdProvider>());
        var reserves = new ArmyReserves(registry, Mock.Of<ICasualtyAttributionMap>());
        int failures = 0;
        var members = new ArmyMembership(session);
        var recovery = new ArmyRecovery(Mock.Of<IBattleNetwork>(), session, members, reserves, Mock.Of<IHostEpochPolicy>(),
            _ => Array.Empty<CoopTroopSupplier>(), () => failures++);
        members.Enter(new[] { new BattleArmy("A", new[] { "A", "B" }, new[] { "a", "b" }) });
        members.Depart("A", ArmyDeparture.Disconnected);
        recovery.RecordRecovery(new NetworkArmyRecoveryRoster("battle", "B", null, null, new[] { "B" }));

        var own = new PartyReserve("b", 0, Array.Empty<TroopReserveEntry>());
        recovery.RequestInitial(new NetworkRequestInitialArmyLayout("battle", "B", 1, new[] { own }));
        Assert.Null(recovery.TryPrepareInitial(Array.Empty<ArmyFormation>));
        Assert.Null(recovery.TryPrepareInitial(() => throw new InvalidOperationException("No new grant")));
        Assert.Equal(0, failures);

        var seed = new TroopReserveEntry(11, "imperial_recruit", 0);
        var regrant = new PartyReserve("a", 0, new[] { seed, seed });
        recovery.RequestInitial(new NetworkRequestInitialArmyLayout("battle", "B", 1, new[] { own, regrant }));
        Assert.Null(recovery.TryPrepareInitial(Array.Empty<ArmyFormation>));
        Assert.Equal(1, failures);
    }

    [Fact]
    public void RecoveryGetsANewSpawnDeadlineEvenWhenTheInitialBatchFinishedInTheSameFrame()
    {
        var session = Mock.Of<IBattleSession>(s => s.OwnControllerId == "B" && s.IsOwn("B"));
        int failures = 0;
        using var roster = new ArmyRoster(Mock.Of<IBattleNetwork>(), Mock.Of<IMessageBroker>(), session, new ArmyMembership(session),
            Mock.Of<INetworkAgentRegistry>(), new BattleAgentSpawnBatchCodec(), Mock.Of<IArmyReserves>(),
            Mock.Of<IArmyRecovery>(), () => failures++);
        roster.Enter(new[] { new BattleArmy("A", new[] { "A", "B" }, new[] { "party" }) });

        var first = Guid.NewGuid();
        roster.WaitForPuppet(first, "A");
        Assert.False(roster.CheckPuppetTimeout(60f)); // A is still loading.
        roster.Depart("A", ArmyDeparture.Disconnected);
        Assert.False(roster.CheckPuppetTimeout(12f));
        roster.RegisterPuppet(first);
        roster.WaitForPuppet(Guid.NewGuid(), "B");
        Assert.False(roster.CheckPuppetTimeout(12f));
        Assert.Equal(0, failures);
        Assert.True(roster.CheckPuppetTimeout(3f));
        Assert.Equal(1, failures);
    }
}
