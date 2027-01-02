using LiteNetLib.Utils;
using System;

namespace Common.Network;

/// <summary>Machine-readable reasons a server can attach to a rejected connection.</summary>
public enum ConnectionRejectCode : byte
{
    None = 0,
    IncorrectPassword = 1,
    ServerRestarting = 2,
    // Followed by one progress byte.
    ServerLoading = 3,
    ServerFull = 4,
}

/// <summary>Reads and writes the reject payload: a <see cref="ConnectionRejectCode"/>, plus a progress byte for <see cref="ConnectionRejectCode.ServerLoading"/>.</summary>
/// <remarks>
/// An external waker answers a LiteNetLib 1.3.1 ConnectRequest <c>req</c> (<c>req[0] &amp; 0x1F == 0x05</c>, protocol id 13 at <c>req[1..4]</c>) with 11 bytes: byte 0 = <c>(req[0] &amp; 0x60) | 0x07</c> (Disconnect, keeping the connection number);
/// bytes 1-8 = the 8-byte connect time starting at <c>req[5]</c>; byte 9 = <c>0x03</c> (<see cref="ConnectionRejectCode.ServerLoading"/>); byte 10 = progress, where above 100 reads as 100.
/// The waker answers without checking the password, so "a wrong password learns nothing about loading" only covers the server's own hold.
/// </remarks>
public static class ConnectionRejectPayload
{
    public const byte MaxLoadProgress = 100;

    /// <summary>Writes a reject payload that carries only <paramref name="code"/>.</summary>
    public static NetDataWriter Write(ConnectionRejectCode code)
    {
        var writer = new NetDataWriter();
        writer.Put((byte)code);
        return writer;
    }

    /// <summary>Writes a <see cref="ConnectionRejectCode.ServerLoading"/> payload with <paramref name="progress"/> capped at 100.</summary>
    public static NetDataWriter WriteServerLoading(byte progress)
    {
        var writer = Write(ConnectionRejectCode.ServerLoading);
        writer.Put(Math.Min(progress, MaxLoadProgress));
        return writer;
    }

    /// <summary>Reads a reject payload, returning <see cref="ConnectionRejectCode.None"/> for a missing, unknown or truncated one.</summary>
    public static ConnectionRejectCode Read(NetDataReader data, out byte loadProgress)
    {
        loadProgress = 0;
        if (data == null || data.IsNull) return ConnectionRejectCode.None;
        if (!data.TryGetByte(out byte raw) || !Enum.IsDefined(typeof(ConnectionRejectCode), raw)) return ConnectionRejectCode.None;

        var code = (ConnectionRejectCode)raw;
        if (code != ConnectionRejectCode.ServerLoading) return code;
        if (!data.TryGetByte(out byte progress)) return ConnectionRejectCode.None;

        loadProgress = Math.Min(progress, MaxLoadProgress);
        return code;
    }
}
