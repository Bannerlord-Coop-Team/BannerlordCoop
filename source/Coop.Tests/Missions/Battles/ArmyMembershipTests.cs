using GameInterface.Services.MapEvents;
using Missions.Battles;
using Moq;
using Xunit;

namespace Coop.Tests.Missions.Battles;

public class ArmyMembershipTests
{
    [Fact]
    public void ServerConfirmationUpgradesAReplayedAbsenceButNotAWithdrawal()
    {
        var members = new ArmyMembership(Mock.Of<IBattleSession>(s => s.OwnControllerId == "outside"));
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
