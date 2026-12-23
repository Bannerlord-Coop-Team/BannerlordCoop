using Common;
using Coop.Api.Messaging;
using Common.Network;
using Common.Network.Coalescing;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Party.Messages;
using GameInterface.Services.TroopRosters.Messages;
using LiteNetLib;
using System;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;

namespace GameInterface.Services.Party.Handlers;

internal sealed class SettlementRosterXpHandler : IHandler
{
    internal const string WaitingForXpMessage = "Waiting for the server to update troop XP.";

    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;
    private readonly INetwork network;
    private readonly ISendCoalescer sendCoalescer;
    private PendingXpRequest pending;

    public SettlementRosterXpHandler(
        IMessageBroker messageBroker,
        IObjectManager objectManager,
        INetwork network,
        ISendCoalescer sendCoalescer = null)
    {
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;
        this.network = network;
        this.sendCoalescer = sendCoalescer;
        messageBroker.Subscribe<NetworkRequestSettlementRosterXp>(Handle_NetworkRequestSettlementRosterXp);
        messageBroker.Subscribe<NetworkSettlementRosterXpReady>(Handle_NetworkSettlementRosterXpReady);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<NetworkRequestSettlementRosterXp>(Handle_NetworkRequestSettlementRosterXp);
        messageBroker.Unsubscribe<NetworkSettlementRosterXpReady>(Handle_NetworkSettlementRosterXpReady);
    }

    internal void RequestRosterXp(PartyScreenLogic screen, TroopRoster roster)
    {
        if (!objectManager.TryGetHandleWithLogging(roster, out var rosterId)) return;

        pending = new PendingXpRequest(screen);
        network.SendAll(new NetworkRequestSettlementRosterXp(rosterId, pending.RequestId));
    }

    internal bool IsWaitingForRosterXp(PartyScreenLogic screen)
        => pending != null && ReferenceEquals(pending.Screen, screen);

    internal void NotifyRosterXpWait(PartyScreenLogic screen)
    {
        if (!IsWaitingForRosterXp(screen) || pending.Notified) return;

        pending.Notified = true;
        messageBroker.Publish(this, new SendInformationMessage(WaitingForXpMessage));
    }

    private void Handle_NetworkRequestSettlementRosterXp(MessagePayload<NetworkRequestSettlementRosterXp> obj)
    {
        var request = obj.What;
        if (obj.Who is not NetPeer peer) return;

        GameThread.RunSafe(() =>
        {
            try
            {
                SendRosterXp(peer, request.RosterId);
            }
            finally
            {
                // Even a missing or empty roster needs a reply so the client can re-enable Done.
                network.Send(peer, new NetworkSettlementRosterXpReady(request.RequestId));
            }
        }, context: nameof(NetworkRequestSettlementRosterXp));
    }

    private void SendRosterXp(NetPeer peer, uint rosterId)
    {
        if (!objectManager.TryGetObjectWithLogging<TroopRoster>(rosterId, out var roster)) return;

        // Earlier count changes can carry xp. Send their deltas before the absolute values.
        sendCoalescer?.FlushInstance(rosterId, network);
        for (int i = 0; i < roster.Count; i++)
        {
            var element = roster.GetElementCopyAtIndex(i);
            if (element.Character.IsHero) continue;
            if (!objectManager.TryGetHandleWithLogging(element.Character, out var characterId)) continue;

            network.Send(peer, new NetworkTroopRosterElementBatch(rosterId, characterId,
                new[] { TroopRosterElementOperation.SetXp(element.Xp) }));
        }
    }

    private void Handle_NetworkSettlementRosterXpReady(MessagePayload<NetworkSettlementRosterXpReady> obj)
    {
        var requestId = obj.What.RequestId;
        // This runs after the roster batches, even if one of their game-thread actions threw.
        GameThread.RunSafe(() =>
        {
            if (requestId != pending?.RequestId) return;

            var screen = pending.Screen;
            pending = null;
            PartyScreenRosterRefresher.RefreshDoneButton(screen);
        }, context: nameof(NetworkSettlementRosterXpReady));
    }

    private sealed class PendingXpRequest
    {
        public readonly Guid RequestId = Guid.NewGuid();
        public readonly PartyScreenLogic Screen;
        public bool Notified;

        public PendingXpRequest(PartyScreenLogic screen)
        {
            Screen = screen;
        }
    }
}
