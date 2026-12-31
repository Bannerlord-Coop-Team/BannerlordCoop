using GameInterface.Services.MapEvents;
using System;
using TaleWorlds.Core;
using TaleWorlds.Library;
using Xunit;

namespace GameInterface.Tests.Services.MapEvents;

public class SiegeReliefDeploymentTests
{
    private static readonly Vec2[] Camp = { Vec2.Zero };
    private static readonly Vec2 Right = new(95f, 0f);
    // Both flanks are within 25m of an attacker. The left one has more clearance.
    private static readonly Vec2[] Occupied = { Right, new(-81f, 0f) };

    // Two patches of 45 frames on opposite sides of the camp.
    private static Vec3? Ground(Vec2 point) =>
        Math.Abs(Math.Abs(point.X) - 95f) < 8f && Math.Abs(point.Y) < 8f
            ? new Vec3(point.X, point.Y, 0f) : null;

    [Fact]
    public void Attacker_EntersAtTheCamp()
    {
        var attackers = SiegeReliefDeployment.FindPositions(BattleSideEnum.Attacker, Camp, Vec2.Forward,
            Array.Empty<Vec2>(), point => new Vec3(point.X, point.Y, 0f));
        Assert.NotEmpty(attackers);
        Assert.All(attackers, frame => Assert.InRange(frame.X, -20f, 20f));
    }

    [Fact]
    public void Defender_KeepsTheFirstClearFlankWithoutProjectingAgain()
    {
        var first = SiegeReliefDeployment.FindPositions(BattleSideEnum.Defender, Camp, Vec2.Forward,
            Array.Empty<Vec2>(), Ground);
        Assert.True(first.Count >= 25);
        Assert.All(first, frame => Assert.True(frame.X > 60f));
        Assert.Same(first, SiegeReliefDeployment.FindPositions(BattleSideEnum.Defender, Camp, Vec2.Forward,
            Camp, _ => throw new InvalidOperationException(), first, allowOccupiedFlank: true));
    }

    [Fact]
    public void Reinforcement_SwitchesFlankWhenAttackersOccupyThePreviousPositions()
    {
        var first = SiegeReliefDeployment.FindPositions(BattleSideEnum.Defender, Camp, Vec2.Forward,
            Array.Empty<Vec2>(), Ground);
        var next = SiegeReliefDeployment.FindPositions(BattleSideEnum.Defender, Camp, Vec2.Forward,
            new[] { Right }, Ground, first, allowOccupiedFlank: true);
        Assert.True(next.Count >= 25);
        Assert.All(next, frame => Assert.True(frame.X < -60f));
    }

    [Fact]
    public void FirstEntry_RefusesAnOccupiedBattlefield()
    {
        Assert.Empty(SiegeReliefDeployment.FindPositions(BattleSideEnum.Defender, Camp, Vec2.Forward, Occupied, Ground));
    }

    [Fact]
    public void Reinforcement_WhenBothFlanksAreOccupied_UsesTheFarthestFlank()
    {
        var wave = SiegeReliefDeployment.FindPositions(BattleSideEnum.Defender, Camp, Vec2.Forward,
            Occupied, Ground, allowOccupiedFlank: true);
        Assert.NotEmpty(wave);
        Assert.All(wave, frame => Assert.True(frame.X < -60f));
    }
}
