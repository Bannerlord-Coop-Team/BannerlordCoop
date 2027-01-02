using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using Common.Network.Messages;
using GameInterface.Localization;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.Locations.Conversations.Patches;
using GameInterface.Services.Locations.Messages.Conversation;
using GameInterface.Services.MapEvents.Messages.Conversation;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Services.Players;
using LiteNetLib;
using Serilog;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace GameInterface.Services.Locations.Conversations.Handlers;

/// <summary>Checked on the server before either participant is reserved for a conversation.</summary>
internal interface ILocationConversationRestriction
{
    bool Allows(Hero target, string controllerId);
}

/// <summary>
/// Bridges the client-side location-conversation acquire/release to the server-authoritative
/// <see cref="LocationConversationTracker"/>.
/// </summary>
/// <remarks>
/// Client: turns a <see cref="LocationConversationRequested"/> into a network request (rate-limited), starts
/// the held-back conversation on approval, and shows a busy message on denial.
/// Server: records the engagement and replies allow/deny; releases the NPC when the client reports the
/// conversation ended or disconnects.
/// </remarks>
internal class LocationConversationHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<LocationConversationHandler>();

    private static readonly TimeSpan BlockedMessageCooldown = TimeSpan.FromSeconds(5);

    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly ILocationConversationTracker tracker;
    private readonly ILocationConversationClientState clientState;
    private readonly IPlayerManager playerManager;
    private readonly IEnumerable<ILocationConversationRestriction> restrictions;
    private readonly ConcurrentDictionary<NetPeer, string> waitingPartyByInitiator = new ConcurrentDictionary<NetPeer, string>();

    private DateTime lastBlockedMessageUtc = DateTime.MinValue;

    public LocationConversationHandler(
        IMessageBroker messageBroker,
        INetwork network,
        ILocationConversationTracker tracker,
        ILocationConversationClientState clientState,
        IPlayerManager playerManager,
        IEnumerable<ILocationConversationRestriction> restrictions)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.tracker = tracker;
        this.clientState = clientState;
        this.playerManager = playerManager;
        this.restrictions = restrictions;

        messageBroker.Subscribe<LocationConversationRequested>(Handle_LocationConversationRequested);
        messageBroker.Subscribe<LocationConversationEnded>(Handle_LocationConversationEnded);
        messageBroker.Subscribe<NetworkRequestLocationConversation>(Handle_NetworkRequestLocationConversation);
        messageBroker.Subscribe<NetworkAllowLocationConversation>(Handle_NetworkAllowLocationConversation);
        messageBroker.Subscribe<NetworkLocationConversationDenied>(Handle_NetworkLocationConversationDenied);
        messageBroker.Subscribe<NetworkLocationConversationEnded>(Handle_NetworkLocationConversationEnded);
        messageBroker.Subscribe<PlayerDisconnected>(Handle_PlayerDisconnected);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<LocationConversationRequested>(Handle_LocationConversationRequested);
        messageBroker.Unsubscribe<LocationConversationEnded>(Handle_LocationConversationEnded);
        messageBroker.Unsubscribe<NetworkRequestLocationConversation>(Handle_NetworkRequestLocationConversation);
        messageBroker.Unsubscribe<NetworkAllowLocationConversation>(Handle_NetworkAllowLocationConversation);
        messageBroker.Unsubscribe<NetworkLocationConversationDenied>(Handle_NetworkLocationConversationDenied);
        messageBroker.Unsubscribe<NetworkLocationConversationEnded>(Handle_NetworkLocationConversationEnded);
        messageBroker.Unsubscribe<PlayerDisconnected>(Handle_PlayerDisconnected);

        waitingPartyByInitiator.Clear();
    }

    /// <summary>[Client] Forward the request to the server.</summary>
    private void Handle_LocationConversationRequested(MessagePayload<LocationConversationRequested> payload)
    {
        var request = payload.What;

        // The acquire patch arms a single pending request at a time and blocks re-entry until it resolves,
        // so no rate-limiting is needed here - and a cooldown could otherwise swallow a legitimate next
        // request after a fast denial, wedging all further interaction.
        // On a client, SendAll targets the server (its only connected peer).
        network.SendAll(new NetworkRequestLocationConversation(request.LocationId, request.CharacterId, request.Generation));
    }

    /// <summary>[Server] Record the engagement and reply allow, or deny when the NPC is already taken.</summary>
    private void Handle_NetworkRequestLocationConversation(MessagePayload<NetworkRequestLocationConversation> payload)
    {
        if (!ModInformation.IsServer) return;

        if (!(payload.Who is NetPeer peer))
        {
            Logger.Error("Received {Message} with no originating peer", nameof(NetworkRequestLocationConversation));
            return;
        }

        GameThread.RunSafe(() => BeginConversation(peer, payload.What), context: nameof(LocationConversationHandler));
    }

    private void BeginConversation(NetPeer peer, NetworkRequestLocationConversation request)
    {
        if (!playerManager.TryGetPlayer(peer, out var player) || string.IsNullOrEmpty(player.CharacterObjectId))
        {
            Logger.Error("Could not resolve the player character for {Message}", nameof(NetworkRequestLocationConversation));
            network.Send(peer, new NetworkLocationConversationDenied(request.Generation));
            return;
        }

        if (!tracker.ObjectManager.TryGetObjectWithLogging<CharacterObject>(request.CharacterId, out var character))
        {
            network.Send(peer, new NetworkLocationConversationDenied(request.Generation));
            return;
        }

        var target = character.HeroObject;
        if (target != null && restrictions.Any(rule => !rule.Allows(target, player.ControllerId)))
        {
            network.Send(peer, new NetworkLocationConversationDenied(request.Generation));
            return;
        }

        var engagerNpcKey = LocationConversationTracker.ComposeKey(request.LocationId, player.CharacterObjectId);
        var targetNpcKey = LocationConversationTracker.ComposeKey(request.LocationId, request.CharacterId);

        // Reserve both logical characters and, for player targets, both connected peers. Either player
        // leaving or disconnecting can then release the same session.
        NetPeer responderPeer = TryGetPlayerPeer(request.CharacterId);
        if (tracker.TryBeginEngagement(peer, responderPeer, engagerNpcKey, targetNpcKey))
        {
            network.Send(peer, new NetworkAllowLocationConversation(request.Generation));
            StartPlayerWaitingInteraction(peer, target);

            // SR-040: tell the NPC host to hold the reserved NPC still, so the initiating client's
            // conversation anchors to a stationary puppet.
            network.SendAll(new NetworkLocationNpcHold(request.LocationId, request.CharacterId));
        }
        else
        {
            network.Send(peer, new NetworkLocationConversationDenied(request.Generation));
        }
    }

    /// <summary>[Client] Server approved: start the held-back conversation on the main thread.</summary>
    private void Handle_NetworkAllowLocationConversation(MessagePayload<NetworkAllowLocationConversation> payload)
    {
        if (ModInformation.IsServer) return;

        var generation = payload.What.Generation;
        GameThread.Run(() => LocationConversationPatches.StartApprovedConversation(clientState, generation));
    }

    /// <summary>[Client] Server denied: drop the pending request and tell the player why.</summary>
    private void Handle_NetworkLocationConversationDenied(MessagePayload<NetworkLocationConversationDenied> payload)
    {
        if (ModInformation.IsServer) return;

        var generation = payload.What.Generation;
        GameThread.Run(() =>
        {
            // Only explain the refusal if this denial still matches our current pending request; a stale denial
            // (the player left and started another) neither clears the new pending nor pops a message.
            if (clientState.TryTakePending(generation, out var pending) && !pending.IsScripted)
            {
                ShowInteractionBlockedMessage();
            }
        });
    }

    /// <summary>[Client] This player's conversation ended; tell the server to release the NPC.</summary>
    private void Handle_LocationConversationEnded(MessagePayload<LocationConversationEnded> payload)
    {
        // On a client, SendAll targets the server (its only connected peer).
        network.SendAll(new NetworkLocationConversationEnded());
    }

    /// <summary>[Server] A client's conversation finished: release the NPC held for that player, if any.</summary>
    private void Handle_NetworkLocationConversationEnded(MessagePayload<NetworkLocationConversationEnded> payload)
    {
        if (!ModInformation.IsServer) return;

        if (!(payload.Who is NetPeer peer))
        {
            Logger.Error("Received {Message} with no originating peer", nameof(NetworkLocationConversationEnded));
            return;
        }

        GameThread.RunSafe(() =>
        {
            if (tracker.TryEndEngagement(peer, out var npcKey, out var engagerKey))
            {
                BroadcastNpcRelease(npcKey);
                EndPlayerWaitingInteraction(engagerKey as NetPeer);
            }
            else
            {
                EndPlayerWaitingInteraction(peer);
            }
        }, context: nameof(NetworkLocationConversationEnded));
    }

    /// <summary>[Server] A player disconnected: release the NPC held for them, if any.</summary>
    private void Handle_PlayerDisconnected(MessagePayload<PlayerDisconnected> payload)
    {
        if (!ModInformation.IsServer) return;

        var peer = payload.What.PlayerId;
        GameThread.RunSafe(() =>
        {
            if (tracker.TryEndEngagement(peer, out var npcKey, out var engagerKey))
            {
                BroadcastNpcRelease(npcKey);
                EndPlayerWaitingInteraction(engagerKey as NetPeer);
            }
            else
            {
                EndPlayerWaitingInteraction(peer);
            }
        }, context: nameof(PlayerDisconnected));
    }

    // SR-040: undo the hold the grant broadcast. The engagement key is ComposeKey's
    // "{locationId}|{characterId}"; location ids contain no pipe, so the first pipe splits it.
    private void BroadcastNpcRelease(string npcKey)
    {
        if (string.IsNullOrEmpty(npcKey)) return;

        var separatorIndex = npcKey.IndexOf('|');
        if (separatorIndex <= 0 || separatorIndex >= npcKey.Length - 1) return;

        network.SendAll(new NetworkLocationNpcReleased(
            npcKey.Substring(0, separatorIndex),
            npcKey.Substring(separatorIndex + 1)));
    }

    private NetPeer TryGetPlayerPeer(string characterId)
    {
        if (string.IsNullOrEmpty(characterId)) return null;

        foreach (var player in playerManager.Players)
        {
            if (player.CharacterObjectId != characterId) continue;
            return playerManager.TryGetPeer(player.ControllerId, out var peer) ? peer : null;
        }

        return null;
    }

    private void StartPlayerWaitingInteraction(NetPeer initiatorPeer, Hero targetHero)
    {
        if (targetHero?.IsPlayerHero() != true) return;

        var targetParty = targetHero.PartyBelongedTo?.Party;
        if (targetParty?.MobileParty?.IsPlayerParty() != true) return;
        if (!tracker.ObjectManager.TryGetId(targetParty, out var targetPartyId)) return;
        if (!waitingPartyByInitiator.TryAdd(initiatorPeer, targetPartyId)) return;

        network.SendAll(new NetworkPlayerInteractionStarted(targetPartyId, GetPlayerName(initiatorPeer), isLocationInteraction: true));
    }

    private void EndPlayerWaitingInteraction(NetPeer initiatorPeer)
    {
        if (initiatorPeer == null) return;
        if (!waitingPartyByInitiator.TryRemove(initiatorPeer, out var targetPartyId)) return;

        network.SendAll(new NetworkPlayerInteractionEnded(targetPartyId, isLocationInteraction: true));
    }

    /// <summary>The player's hero name, or null when unknown so the client shows its localized fallback.</summary>
    private string GetPlayerName(NetPeer peer)
    {
        if (!playerManager.TryGetPlayer(peer, out var player)) return null;
        if (!tracker.ObjectManager.TryGetObject<Hero>(player.HeroId, out var hero)) return null;

        return hero.Name?.ToString();
    }

    /// <summary>
    /// Shows the local player why their interaction did nothing, at most once per cooldown so a repeatedly
    /// retried click does not flood the log. Must run on the game's main thread.
    /// </summary>
    private void ShowInteractionBlockedMessage()
    {
        var now = DateTime.UtcNow;
        if (now - lastBlockedMessageUtc < BlockedMessageCooldown) return;
        lastBlockedMessageUtc = now;

        var characterBusy = new TextObject("{=str_coop_location_character_busy}You cannot talk to this character while another player is talking to them");
        InformationText.Show(characterBusy);
    }
}
