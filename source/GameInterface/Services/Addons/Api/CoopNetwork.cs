using Common;
using Coop.Api.Messaging;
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

    public void SendToServer(IMessage message)
    {
        if (ModInformation.IsServer)
            throw new InvalidOperationException($"{nameof(SendToServer)} is for clients. The server sends with {nameof(SendAll)} or {nameof(SendTo)}.");

        network.SendAll(message);
    }

    public void SendTo(object sender, IMessage message)
    {
        network.Send(PeerOf(sender), message);
    }

    public void SendAllExcept(object sender, IMessage message)
    {
        if (ModInformation.IsClient)
            throw new InvalidOperationException($"{nameof(SendAllExcept)} is for the server. A client sends with {nameof(SendToServer)}.");

        network.SendAllBut(PeerOf(sender), message);
    }

    public bool SendToPlayer(string heroId, IMessage message)
    {
        var player = playerManager.Players.FirstOrDefault(registered => registered.HeroId == heroId);
        if (player == null || !playerManager.TryGetCurrentConnectedPeer(player.ControllerId, out var peer)) return false;

        network.Send(peer, message);
        return true;
    }

    private static NetPeer PeerOf(object sender)
    {
        // A local publish has no peer to reply to, only a received message does.
        if (!(sender is NetPeer peer))
            throw new ArgumentException($"{nameof(sender)} must be the Who of a message received from the network.", nameof(sender));

        return peer;
    }
}
