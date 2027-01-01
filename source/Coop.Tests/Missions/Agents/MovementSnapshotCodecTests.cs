using Missions.Agents.Packets;
using Missions.Services.Network;
using System;
using System.Linq;
using TaleWorlds.Library;
using Xunit;

namespace Coop.Tests.Missions.Agents;

/// <summary>Checks the quantized movement columns: their tolerances and range fallback.</summary>
public class MovementSnapshotCodecTests
{
    // Half a grid step, plus float rounding at the largest coordinates used here.
    private const float PositionTolerance = (float)(0.5 / MotionSnapshot.PositionScale) + 0.004f;
    private const float DirectionTolerance = (float)(0.5 / MotionSnapshot.DirectionScale);
    private const float SpeedTolerance = (float)(0.5 / MotionSnapshot.SpeedScale);

    private readonly MovementSnapshotCodec codec = new MovementSnapshotCodec();

    [Fact]
    public void PackedRiders_RoundTripWithinQuantizationTolerance()
    {
        AgentMountData mount = Mount(position: new Vec3(-83001.75f, 82999.5f, -12.5f), input: new Vec2(-1f, 1f),
            look: new Vec3(-0.8f, 0.6f, 0f), movement: new Vec2(0.6f, -0.8f), speed: 17.891f, flag: 0x21u);
        AgentData[] riders =
        {
            Rider(),
            Rider(position: new Vec3(-83000.5f, 83000.25f, -12.345f), input: new Vec2(1f, -1f),
                look: new Vec3(0.6f, -0.48f, -0.64f), movement: new Vec2(-0.70710677f, 0.70710677f),
                speed: 4.567f, flag: 0x3Fu, mount: mount),
            Rider(position: new Vec3(433.125f, -105.333f, 15.01f), input: new Vec2(-0.25f, 0.75f),
                look: new Vec3(-1f, 0f, 0f), movement: new Vec2(0.28f, 0.96f), speed: 655f, flag: 0x10u),
            Rider(position: new Vec3(12.3456f, 7.891f, 0.004f), input: new Vec2(0.3333f, 0f),
                look: new Vec3(0.123f, 0.456f, 0.88f), movement: new Vec2(1f, 0f), speed: 12.3456f, flag: 1u),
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

        AgentMountData restoredMount = restored[1].MountData;
        AssertClose(mount.MountPosition, restoredMount.MountPosition, PositionTolerance);
        AssertClose(mount.MountLookDirection, restoredMount.MountLookDirection, DirectionTolerance);
        AssertClose(mount.MountMovementDirection, restoredMount.MountMovementDirection, DirectionTolerance);
        Assert.Equal(new Vec2(-1f, 1f), restoredMount.MountInputVector);
        Assert.InRange(restoredMount.MountSpeed, mount.MountSpeed - SpeedTolerance, mount.MountSpeed + SpeedTolerance);
        Assert.Equal(mount.MountMovementFlag, restoredMount.MountMovementFlag);
    }

    [Theory]
    [InlineData("nan")]
    [InlineData("position")]
    [InlineData("mount")]
    public void OutOfRangeSnapshot_FallsBackToProtobuf(string field)
    {
        // Four rows is the smallest batch the codec packs.
        AgentData[] riders = Enumerable.Repeat(Rider(), 4).ToArray();
        Assert.True(codec.TryPack(Packet(riders), MovementPacketCompressor.MaxUncompressedBytes, out _));

        riders[3] = field switch
        {
            "nan" => Rider(position: new Vec3(float.NaN, 0f, 0f)),
            "position" => Rider(position: new Vec3(90000f, 0f, 0f)),
            "mount" => Rider(mount: Mount(position: new Vec3(0f, -90000f, 0f))),
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };

        Assert.False(codec.TryPack(Packet(riders), MovementPacketCompressor.MaxUncompressedBytes, out _));
    }

    [Fact]
    public void OutOfRangeRiderlessMount_FallsBackToProtobuf()
    {
        // Four rows is the smallest batch the codec packs.
        AgentMountData[] mounts = Enumerable.Range(0, 4).Select(_ => Mount()).ToArray();
        Assert.True(codec.TryPack(MountPacket(mounts), MovementPacketCompressor.MaxUncompressedBytes, out _));

        mounts[3] = Mount(position: new Vec3(float.NaN, 0f, 0f));

        Assert.False(codec.TryPack(MountPacket(mounts), MovementPacketCompressor.MaxUncompressedBytes, out _));
    }

    private AgentData[] RoundTrip(AgentData[] riders)
    {
        Assert.True(codec.TryPack(Packet(riders), MovementPacketCompressor.MaxUncompressedBytes, out var packed));
        return ((MovementPacket)codec.Restore(packed)).Agents;
    }

    private static MovementPacket Packet(AgentData[] riders) =>
        new MovementPacket("scope", Ids(riders.Length), riders);

    private static MountMovementPacket MountPacket(AgentMountData[] mounts) =>
        new MountMovementPacket("scope", Ids(mounts.Length), mounts);

    private static ushort[] Ids(int count) => Enumerable.Range(1, count).Select(id => (ushort)id).ToArray();

    // AgentData and AgentMountData are captured from native agents, so tests set their private setters.
    // Unset fields default to an agent at rest at the origin, facing +Y.
    private static AgentData Rider(Vec3 position = default, Vec2 input = default, Vec3? look = null,
        Vec2? movement = null, float speed = 0f, uint flag = 0u, AgentMountData? mount = null)
    {
        // Boxing gives reflection's SetValue one struct copy to change, which is unboxed below.
        object rider = new AgentData();
        Set(rider, nameof(AgentData.Position), position);
        Set(rider, nameof(AgentData.InputVector), input);
        Set(rider, nameof(AgentData.LookDirection), look ?? new Vec3(0f, 1f, 0f));
        Set(rider, nameof(AgentData.MovementDirection), movement ?? new Vec2(0f, 1f));
        Set(rider, nameof(AgentData.Speed), speed);
        Set(rider, nameof(AgentData.MovementFlag), flag);
        Set(rider, nameof(AgentData.MountData), mount);
        return (AgentData)rider;
    }

    private static AgentMountData Mount(Vec3 position = default, Vec2 input = default, Vec3? look = null,
        Vec2? movement = null, float speed = 0f, uint flag = 0u)
    {
        var mount = (AgentMountData)Activator.CreateInstance(typeof(AgentMountData), nonPublic: true)!;
        Set(mount, nameof(AgentMountData.MountPosition), position);
        Set(mount, nameof(AgentMountData.MountInputVector), input);
        Set(mount, nameof(AgentMountData.MountLookDirection), look ?? new Vec3(0f, 1f, 0f));
        Set(mount, nameof(AgentMountData.MountMovementDirection), movement ?? new Vec2(0f, 1f));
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
