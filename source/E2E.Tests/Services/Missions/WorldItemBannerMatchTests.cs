using Missions.Agents;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit;

namespace E2E.Tests.Services.Missions;

public class WorldItemBannerMatchTests
{
    private const string OtherBannerCode = "11.45.126.4345.4345.764.764.1.0.0.462.0.13.512.512.764.764.1.0.0";

    private readonly MissionWeaponMatcher matcher = new();

    [Fact]
    public void ReplayedArrowWithoutBanner_MatchesTheShooterCopy()
    {
        ItemObject arrows = MissileShotReplayTests.CreateItem("arrows", WeaponClass.Arrow,
            WeaponFlags.RangedWeapon | WeaponFlags.Consumable, usingTableau: false);
        var shooterCopy = new MissionWeapon(arrows, null, new Banner(MissileShotReplayTests.ClanBannerCode));
        var replayedCopy = new MissionWeapon(arrows, null, null);

        Assert.True(matcher.MatchesIdentity(shooterCopy, replayedCopy));
        Assert.True(matcher.MatchesIdentity(replayedCopy, shooterCopy));
    }

    [Fact]
    public void ShieldWithAnotherBanner_DoesntMatch()
    {
        ItemObject shield = MissileShotReplayTests.CreateItem("shield", WeaponClass.LargeShield,
            WeaponFlags.HasHitPoints, usingTableau: true);
        var clanShield = new MissionWeapon(shield, null, new Banner(MissileShotReplayTests.ClanBannerCode));

        Assert.True(matcher.MatchesIdentity(clanShield, new MissionWeapon(shield, null, new Banner(MissileShotReplayTests.ClanBannerCode))));
        Assert.False(matcher.MatchesIdentity(clanShield, new MissionWeapon(shield, null, new Banner(OtherBannerCode))));
        Assert.False(matcher.MatchesIdentity(clanShield, new MissionWeapon(shield, null, null)));
    }
}
