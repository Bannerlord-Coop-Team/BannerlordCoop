using Common;
using Common.Logging;
using Common.Messaging;
using Common.Network;
using Common.Network.Messages;
using Coop.Core.Server.Connections.Messages;
using GameInterface.Services.Chat;
using GameInterface.Services.Chat.Messages;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using LiteNetLib;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace Coop.Core.Server.Services.Chat.Handlers;

/// <summary>Routes co-op chat from registered players to the recipients of each channel.</summary>
internal sealed class ServerChatHandler : IHandler
{
    private const float VicinityRange = 20f;
    private static readonly ILogger Logger = LogManager.GetLogger<ServerChatHandler>();

    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IPlayerManager playerManager;
    private readonly IChatPlayerNameResolver playerNameResolver;
    private readonly IChatFactionMembership factionMembership;
    private readonly IObjectManager objectManager;

    public ServerChatHandler(
        IMessageBroker messageBroker,
        INetwork network,
        IPlayerManager playerManager,
        IChatPlayerNameResolver playerNameResolver,
        IChatFactionMembership factionMembership,
        IObjectManager objectManager)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.playerManager = playerManager;
        this.playerNameResolver = playerNameResolver;
        this.factionMembership = factionMembership;
        this.objectManager = objectManager;

        messageBroker.Subscribe<NetworkSendChatMessage>(HandleChatMessage);
        messageBroker.Subscribe<NetworkRequestChatParticipants>(HandleParticipantRequest);
        messageBroker.Subscribe<PlayerCampaignSynchronized>(HandlePlayerCampaignSynchronized);
        messageBroker.Subscribe<PlayerDisconnected>(HandlePlayerDisconnected);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<NetworkSendChatMessage>(HandleChatMessage);
        messageBroker.Unsubscribe<NetworkRequestChatParticipants>(HandleParticipantRequest);
        messageBroker.Unsubscribe<PlayerCampaignSynchronized>(HandlePlayerCampaignSynchronized);
        messageBroker.Unsubscribe<PlayerDisconnected>(HandlePlayerDisconnected);
    }

    private void HandleChatMessage(MessagePayload<NetworkSendChatMessage> payload)
    {
        if (payload.Who is not NetPeer peer)
        {
            Logger.Warning("Ignoring chat message without an originating peer");
            return;
        }

        var request = payload.What;
        GameThread.RunSafe(
            () => RouteMessage(peer, request),
            context: nameof(ServerChatHandler));
    }

    private void HandleParticipantRequest(MessagePayload<NetworkRequestChatParticipants> payload)
    {
        if (payload.Who is not NetPeer peer)
        {
            Logger.Warning("Ignoring chat participant request without an originating peer");
            return;
        }

        GameThread.RunSafe(
            () => SendParticipants(peer),
            context: nameof(ServerChatHandler));
    }

    internal void SendParticipants(NetPeer peer)
    {
        if (!playerManager.TryGetPlayer(peer, out _))
        {
            Logger.Warning("Ignoring chat participant request from unregistered peer {PeerId}", peer.Id);
            return;
        }

        network.SendImmediate(peer, new NetworkChatParticipants(GetConnectedControllerIds()));
    }

    private void HandlePlayerCampaignSynchronized(MessagePayload<PlayerCampaignSynchronized> payload)
    {
        GameThread.RunSafe(BroadcastParticipants, context: nameof(ServerChatHandler));
    }

    private void HandlePlayerDisconnected(MessagePayload<PlayerDisconnected> payload)
    {
        GameThread.RunSafe(BroadcastParticipants, context: nameof(ServerChatHandler));
    }

    private void BroadcastParticipants()
    {
        network.SendAll(new NetworkChatParticipants(GetConnectedControllerIds()));
    }

    private string[] GetConnectedControllerIds()
    {
        return playerManager.Players
            .Where(playerManager.IsConnected)
            .Select(player => player.ControllerId)
            .ToArray();
    }

    internal void RouteMessage(NetPeer senderPeer, NetworkSendChatMessage request)
    {
        if (!playerManager.TryGetPlayer(senderPeer, out var sender))
        {
            Logger.Warning("Ignoring chat message from unregistered peer {PeerId}", senderPeer.Id);
            return;
        }

        if (!TryNormalizeText(request.Text, out var text, out var rejection))
        {
            SendSystemMessage(senderPeer, request.RecipientControllerId, rejection);
            return;
        }

        switch (request.Channel)
        {
            case ChatChannel.Global:
                RouteToMatchingPlayers(ChatChannel.Global, sender, text, _ => true);
                return;
            case ChatChannel.Vicinity:
                RouteToVicinity(senderPeer, sender, text);
                return;
            case ChatChannel.Clan:
                RouteToFactionGroup(
                    senderPeer,
                    sender,
                    text,
                    ChatChannel.Clan,
                    factionMembership.GetClan,
                    "You are not in a clan.");
                return;
            case ChatChannel.Kingdom:
                RouteToFactionGroup(
                    senderPeer,
                    sender,
                    text,
                    ChatChannel.Kingdom,
                    factionMembership.GetKingdom,
                    "You are not in a kingdom.");
                return;
            case ChatChannel.Direct:
                RouteDirect(senderPeer, sender, request.RecipientControllerId, text);
                return;
            default:
                SendSystemMessage(senderPeer, request.RecipientControllerId, "That chat channel is not available.");
                return;
        }
    }

    private void RouteToVicinity(NetPeer senderPeer, Player sender, string text)
    {
        if (!objectManager.TryGetObjectWithLogging<MobileParty>(sender.MobilePartyId, out var senderParty))
        {
            SendSystemMessage(senderPeer, string.Empty, "Vicinity chat requires a campaign party.");
            return;
        }

        var senderPosition = senderParty.GetPosition2D;
        RouteToMatchingPlayers(
            ChatChannel.Vicinity,
            sender,
            text,
            player => objectManager.TryGetObjectWithLogging<MobileParty>(player.MobilePartyId, out var party) &&
                senderPosition.DistanceSquared(party.GetPosition2D) <= VicinityRange * VicinityRange);
    }

    private void RouteToFactionGroup(
        NetPeer senderPeer,
        Player sender,
        string text,
        ChatChannel channel,
        Func<Player, IFaction> getGroup,
        string notMemberMessage)
    {
        var group = getGroup(sender);
        if (group == null)
        {
            SendSystemMessage(senderPeer, string.Empty, notMemberMessage);
            return;
        }

        RouteToMatchingPlayers(
            channel,
            sender,
            text,
            player => ReferenceEquals(getGroup(player), group));
    }

    private void RouteToMatchingPlayers(
        ChatChannel channel,
        Player sender,
        string text,
        Func<Player, bool> matches)
    {
        var message = new NetworkChatMessage(
            channel,
            sender.ControllerId,
            playerNameResolver.Resolve(sender),
            string.Empty,
            string.Empty,
            text);

        var sentPeers = new HashSet<NetPeer>();
        foreach (var player in playerManager.Players)
        {
            if (playerManager.TryGetPeer(player.ControllerId, out var peer) && matches(player) && sentPeers.Add(peer))
                network.SendImmediate(peer, message);
        }
    }

    private void RouteDirect(NetPeer senderPeer, Player sender, string recipientControllerId, string text)
    {
        if (string.IsNullOrWhiteSpace(recipientControllerId))
        {
            SendSystemMessage(senderPeer, string.Empty, "Choose a player before sending a direct message.");
            return;
        }

        if (string.Equals(sender.ControllerId, recipientControllerId, StringComparison.Ordinal))
        {
            SendSystemMessage(senderPeer, recipientControllerId, "You cannot send a direct message to yourself.");
            return;
        }

        if (!playerManager.TryGetPlayer(recipientControllerId, out var recipient) ||
            !playerManager.TryGetPeer(recipientControllerId, out var recipientPeer))
        {
            SendSystemMessage(senderPeer, recipientControllerId, "That player is not currently connected.");
            return;
        }

        var message = new NetworkChatMessage(
            ChatChannel.Direct,
            sender.ControllerId,
            playerNameResolver.Resolve(sender),
            recipient.ControllerId,
            playerNameResolver.Resolve(recipient),
            text);

        network.SendImmediate(senderPeer, message);
        if (!ReferenceEquals(senderPeer, recipientPeer))
            network.SendImmediate(recipientPeer, message);
    }

    private void SendSystemMessage(NetPeer peer, string recipientControllerId, string text)
    {
        string recipientName = recipientControllerId;
        if (playerManager.TryGetPlayer(recipientControllerId, out var recipient))
            recipientName = playerNameResolver.Resolve(recipient);

        network.SendImmediate(peer, new NetworkChatMessage(
            ChatChannel.System,
            string.Empty,
            "System",
            recipientControllerId ?? string.Empty,
            recipientName ?? string.Empty,
            text));
    }

    private static bool TryNormalizeText(string input, out string text, out string rejection)
    {
        text = string.Empty;
        rejection = string.Empty;

        if (string.IsNullOrWhiteSpace(input))
        {
            rejection = "Messages cannot be empty.";
            return false;
        }

        if (input.Length > ChatMessageLimits.MaxMessageLength)
        {
            rejection = $"Messages cannot exceed {ChatMessageLimits.MaxMessageLength} characters.";
            return false;
        }

        var characters = input.ToCharArray();
        for (int i = 0; i < characters.Length; i++)
        {
            if (char.IsControl(characters[i])) characters[i] = ' ';
        }

        text = new string(characters).Trim();
        if (text.Length > 0) return true;

        rejection = "Messages cannot be empty.";
        return false;
    }
}
