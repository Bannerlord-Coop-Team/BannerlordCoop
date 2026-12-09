using Common.Messaging;
using LiteNetLib;

namespace GameInterface.Services.Party.Messages;

/// <summary>The server refused a player's party screen commit because their party changed since the screen opened.</summary>
public readonly struct PartyDoneLogicRejected : IEvent
{
    public NetPeer Requester { get; }

    public PartyDoneLogicRejected(NetPeer requester)
    {
        Requester = requester;
    }
}
