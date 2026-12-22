using Coop.Api.Messaging;
using Common.Network;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.Players.Data;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.Players.Interfaces;

/// <summary>
/// Server-only: sends messages to the clients of connected players.
/// </summary>
public interface IPlayerMessageInterface : IGameAbstraction
{
    /// <summary>
    /// Shows an information message to the player controlling <paramref name="playerHero"/>.
    /// </summary>
    void SendInformationMessageToHero(Hero playerHero, string message);

    /// <summary>
    /// Sends <paramref name="message"/> to <paramref name="player"/>'s client while they are connected.
    /// </summary>
    void Send(Player player, IMessage message);

    void Send(IEnumerable<Player> players, IMessage message);
}

public class PlayerMessageInterface : IPlayerMessageInterface
{
    private readonly INetwork network;
    private readonly IPlayerManager playerManager;

    public PlayerMessageInterface(INetwork network, IPlayerManager playerManager)
    {
        this.network = network;
        this.playerManager = playerManager;
    }

    public void SendInformationMessageToHero(Hero playerHero, string message)
    {
        if (!PlayerManager.TryGetControlledObjectInfo(playerHero, out var controller)) return;
        if (!playerManager.TryGetPeer(controller.ObjectControllerId, out var peer)) return;

        network.Send(peer, new SendInformationMessage(message));
    }

    public void Send(Player player, IMessage message)
    {
        if (!playerManager.TryGetPeer(player.ControllerId, out var peer)) return;

        network.Send(peer, message);
    }

    public void Send(IEnumerable<Player> players, IMessage message)
    {
        foreach (var player in players)
        {
            Send(player, message);
        }
    }
}
