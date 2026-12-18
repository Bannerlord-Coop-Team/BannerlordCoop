using Common.Messaging;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.TroopSupply;
using Missions;
using Missions.Battles;
using Moq;
using System;
using Xunit;

namespace Coop.Tests.Missions.Battles;

/// <summary>Checks the boundary between slow owners and failed local registration.</summary>
public class ArmyRosterTests
{
    [Fact]
    public void RecoveryGetsANewSpawnDeadlineEvenWhenTheInitialBatchFinishedInTheSameFrame()
    {
        var session = Mock.Of<IBattleSession>(s => s.OwnControllerId == "B" && s.IsOwn("B"));
        int failures = 0;
        using var roster = new ArmyRoster(Mock.Of<IBattleNetwork>(), Mock.Of<IMessageBroker>(), session,
            Mock.Of<INetworkAgentRegistry>(), Mock.Of<IBattleAgentSpawnBatchCodec>(), Mock.Of<IArmyReserves>(),
            _ => Array.Empty<CoopTroopSupplier>(), () => failures++);
        roster.Enter(new[] { new BattleArmy("A", new[] { "A", "B" }, new[] { "party" }) });

        var first = Guid.NewGuid();
        roster.WaitForPuppet(first, "A");
        Assert.False(roster.CheckPuppetTimeout(60f)); // A is still loading.
        roster.Depart("A", ArmyRoster.Departure.Disconnected);
        Assert.False(roster.CheckPuppetTimeout(12f));
        roster.RegisterPuppet(first);
        roster.WaitForPuppet(Guid.NewGuid(), "B");
        Assert.False(roster.CheckPuppetTimeout(12f));
        Assert.Equal(0, failures);
        Assert.True(roster.CheckPuppetTimeout(3f));
        Assert.Equal(1, failures);
    }
}
