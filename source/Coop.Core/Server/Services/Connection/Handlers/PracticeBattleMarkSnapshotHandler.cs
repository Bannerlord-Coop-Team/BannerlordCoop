using Common;
using Coop.Api.Messaging;
using Coop.Core.Server.Connections.Messages;
using GameInterface.Services.MapEvents.Interfaces;
using GameInterface.Services.Players;
using LiteNetLib;

namespace Coop.Core.Server.Services.Connection.Handlers;

/// <summary>[Server] Sends a player who finished their catch-up the marks of the running practice battles.</summary>
internal class PracticeBattleMarkSnapshotHandler : IHandler
{
    private readonly IMessageBroker messageBroker;
    private readonly IPlayerManager playerManager;
    private readonly IPracticeBattleMarkInterface practiceBattleMarkInterface;

    public PracticeBattleMarkSnapshotHandler(
        IMessageBroker messageBroker,
        IPlayerManager playerManager,
        IPracticeBattleMarkInterface practiceBattleMarkInterface)
    {
        this.messageBroker = messageBroker;
        this.playerManager = playerManager;
        this.practiceBattleMarkInterface = practiceBattleMarkInterface;

        messageBroker.Subscribe<PlayerCampaignSynchronized>(Handle_PlayerCampaignSynchronized);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<PlayerCampaignSynchronized>(Handle_PlayerCampaignSynchronized);
    }

    private void Handle_PlayerCampaignSynchronized(MessagePayload<PlayerCampaignSynchronized> payload)
    {
        var peer = payload.What.PlayerId;

        GameThread.RunSafe(() =>
        {
            // LiteNetLib marks a dropped peer disconnected before the poller clears its binding.
            if (peer.ConnectionState != ConnectionState.Connected) return;
            if (!playerManager.TryGetCurrentPlayer(peer, out _)) return;

            practiceBattleMarkInterface.SendMarks(peer);
        }, context: nameof(Handle_PlayerCampaignSynchronized));
    }
}
