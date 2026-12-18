using GameInterface.Services.MapEvents;
using GameInterface.Services.Players;
using Missions.Battles;
using Moq;
using Xunit;

namespace Coop.Tests.Missions.Battles;

public class ArmyMembershipTests
{
    [Fact]
    public void ServerConfirmationUpgradesAReplayedAbsenceButNotAWithdrawal()
    {
        var session = Mock.Of<IBattleSession>(s => s.OwnControllerId == "outside");
        var members = new ArmyMembership(session, Mock.Of<IPlayerManager>());
        var army = new BattleArmy("A", new[] { "A", "B" }, new[] { "party-A", "party-B" });
        members.Enter(new[] { army });

        members.Depart("A", ArmyDeparture.Replayed);
        members.Depart("B", ArmyDeparture.Withdrawn);
        Assert.Empty(members.Survivors(army));
        Assert.False(members.IsDisconnected("A"));

        // Only a confirmed disconnect leaves an army party for the outside host to simulate.
        members.Depart("A", ArmyDeparture.Disconnected);
        members.Depart("B", ArmyDeparture.Disconnected);
        Assert.True(members.IsDisconnected("A"));
        Assert.False(members.IsDisconnected("B"));
    }
}
