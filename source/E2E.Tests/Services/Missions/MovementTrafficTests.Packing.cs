using Common.PacketHandlers;
using Common.Serialization;
using E2E.Tests.Environment.MockEngine;
using K4os.Compression.LZ4;
using Missions.Agents.Packets;
using Missions.Services.Network;
using Moq;
using ProtoBuf.Meta;
using System.Reflection;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Xunit;
using AgentData = Missions.Agents.Packets.AgentData;
using MathF = System.MathF;

namespace E2E.Tests.Services.Missions;

public partial class MovementTrafficTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PackedMovement_RestoresMixedRiderMountAndDeckSnapshots(bool scoped)
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            var serializer = new ProtoBufSerializer(new SerializableTypeMapper());
            var sender = new MovementPacketCompressor(serializer, new MovementSnapshotCodec());
            var receiver = new MovementPacketCompressor(serializer, new MovementSnapshotCodec());
            MovementPacket movement = CreatePackedMixedRiderPacket(mock, count: 18, scoped);
            byte[] wire = sender.Serialize(movement);

            var restored = Assert.IsType<MovementPacket>(RestorePackedMovement(serializer, receiver, wire));
            Assert.Equal(serializer.Serialize(Quantized(movement)), serializer.Serialize(restored));
        });
    }

    [Fact]
    public void PackedMovement_RestoresRiderOnlySnapshots()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            var serializer = new ProtoBufSerializer(new SerializableTypeMapper());
            var compressor = new MovementPacketCompressor(serializer, new MovementSnapshotCodec());
            MovementPacket movement = CreatePackedRiderPacket(mock, count: 18);
            Assert.All(movement.Agents, rider =>
            {
                Assert.Null(rider.MountData);
                Assert.Equal(0, rider.DeckShipIndex);
            });

            byte[] wire = compressor.Serialize(movement);
            var restored = Assert.IsType<MovementPacket>(RestorePackedMovement(serializer, compressor, wire));
            Assert.Equal(serializer.Serialize(Quantized(movement)), serializer.Serialize(restored));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PackedMountMovement_RestoresScopeGuidAndRevisionExtras(bool scoped)
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            var serializer = new ProtoBufSerializer(new SerializableTypeMapper());
            var compressor = new MovementPacketCompressor(serializer, new MovementSnapshotCodec());
            MountMovementPacket packet = CreatePackedMountPacket(mock, count: 18, scoped);
            Assert.Contains(packet.Mounts, mount => mount.MountAction0TurnDirection == AgentMountData.TurnLeft);
            byte[] expected = serializer.Serialize(Quantized(packet));
            byte[] wire = compressor.Serialize(packet);

            var restored = Assert.IsType<MountMovementPacket>(RestorePackedMovement(serializer, compressor, wire));
            Assert.Equal(expected, serializer.Serialize(restored));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PackedMovement_ReducesFinalWireBytesForEighteenSnapshots(bool standaloneMounts)
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            const int count = 18;
            var serializer = new ProtoBufSerializer(new SerializableTypeMapper());
            var compressor = new MovementPacketCompressor(serializer, new MovementSnapshotCodec());
            IPacket packet = standaloneMounts
                ? CreatePackedMountPacket(mock, count, scoped: false)
                : CreatePackedRiderPacket(mock, count);
            var baseline = new MovementPacketCompressor(serializer, Mock.Of<IMovementSnapshotCodec>());
            int baselineLength = baseline.Serialize(packet).Length;

            byte[] wire = compressor.Serialize(packet);
            output.WriteLine($"{packet.PacketType}, {count} snapshots: {baselineLength} baseline bytes, {wire.Length} packed bytes");
            Assert.True(wire.Length < baselineLength, $"Packed datagram was {wire.Length} B, baseline {baselineLength} B.");
        });
    }

    [Fact]
    public void PackedMovement_FallsBackToProtobufWhenPackedBodyDoesNotCompress()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            const int count = 4;
            var ids = new ushort[count];
            var riders = new AgentData[count];
            for (int i = 0; i < count; i++)
            {
                var rider = SpawnRider(mock);
                Assert.True(AgentMirror.TryGet(rider, out var mirror));
                PopulateIncompressibleMovementState(mirror, i + 1);
                ids[i] = (ushort)(i + 1);
                riders[i] = new AgentData(rider);
            }

            var packet = new MovementPacket(EquivalenceScope, ids, riders, EquivalenceSender);
            var serializer = new ProtoBufSerializer(new SerializableTypeMapper());
            var codec = new MovementSnapshotCodec();
            var compressor = new MovementPacketCompressor(serializer, codec);
            var baseline = new MovementPacketCompressor(serializer, Mock.Of<IMovementSnapshotCodec>());

            Assert.True(codec.TryPack(packet, MovementPacketCompressor.MaxUncompressedBytes, out _));
            Assert.Equal(baseline.Serialize(packet), compressor.Serialize(packet));
        });
    }

    [Fact]
    public void PackedMovement_ProtobufSnapshotTagsArePinned()
    {
        var model = RuntimeTypeModel.Default;
        // Update AgentData.WriteSnapshot, ReadSnapshot, WriteDeckSnapshot and ReadDeckSnapshot when rider tags change.
        Assert.Equal(new[] { 1, 2, 3, 4, 7, 8, 9, 11, 12 },
            model[typeof(AgentData)].GetFields().Select(field => field.FieldNumber).OrderBy(tag => tag));

        // Update AgentMountData.WriteSnapshot, ReadSnapshot and GetSnapshotExtraBytes when mount tags change.
        Assert.Equal(Enumerable.Range(1, 21),
            model[typeof(AgentMountData)].GetFields().Select(field => field.FieldNumber).OrderBy(tag => tag));
    }

    private static MovementPacket CreatePackedMixedRiderPacket(MockMission mock, int count, bool scoped)
    {
        var deckShips = new[] { EquivalenceGuid(9001), EquivalenceGuid(9002) };
        var canonicalIds = new Guid[count];
        var compactIds = new ushort[count];
        var revisions = new long[count];
        var riders = new AgentData[count];
        for (int i = 0; i < count; i++)
        {
            var rider = SpawnRider(mock);
            var mount = i % 3 == 0 ? mock.SpawnMount(rider) : null;
            Assert.True(AgentMirror.TryGet(rider, out var mirror));
            if (mount != null)
            {
                Assert.True(AgentMirror.TryGet(mount, out var mountMirror));
                PopulatePackedMovementState(mountMirror, i + count);
            }
            canonicalIds[i] = EquivalenceGuid(i);
            compactIds[i] = (ushort)(i + 1);
            revisions[i] = i + 1;
            PopulatePackedMovementState(mirror, i + (2 * count));
            if (mount == null)
                riders[i] = new AgentData(rider);
            else
                riders[i] = new AgentData(rider, (ushort)(2000 + i), EquivalenceScope, EquivalenceGuid(2000 + i),
                    mountAuthorityRevision: i);
            if (i % 5 == 0)
            {
                int hull = i % deckShips.Length;
                riders[i].CaptureDeck(deckShips[hull], new Vec3(i * 0.25f, -i * 0.5f, 0.75f), 1.5f);
                riders[i].IndexDeck(hull + 1);
            }
        }

        // Exercise packet order independently of capture order while keeping ids and revisions aligned.
        Array.Reverse(riders);
        Array.Reverse(compactIds);
        Array.Reverse(canonicalIds);
        Array.Reverse(revisions);
        if (scoped)
            return new MovementPacket(EquivalenceScope, compactIds, riders, EquivalenceSender, revisions, 208, deckShips);
        return new MovementPacket(canonicalIds, riders, EquivalenceSender, revisions, 208, deckShips);
    }

    private static MovementPacket CreatePackedRiderPacket(MockMission mock, int count)
    {
        var ids = new ushort[count];
        var revisions = new long[count];
        var riders = new AgentData[count];
        for (int i = 0; i < count; i++)
        {
            var rider = SpawnRider(mock);
            Assert.True(AgentMirror.TryGet(rider, out var mirror));
            PopulatePackedMovementState(mirror, i);
            ids[i] = (ushort)(173 - (i * 3));
            revisions[i] = i * 17L;
            riders[i] = new AgentData(rider);
        }

        return new MovementPacket(EquivalenceScope, ids, riders, EquivalenceSender, revisions, 211);
    }

    private static MountMovementPacket CreatePackedMountPacket(MockMission mock, int count, bool scoped)
    {
        // Include both sides of the 127/128 UTF-8 byte boundary and a row without extras.
        var extras = new (string? Scope, Guid MountGuid, long? MountRevision)[]
        {
            (new string('é', 63) + "a", Guid.Empty, null),
            (new string('é', 62) + "😀", EquivalenceGuid(8501), 21L),
            (string.Empty, Guid.Empty, 37L),
            (null, EquivalenceGuid(8502), null),
            (null, Guid.Empty, 0L),
            (null, Guid.Empty, null),
        };
        var ids = new ushort[count];
        var guids = new Guid[count];
        var revisions = new long[count];
        var mounts = new AgentMountData[count];
        for (int i = 0; i < count; i++)
        {
            var mount = mock.SpawnMount();
            Assert.True(AgentMirror.TryGet(mount, out var mirror));
            PopulatePackedMovementState(mirror, i);
            ushort movementId = (ushort)(173 - (i * 3));
            ids[i] = movementId;
            guids[i] = EquivalenceGuid(movementId);
            revisions[i] = i * 17L;
            (string? scope, Guid mountGuid, long? mountRevision) = extras[i % extras.Length];
            mounts[i] = new AgentMountData(mount, movementId, scope, mountGuid, mountAction0Speed: 1.2f,
                mountAction0IsLocomotion: i % 2 == 0, mountAction0TurnDirection: (i % 3) - 1,
                mountAction0TurnActionIndex: i + 100, mountAction0TurnProgress: 0.42f,
                mountAction0IsSyntheticTurn: i % 4 == 0, mountAuthorityRevision: mountRevision);
        }

        if (scoped)
            return new MountMovementPacket(EquivalenceScope, ids, mounts, EquivalenceSender, revisions, 211);
        return new MountMovementPacket(guids, mounts, EquivalenceSender, revisions, 211);
    }

    private static IPacket RestorePackedMovement(
        ProtoBufSerializer serializer, MovementPacketCompressor compressor, byte[] wire)
    {
        var envelope = Assert.IsType<CompressedMovementPacket>(serializer.Deserialize<IPacket>(wire));
        Assert.Equal(wire.Length, compressor.GetSerializedLength(envelope));
        var body = new byte[envelope.UncompressedLength];
        Assert.Equal(body.Length, LZ4Codec.Decode(envelope.Payload, 0, envelope.Payload.Length, body, 0, body.Length));
        switch (serializer.Deserialize<IPacket>(body))
        {
            case MovementPacket movement:
                Assert.NotEmpty(movement.PackedSnapshots);
                Assert.Null(movement.Agents);
                break;
            case MountMovementPacket mounts:
                Assert.NotEmpty(mounts.PackedSnapshots);
                Assert.Null(mounts.Mounts);
                break;
            default:
                throw new InvalidOperationException("Expected the envelope to carry movement snapshots.");
        }
        Assert.True(compressor.TryRestore(envelope, out IPacket restored));
        return restored;
    }

    // The packed path stores motion on the codec's grid, so compare against the original snapped to it.
    private static MovementPacket Quantized(MovementPacket packet) =>
        packet.WithRestoredSnapshots(packet.Agents.Select(SnapRider).ToArray());

    private static MountMovementPacket Quantized(MountMovementPacket packet) =>
        packet.WithRestoredSnapshots(packet.Mounts.Select(SnapMount).ToArray());

    private static AgentData SnapRider(AgentData rider)
    {
        var motion = RoundTripMotion((rider.Position, rider.InputVector, rider.LookDirection,
            rider.MovementDirection, rider.Speed, rider.MovementFlag));
        // Boxing gives reflection's SetValue one struct copy to change, which is unboxed below.
        object boxed = rider;
        Set(boxed, nameof(AgentData.Position), motion.Position);
        Set(boxed, nameof(AgentData.InputVector), motion.Input);
        Set(boxed, nameof(AgentData.LookDirection), motion.Look);
        Set(boxed, nameof(AgentData.MovementDirection), motion.Movement);
        Set(boxed, nameof(AgentData.Speed), motion.Speed);
        Set(boxed, nameof(AgentData.MovementFlag), motion.MovementFlag);
        if (rider.MountData != null)
            Set(boxed, nameof(AgentData.MountData), SnapMount(rider.MountData));
        return (AgentData)boxed;
    }

    private static AgentMountData SnapMount(AgentMountData mount)
    {
        var motion = RoundTripMotion((mount.MountPosition, mount.MountInputVector, mount.MountLookDirection,
            mount.MountMovementDirection, mount.MountSpeed, mount.MountMovementFlag));
        // Snapping a clone keeps the caller's packet unsnapped.
        var copy = (AgentMountData)typeof(object)
            .GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(mount, null)!;
        Set(copy, nameof(AgentMountData.MountPosition), motion.Position);
        Set(copy, nameof(AgentMountData.MountInputVector), motion.Input);
        Set(copy, nameof(AgentMountData.MountLookDirection), motion.Look);
        Set(copy, nameof(AgentMountData.MountMovementDirection), motion.Movement);
        Set(copy, nameof(AgentMountData.MountSpeed), motion.Speed);
        Set(copy, nameof(AgentMountData.MountMovementFlag), motion.MovementFlag);
        return copy;
    }

    // Snaps one motion block by sending it through a one-row column.
    private static (Vec3 Position, Vec2 Input, Vec3 Look, Vec2 Movement, float Speed, uint MovementFlag) RoundTripMotion(
        (Vec3 Position, Vec2 Input, Vec3 Look, Vec2 Movement, float Speed, uint MovementFlag) motion)
    {
        var columns = new MovementSnapshotColumns(new byte[MovementSnapshotColumns.MotionBytes], 1);
        columns.WriteMotion(motion);
        columns.BeginSnapshot(0);
        return columns.ReadMotion();
    }

    private static void Set(object target, string property, object value) =>
        target.GetType().GetProperty(property)!.SetValue(target, value);

    private static void PopulatePackedMovementState(MirrorAgent mirror, int seed)
    {
        PopulateMovementState(mirror, seed + 1);
        var random = new Random(1289 + seed);
        float Jitter(float value) => value + ((float)random.NextDouble() * 0.02f);
        // Spread the agents along ranks with 1.5 metres between neighbours.
        float column = (seed % 6) * 1.5f;
        float rank = (seed / 6) * 1.5f;
        float heading = -0.3f + ((seed % 7) * 0.1f);
        float lookHeading = heading + (((seed % 3) - 1) * 0.12f);
        float speed = 2.8f + ((seed % 5) * 0.2f);
        var direction = new Vec2(MathF.Cos(heading), MathF.Sin(heading));

        mirror.Position = new Vec3(Jitter(433f + column), Jitter(-105f + rank), Jitter(15f));
        mirror.LookDirection = new Vec3(Jitter(MathF.Cos(lookHeading)), Jitter(MathF.Sin(lookHeading)), Jitter(0.18f));
        mirror.InputVector = new Vec2(Jitter(((seed % 5) - 2) * 0.2f), Jitter(0.75f + ((seed % 4) * 0.05f)));
        mirror.MovementDirection = new Vec2(Jitter(direction.X), Jitter(direction.Y));
        mirror.RealGlobalVelocity = new Vec3(Jitter(speed * direction.X), Jitter(speed * direction.Y), 0f);
        mirror.Action0Progress = Jitter(0.42f);
        mirror.Action1Progress = Jitter(0.75f);
        mirror.Action1Index = 1234 + seed;
        ulong flagBits = ((ulong)(uint)seed << 32) | (uint)seed;
        mirror.Action0Flags = (AnimFlags)(0x0123456789ABCDEFUL ^ flagBits);
        mirror.Action1Flags = (AnimFlags)(0xFEDCBA9876543210UL ^ flagBits);
    }
}
