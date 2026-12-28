using Missions.Agents.Packets;
using Missions.Services.Network;
using System;
using System.Linq;
using TaleWorlds.Library;
using Xunit;

namespace Coop.Tests.Missions.Agents;

/// <summary>Checks the quantized movement columns: their tolerances, range fallback and row size.</summary>
public class MovementSnapshotCodecTests
{
    // Half a grid step, plus float rounding at the largest coordinates used here.
    private const float PositionTolerance = 0.005f + 0.004f;
    private const float DirectionTolerance = 0.5f / 16384f;
    private const float SpeedTolerance = 0.005f;

    private readonly MovementSnapshotCodec codec = new MovementSnapshotCodec();

    [Fact]
    public void PackedRiders_RoundTripWithinQuantizationTolerance()
    {
        AgentData[] riders =
        {
            Rider(Vec3.Zero, Vec2.Zero, new Vec3(0f, 1f, 0f), new Vec2(0f, 1f), 0f, 0u),
            Rider(new Vec3(-83000.5f, 83000.25f, -12.345f), new Vec2(1f, -1f), new Vec3(0.6f, -0.48f, -0.64f),
                new Vec2(-0.70710677f, 0.70710677f), 4.567f, 0x3Fu,
                Mount(new Vec3(-83001.75f, 82999.5f, -12.5f), new Vec2(-1f, 1f), new Vec3(-0.8f, 0.6f, 0f),
                    new Vec2(0.6f, -0.8f), 17.891f, 0x21u)),
            Rider(new Vec3(433.125f, -105.333f, 15.01f), new Vec2(-0.25f, 0.75f), new Vec3(-1f, 0f, 0f),
                new Vec2(0.28f, 0.96f), 655f, 0x10u),
            Rider(new Vec3(12.3456f, 7.891f, 0.004f), new Vec2(0.3333f, 0f), new Vec3(0.123f, 0.456f, 0.88f),
                new Vec2(1f, 0f), 12.3456f, 1u),
        };

        AgentData[] restored = RoundTrip(riders);

        for (int i = 0; i < riders.Length; i++)
        {
            AgentData expected = riders[i];
            AgentData actual = restored[i];
            AssertClose(expected.Position, actual.Position, PositionTolerance);
            AssertClose(expected.InputVector, actual.InputVector, DirectionTolerance);
            AssertClose(expected.LookDirection, actual.LookDirection, DirectionTolerance);
            AssertClose(expected.MovementDirection, actual.MovementDirection, DirectionTolerance);
            Assert.InRange(actual.Speed, expected.Speed - SpeedTolerance, expected.Speed + SpeedTolerance);
            Assert.Equal(expected.MovementFlag, actual.MovementFlag);
        }

        // Rest and full-deflection inputs come back exact.
        Assert.Equal(Vec2.Zero, restored[0].InputVector);
        Assert.Equal(0f, restored[0].Speed);
        Assert.Equal(new Vec2(1f, -1f), restored[1].InputVector);

        AgentMountData mount = riders[1].MountData;
        AgentMountData restoredMount = restored[1].MountData;
        AssertClose(mount.MountPosition, restoredMount.MountPosition, PositionTolerance);
        AssertClose(mount.MountLookDirection, restoredMount.MountLookDirection, DirectionTolerance);
        AssertClose(mount.MountMovementDirection, restoredMount.MountMovementDirection, DirectionTolerance);
        Assert.Equal(new Vec2(-1f, 1f), restoredMount.MountInputVector);
        Assert.InRange(restoredMount.MountSpeed, mount.MountSpeed - SpeedTolerance, mount.MountSpeed + SpeedTolerance);
        Assert.Equal(mount.MountMovementFlag, restoredMount.MountMovementFlag);
    }

