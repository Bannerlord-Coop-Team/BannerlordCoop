using Common;
using Coop.Api;
using Coop.Api.Messaging;
using Coop.Core.Server.Connections.Messages;
using GameInterface.Services.Players;
using LiteNetLib;

namespace Coop.Core.Server.Services.Players.Handlers;

/// <summary>Tells coop addons that a player finished joining, with <see cref="PlayerJoined"/>.</summary>
internal sealed class PlayerJoinedServerHandler : IHandler
{
    private readonly IMessageBroker messageBroker;
    private readonly IPlayerManager playerManager;

    public PlayerJoinedServerHandler(IMessageBroker messageBroker, IPlayerManager playerManager)
    {
        this.messageBroker = messageBroker;
        this.playerManager = playerManager;
        messageBroker.Subscribe<PlayerCampaignSynchronized>(Handle);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<PlayerCampaignSynchronized>(Handle);
    }

    private void Handle(MessagePayload<PlayerCampaignSynchronized> payload)
    {
        var peer = payload.What.PlayerId;

        // Queued even on the game thread, so it runs after the join finishes and the player's party is back on the map.
        GameThread.EnqueueSafe(() =>
        {
            // LiteNetLib marks a dropped peer disconnected before the poller clears its binding.
            if (peer.ConnectionState != ConnectionState.Connected) return;
            // PlayerPartyVisibilityHandler logs a peer without a player.
            if (!playerManager.TryGetCurrentPlayer(peer, out var player)) return;

            // The peer is the source, so an addon can reply to it with ICoopNetwork.SendTo.
            messageBroker.Publish(peer, new PlayerJoined(player.HeroId));
        });
    }
}
