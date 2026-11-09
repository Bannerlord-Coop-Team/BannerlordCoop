using Common.Messaging;
using Common.Network;
using Coop.Api;
using LiteNetLib;
using System;

namespace GameInterface.Services.Addons.Api;

/// <inheritdoc cref="ICoopNetwork"/>
internal class CoopNetwork : ICoopNetwork
{
    private readonly INetwork network;

    public CoopNetwork(INetwork network)
    {
        this.network = network;
    }

    public void SendAll(IMessage message)
    {
        network.SendAll(message);
    }

    public void SendTo(object sender, IMessage message)
    {
        // A local publish has no peer to reply to, only a received message does.
        if (!(sender is NetPeer peer))
            throw new ArgumentException($"{nameof(sender)} must be the Who of a message received from the network.", nameof(sender));

        network.Send(peer, message);
    }
}
