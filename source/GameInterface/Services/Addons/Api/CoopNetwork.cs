using Common.Messaging;
using Common.Network;
using Coop.Api;
using GameInterface.Services.Players;
using LiteNetLib;
using System;
using System.Linq;

namespace GameInterface.Services.Addons.Api;

/// <inheritdoc cref="ICoopNetwork"/>
internal class CoopNetwork : ICoopNetwork
{
    private readonly INetwork network;
    private readonly IPlayerManager playerManager;

    public CoopNetwork(INetwork network, IPlayerManager playerManager)
    {
        this.network = network;
        this.playerManager = playerManager;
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

    public bool SendToPlayer(string heroId, IMessage message)
    {
        var player = playerManager.Players.FirstOrDefault(registered => registered.HeroId == heroId);
        if (player == null || !playerManager.TryGetCurrentConnectedPeer(player.ControllerId, out var peer)) return false;

        network.Send(peer, message);
        return true;
    }
}
