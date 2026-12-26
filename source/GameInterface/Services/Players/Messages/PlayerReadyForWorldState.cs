using Coop.Api.Messaging;
using LiteNetLib;

namespace GameInterface.Services.Players.Messages;

/// <summary>Published on the server game thread once a joining or returning player has the campaign and can receive normal world
/// state.</summary>
public readonly struct PlayerReadyForWorldState : IEvent
{
    public readonly NetPeer Peer;

    public PlayerReadyForWorldState(NetPeer peer)
    {
        Peer = peer;
    }
}