    [Theory]
    [InlineData("position")]
    [InlineData("input")]
    [InlineData("look")]
    [InlineData("speed")]
    [InlineData("nan")]
    [InlineData("flag")]
    [InlineData("mount")]
    public void OutOfRangeSnapshot_FallsBackToProtobuf(string field)
    {
        AgentData outlier = field switch
        {
            "position" => Rider(new Vec3(90000f, 0f, 0f), Vec2.Zero, Vec3.Zero, Vec2.Zero, 0f, 0u),
            "input" => Rider(Vec3.Zero, new Vec2(2.5f, 0f), Vec3.Zero, Vec2.Zero, 0f, 0u),
            "look" => Rider(Vec3.Zero, Vec2.Zero, new Vec3(0f, 0f, -3f), Vec2.Zero, 0f, 0u),
            "speed" => Rider(Vec3.Zero, Vec2.Zero, Vec3.Zero, Vec2.Zero, 700f, 0u),
            "nan" => Rider(new Vec3(float.NaN, 0f, 0f), Vec2.Zero, Vec3.Zero, Vec2.Zero, 0f, 0u),
            "flag" => Rider(Vec3.Zero, Vec2.Zero, Vec3.Zero, Vec2.Zero, 0f, 0x100u),
            "mount" => Rider(Vec3.Zero, Vec2.Zero, Vec3.Zero, Vec2.Zero, 0f, 0u,
                Mount(new Vec3(0f, -90000f, 0f), Vec2.Zero, Vec3.Zero, Vec2.Zero, 0f, 0u)),
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };
        AgentData[] riders = Enumerable.Repeat(DefaultRider(), 3).Append(outlier).ToArray();

        Assert.False(codec.TryPack(Packet(riders), MovementPacketCompressor.MaxUncompressedBytes, out _));
    }

    [Fact]
    public void PackedRiderRow_IsTwentySevenBytes()
    {
        const int count = 18;
        AgentData[] riders = Enumerable.Repeat(DefaultRider(), count).ToArray();

        Assert.True(codec.TryPack(Packet(riders), MovementPacketCompressor.MaxUncompressedBytes, out var packed));

        // One attachments byte and 26 motion bytes per rider, down from 49 with full floats.
        Assert.Equal(count * 27, ((MovementPacket)packed).PackedSnapshots.Length);
    }

    private AgentData[] RoundTrip(AgentData[] riders)
    {
        Assert.True(codec.TryPack(Packet(riders), MovementPacketCompressor.MaxUncompressedBytes, out var packed));
        return ((MovementPacket)codec.Restore(packed)).Agents;
    }

    private static MovementPacket Packet(AgentData[] riders) =>
        new MovementPacket("scope", Enumerable.Range(1, riders.Length).Select(id => (ushort)id).ToArray(), riders);

    private static AgentData DefaultRider() => Rider(Vec3.Zero, Vec2.Zero, new Vec3(0f, 1f, 0f), new Vec2(0f, 1f), 0f, 0u);

    // AgentData and AgentMountData are captured from native agents, so tests set their private setters.
    private static AgentData Rider(Vec3 position, Vec2 input, Vec3 look, Vec2 movement, float speed, uint flag,
        AgentMountData? mount = null)
    {
        object rider = new AgentData();
        Set(rider, nameof(AgentData.Position), position);
        Set(rider, nameof(AgentData.InputVector), input);
        Set(rider, nameof(AgentData.LookDirection), look);
        Set(rider, nameof(AgentData.MovementDirection), movement);
        Set(rider, nameof(AgentData.Speed), speed);
        Set(rider, nameof(AgentData.MovementFlag), flag);
        Set(rider, nameof(AgentData.MountData), mount);
        return (AgentData)rider;
    }

    private static AgentMountData Mount(Vec3 position, Vec2 input, Vec3 look, Vec2 movement, float speed, uint flag)
    {
        var mount = (AgentMountData)Activator.CreateInstance(typeof(AgentMountData), nonPublic: true)!;
        Set(mount, nameof(AgentMountData.MountPosition), position);
        Set(mount, nameof(AgentMountData.MountInputVector), input);
        Set(mount, nameof(AgentMountData.MountLookDirection), look);
        Set(mount, nameof(AgentMountData.MountMovementDirection), movement);
        Set(mount, nameof(AgentMountData.MountSpeed), speed);
        Set(mount, nameof(AgentMountData.MountMovementFlag), flag);
        return mount;
    }

    private static void Set(object target, string property, object? value) =>
        target.GetType().GetProperty(property)!.SetValue(target, value);

    private static void AssertClose(Vec3 expected, Vec3 actual, float tolerance)
    {
        Assert.InRange(actual.X, expected.X - tolerance, expected.X + tolerance);
        Assert.InRange(actual.Y, expected.Y - tolerance, expected.Y + tolerance);
        Assert.InRange(actual.Z, expected.Z - tolerance, expected.Z + tolerance);
    }

    private static void AssertClose(Vec2 expected, Vec2 actual, float tolerance)
    {
        Assert.InRange(actual.X, expected.X - tolerance, expected.X + tolerance);
        Assert.InRange(actual.Y, expected.Y - tolerance, expected.Y + tolerance);
    }
}
