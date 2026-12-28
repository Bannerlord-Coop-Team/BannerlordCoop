﻿using System;
using TaleWorlds.Library;

namespace Missions.Agents.Packets;

/// <summary>The motion fields riders and mounts share, and their quantized column encoding.</summary>
internal readonly struct MotionSnapshot
{
    // Positions keep 1 cm in signed 24 bits (+/-83 km), directions and inputs 1/16384 in int16 (+/-2), speeds 1 cm/s in uint16 (655 m/s).
    public const double PositionScale = 100;
    public const double DirectionScale = 16384;
    public const double SpeedScale = 100;
    public const int PositionMax = (1 << 23) - 1;
    public const int PositionBytes = 3 * 3;
    public const int Direction2Bytes = 2 * sizeof(short);
    public const int Direction3Bytes = 3 * sizeof(short);
    public const int SpeedBytes = sizeof(ushort);
    public const int Bytes =
        PositionBytes +   // Position
        Direction2Bytes + // Input
        Direction3Bytes + // Look
        Direction2Bytes + // Movement
        SpeedBytes +      // Speed
        sizeof(byte);     // MovementFlag, which only carries MoveMask (0x3F)

    public readonly Vec3 Position;
    public readonly Vec2 Input;
    public readonly Vec3 Look;
    public readonly Vec2 Movement;
    public readonly float Speed;
    public readonly uint MovementFlag;

    public MotionSnapshot(Vec3 position, Vec2 input, Vec3 look, Vec2 movement, float speed, uint movementFlag)
    {
        Position = position;
        Input = input;
        Look = look;
        Movement = movement;
        Speed = speed;
        MovementFlag = movementFlag;
    }

    // Whether every field quantizes without wrapping, so an out-of-range snapshot is sent as protobuf instead.
    public bool Fits() =>
        FitsPosition(Position) &&
        FitsDirection(Input) &&
        FitsDirection(Look) &&
        FitsDirection(Movement) &&
        FitsSpeed(Speed) &&
        MovementFlag <= byte.MaxValue;

    // Callers check Fits first, so no field wraps.
    public void Write(ref MovementSnapshotColumns columns)
    {
        WritePosition(ref columns, Position);
        WriteDirection2(ref columns, Input);
        WriteDirection3(ref columns, Look);
        WriteDirection2(ref columns, Movement);
        WriteSpeed(ref columns, Speed);
        columns.WriteByte((byte)MovementFlag);
    }

    // Read each column in the order used by Write.
    public static MotionSnapshot Read(ref MovementSnapshotColumns columns) => new MotionSnapshot(
        position: ReadPosition(ref columns),
        input: ReadDirection2(ref columns),
        look: ReadDirection3(ref columns),
        movement: ReadDirection2(ref columns),
        speed: ReadSpeed(ref columns),
        movementFlag: columns.ReadByte());

    private static bool FitsPosition(Vec3 value) =>
        Fits(value.X, PositionScale, -PositionMax, PositionMax) &&
        Fits(value.Y, PositionScale, -PositionMax, PositionMax) &&
        Fits(value.Z, PositionScale, -PositionMax, PositionMax);

    private static void WritePosition(ref MovementSnapshotColumns columns, Vec3 value)
    {
        columns.WriteInt24(Quantize(value.X, PositionScale));
        columns.WriteInt24(Quantize(value.Y, PositionScale));
        columns.WriteInt24(Quantize(value.Z, PositionScale));
    }

    private static Vec3 ReadPosition(ref MovementSnapshotColumns columns) => new Vec3(
        (float)(columns.ReadInt24() / PositionScale),
        (float)(columns.ReadInt24() / PositionScale),
        (float)(columns.ReadInt24() / PositionScale));

    private static bool FitsDirection(Vec2 value) =>
        FitsDirection(value.X) && FitsDirection(value.Y);

    private static void WriteDirection2(ref MovementSnapshotColumns columns, Vec2 value)
    {
        WriteDirection(ref columns, value.X);
        WriteDirection(ref columns, value.Y);
    }

    private static Vec2 ReadDirection2(ref MovementSnapshotColumns columns) =>
        new Vec2(ReadDirection(ref columns), ReadDirection(ref columns));

    private static bool FitsDirection(Vec3 value) =>
        FitsDirection(value.X) && FitsDirection(value.Y) && FitsDirection(value.Z);

    private static void WriteDirection3(ref MovementSnapshotColumns columns, Vec3 value)
    {
        WriteDirection(ref columns, value.X);
        WriteDirection(ref columns, value.Y);
        WriteDirection(ref columns, value.Z);
    }

    private static Vec3 ReadDirection3(ref MovementSnapshotColumns columns) =>
        new Vec3(ReadDirection(ref columns), ReadDirection(ref columns), ReadDirection(ref columns));

    private static bool FitsDirection(float value) => Fits(value, DirectionScale, -short.MaxValue, short.MaxValue);

    private static void WriteDirection(ref MovementSnapshotColumns columns, float value) =>
        columns.WriteInt16((short)Quantize(value, DirectionScale));

    private static float ReadDirection(ref MovementSnapshotColumns columns) =>
        (float)(columns.ReadInt16() / DirectionScale);

    private static bool FitsSpeed(float value) => Fits(value, SpeedScale, 0, ushort.MaxValue);

    private static void WriteSpeed(ref MovementSnapshotColumns columns, float value) =>
        columns.WriteUInt16((ushort)Quantize(value, SpeedScale));

    private static float ReadSpeed(ref MovementSnapshotColumns columns) =>
        (float)(columns.ReadUInt16() / SpeedScale);

    // NaN fails every comparison and infinities exceed the bounds, so both are rejected.
    private static bool Fits(float value, double scale, int min, int max)
    {
        double scaled = Scale(value, scale);
        return scaled >= min && scaled <= max;
    }

    private static int Quantize(float value, double scale) => (int)Scale(value, scale);

    private static double Scale(float value, double scale) => Math.Round(value * scale);
}
