using Coop.Api.Messaging;
using GameInterface.Services.MapEvents;
using GameInterface.Services.Players;
using Missions;
using Missions.Battles;
using Missions.Services.Network;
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
        var members = new ArmyMembership(session, Mock.Of<IPlayerManager>());
        using var roster = new ArmyRoster(Mock.Of<IBattleNetwork>(), Mock.Of<IMessageBroker>(), session, members,
            Mock.Of<INetworkAgentRegistry>(), new BattleAgentSpawnBatchCodec(), Mock.Of<IArmyReserves>(),
            Mock.Of<IArmyRecovery>(), Mock.Of<IArmySupply>(), Mock.Of<IMissionContext>(), () => failures++);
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
        Assert.False(roster.IsReady);
        Assert.Equal(1, failures);
    }
}
