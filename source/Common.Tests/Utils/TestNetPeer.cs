using LiteNetLib;
using System.Reflection;

namespace Common.Tests.Utils;

/// <summary>Sets the connection state of a test peer without starting a socket.</summary>
public static class TestNetPeer
{
    private static readonly FieldInfo ConnectionStateField =
        typeof(NetPeer).GetField("_connectionState", BindingFlags.Instance | BindingFlags.NonPublic)!;

    public static void MarkConnected(NetPeer peer) =>
        ConnectionStateField.SetValue(peer, ConnectionState.Connected);
}
