using System;
using System.Runtime.InteropServices;
using TaleWorlds.Library;

namespace Missions.Agents.Packets;

/// <summary>
/// Stores each byte of a numeric field together across a batch, so LZ4 can see shared bits even when the full values differ.
/// Also owns the quantized encoding of the motion block that riders and mounts share.
/// </summary>
internal ref struct MovementSnapshotColumns
{
    public const int Vec3Bytes = 3 * sizeof(float);

    // Positions keep 1 cm in signed 24 bits (+/-83 km), directions and inputs 1/16384 in int16 (+/-2), speeds 1 cm/s in uint16 (655 m/s).
    internal const double PositionScale = 100;
    internal const double DirectionScale = 16384;
    internal const double SpeedScale = 100;

    private const int Int24Bytes = 3;
    private const int Int24Max = (1 << 23) - 1;
    private const int PositionBytes = 3 * Int24Bytes;
    private const int Direction2Bytes = 2 * sizeof(short);
    private const int Direction3Bytes = 3 * sizeof(short);
    private const int SpeedBytes = sizeof(ushort);

    private readonly Span<byte> bytes;
    private readonly int count;
    private int offset;

    public MovementSnapshotColumns(Span<byte> bytes, int count)
    {
        this.bytes = bytes;
        this.count = count;
        offset = 0;
    }

    // Row i starts at byte i and advances by count bytes per column.
    public void BeginSnapshot(int index) => offset = index;

    public void WriteByte(byte value)
    {
        bytes[offset] = value;
        offset += count;
    }

    public byte ReadByte()
    {
        byte value = bytes[offset];
        offset += count;
        return value;
    }

    public void WriteUInt16(ushort value)
    {
        bytes[offset] = (byte)value;
        bytes[offset + count] = (byte)(value >> 8);
        offset += 2 * count;
    }

    public ushort ReadUInt16()
    {
        int value = bytes[offset] | (bytes[offset + count] << 8);
        offset += 2 * count;
        return (ushort)value;
    }

    private void WriteInt16(short value) => WriteUInt16(unchecked((ushort)value));
    private short ReadInt16() => unchecked((short)ReadUInt16());

    private void WriteInt24(int value)
    {
        bytes[offset] = (byte)value;
        bytes[offset + count] = (byte)(value >> 8);
        bytes[offset + (2 * count)] = (byte)(value >> 16);
        offset += Int24Bytes * count;
    }

    private int ReadInt24()
    {
        int value = bytes[offset] |
                    (bytes[offset + count] << 8) |
                    (bytes[offset + (2 * count)] << 16);
        offset += Int24Bytes * count;
        // Sign-extend bit 23.
        return (value << 8) >> 8;
    }

    public void WriteUInt32(uint value)
    {
        bytes[offset] = (byte)value;
        bytes[offset + count] = (byte)(value >> 8);
        bytes[offset + (2 * count)] = (byte)(value >> 16);
        bytes[offset + (3 * count)] = (byte)(value >> 24);
        offset += 4 * count;
    }

    public uint ReadUInt32()
    {
        uint value = bytes[offset] |
                     ((uint)bytes[offset + count] << 8) |
                     ((uint)bytes[offset + (2 * count)] << 16) |
                     ((uint)bytes[offset + (3 * count)] << 24);
        offset += 4 * count;
        return value;
    }

    // Signed columns preserve the same four bytes as the unsigned representation.
    public void WriteInt32(int value) => WriteUInt32(unchecked((uint)value));
    public int ReadInt32() => unchecked((int)ReadUInt32());

    public void WriteUInt64(ulong value)
    {
        WriteUInt32((uint)value);
        WriteUInt32((uint)(value >> 32));
    }

    public ulong ReadUInt64()
    {
        uint low = ReadUInt32();
        uint high = ReadUInt32();
        return low | ((ulong)high << 32);
    }

    public void WriteSingle(float value) => WriteUInt32(new FloatBits { Value = value }.Bits);
    public float ReadSingle() => new FloatBits { Bits = ReadUInt32() }.Value;

    public void WriteVec3(Vec3 value)
    {
        WriteSingle(value.X);
        WriteSingle(value.Y);
        WriteSingle(value.Z);
    }

    public Vec3 ReadVec3() => new Vec3(ReadSingle(), ReadSingle(), ReadSingle());

    public const int MotionBytes =
        PositionBytes +   // Position
        Direction2Bytes + // InputVector
        Direction3Bytes + // LookDirection
        Direction2Bytes + // MovementDirection
        SpeedBytes +      // Speed
        sizeof(byte);     // MovementFlag, which only carries MoveMask (0x3F)

    public void WriteMotion((Vec3 Position, Vec2 Input, Vec3 Look, Vec2 Movement, float Speed, uint MovementFlag) motion)
    {
        System.Diagnostics.Debug.Assert(FitsMotion(motion));
        WritePosition(motion.Position);
        WriteDirection2(motion.Input);
        WriteDirection3(motion.Look);
        WriteDirection2(motion.Movement);
        WriteSpeed(motion.Speed);
        WriteByte((byte)motion.MovementFlag);
    }

    // Read each column in the order used by WriteMotion.
    public (Vec3 Position, Vec2 Input, Vec3 Look, Vec2 Movement, float Speed, uint MovementFlag) ReadMotion()
    {
        Vec3 position = ReadPosition();
        Vec2 input = ReadDirection2();
        Vec3 look = ReadDirection3();
        Vec2 movement = ReadDirection2();
        float speed = ReadSpeed();
        uint movementFlag = ReadByte();
        return (position, input, look, movement, speed, movementFlag);
    }

    private void WritePosition(Vec3 value)
    {
        WriteInt24(Quantize(value.X, PositionScale));
        WriteInt24(Quantize(value.Y, PositionScale));
        WriteInt24(Quantize(value.Z, PositionScale));
    }

    private Vec3 ReadPosition() => new Vec3(
        (float)(ReadInt24() / PositionScale),
        (float)(ReadInt24() / PositionScale),
        (float)(ReadInt24() / PositionScale));

    private void WriteDirection2(Vec2 value)
    {
        WriteInt16((short)Quantize(value.X, DirectionScale));
        WriteInt16((short)Quantize(value.Y, DirectionScale));
    }

    private Vec2 ReadDirection2() => new Vec2(
        (float)(ReadInt16() / DirectionScale),
        (float)(ReadInt16() / DirectionScale));

    private void WriteDirection3(Vec3 value)
    {
        WriteInt16((short)Quantize(value.X, DirectionScale));
        WriteInt16((short)Quantize(value.Y, DirectionScale));
        WriteInt16((short)Quantize(value.Z, DirectionScale));
    }

    private Vec3 ReadDirection3() => new Vec3(
        (float)(ReadInt16() / DirectionScale),
        (float)(ReadInt16() / DirectionScale),
        (float)(ReadInt16() / DirectionScale));

    private void WriteSpeed(float value) => WriteUInt16((ushort)Quantize(value, SpeedScale));
    private float ReadSpeed() => (float)(ReadUInt16() / SpeedScale);

    // Whether the motion fields quantize without wrapping, so an out-of-range snapshot is sent as protobuf instead.
    public static bool FitsMotion((Vec3 Position, Vec2 Input, Vec3 Look, Vec2 Movement, float Speed, uint MovementFlag) motion) =>
        Fits(motion.Position.X, PositionScale, -Int24Max, Int24Max) &&
        Fits(motion.Position.Y, PositionScale, -Int24Max, Int24Max) &&
        Fits(motion.Position.Z, PositionScale, -Int24Max, Int24Max) &&
        Fits(motion.Input.X, DirectionScale, -short.MaxValue, short.MaxValue) &&
        Fits(motion.Input.Y, DirectionScale, -short.MaxValue, short.MaxValue) &&
        Fits(motion.Look.X, DirectionScale, -short.MaxValue, short.MaxValue) &&
        Fits(motion.Look.Y, DirectionScale, -short.MaxValue, short.MaxValue) &&
        Fits(motion.Look.Z, DirectionScale, -short.MaxValue, short.MaxValue) &&
        Fits(motion.Movement.X, DirectionScale, -short.MaxValue, short.MaxValue) &&
        Fits(motion.Movement.Y, DirectionScale, -short.MaxValue, short.MaxValue) &&
        Fits(motion.Speed, SpeedScale, 0, ushort.MaxValue) &&
        motion.MovementFlag <= byte.MaxValue;

    // NaN and infinities fail both comparisons.
    private static bool Fits(float value, double scale, int min, int max)
    {
        double scaled = Scale(value, scale);
        return scaled >= min && scaled <= max;
    }

    private static int Quantize(float value, double scale) => (int)Scale(value, scale);

    private static double Scale(float value, double scale) => Math.Round(value * scale);

    [StructLayout(LayoutKind.Explicit)]
    private struct FloatBits
    {
        [FieldOffset(0)] public float Value;
        [FieldOffset(0)] public uint Bits;
    }
}
