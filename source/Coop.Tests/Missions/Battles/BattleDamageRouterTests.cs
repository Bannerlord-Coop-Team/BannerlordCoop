using Missions.Battles;
using Xunit;
using static Missions.Battles.BattleDamageRouter.DamageRoute;

namespace Coop.Tests.Missions.Battles;

/// <summary>Checks where an in-flight blow can be delivered during a transfer.</summary>
public class BattleDamageRouterTests
{
    [Fact]
    public void BlowWaitsForItsHandoffAndCanOnlyFollowANewerOwner()
    {
        const long handoff = 12;
        Assert.Equal(Defer, BattleDamageRouter.DecideRoute(handoff - 1, true, handoff));
        Assert.Equal(Defer, BattleDamageRouter.DecideRoute(handoff - 1, false, handoff));
        Assert.Equal(Apply, BattleDamageRouter.DecideRoute(handoff, true, handoff));
        Assert.Equal(Drop, BattleDamageRouter.DecideRoute(handoff, false, handoff));
        Assert.Equal(Forward, BattleDamageRouter.DecideRoute(handoff + 1, false, handoff));
        Assert.Equal(Drop, BattleDamageRouter.DecideRoute(handoff + 1, false, null));
    }
}
