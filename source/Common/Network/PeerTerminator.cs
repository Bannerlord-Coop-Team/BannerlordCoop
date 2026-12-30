using LiteNetLib;
using LiteNetLib.Utils;
using System;

namespace Common.Network;

/// <summary>
/// Disconnects a peer with a reason its client shows: a code for a failed join, a shutdown or an unresponsive battle
/// host, or a message shown as written.
/// </summary>
public interface IPeerTerminator
{
    void Disconnect(NetPeer peer, string reason);

    /// <summary>
    /// Disconnects a peer and shows its player <paramref name="message"/> as written. A message longer than
    /// <see cref="PeerTerminator.MaxMessageLength"/> is cut to fit.
    /// </summary>
    void DisconnectWithMessage(NetPeer peer, string message);
}

/// <inheritdoc cref="IPeerTerminator"/>
public sealed class PeerTerminator : IPeerTerminator
{
    /// <summary>The longest reason the client reads, in characters. A longer one arrives empty.</summary>
    public const int MaxReasonLength = 128;

    // Marks a reason as a message to show as written, so an unknown code still gets the generic popup.
    private const string MessagePrefix = "message:";

    /// <summary>The longest message <see cref="DisconnectWithMessage"/> sends, in characters.</summary>
    public static readonly int MaxMessageLength = MaxReasonLength - MessagePrefix.Length;

    public void Disconnect(NetPeer peer, string reason)
    {
        var data = new NetDataWriter();
        data.Put(reason);
        peer.Disconnect(data);
    }

    public void DisconnectWithMessage(NetPeer peer, string message)
    {
        Disconnect(peer, ToReason(message));
    }

    /// <summary>Reads back the message of a reason <see cref="DisconnectWithMessage"/> sent. False for a code or no reason.</summary>
    public static bool TryReadMessage(string reason, out string message)
    {
        message = null;
        if (reason == null || !reason.StartsWith(MessagePrefix, StringComparison.Ordinal)) return false;

        message = reason.Substring(MessagePrefix.Length);
        return true;
    }

    internal static string ToReason(string message)
    {
        if (message.Length > MaxMessageLength) message = message.Substring(0, MaxMessageLength);

        return MessagePrefix + message;
    }
}
