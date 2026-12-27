using Common;
using Coop.Api.Messaging;
using Common.Network;
using GameInterface.Services.Entity;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players.Data;
using GameInterface.Services.Players.Messages;
using LiteNetLib;
using Serilog;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.Players;

/// <summary>
/// Keeps track & managers all players on the server/client. 
/// </summary>
public interface IPlayerManager
{
    IReadOnlyCollection<Player> Players { get; }

    /// <summary>Adds a new registration; use <see cref="ReplacePlayer"/> to swap the current one.
    /// The server also refuses to register a hero or party another player controls.</summary>
    /// <returns>True if the registry accepted the player.</returns>
    bool AddPlayer(Player player);
    /// <summary>Swaps a registration for its replacement.</summary>
    /// <returns>false if <paramref name="registeredPlayer"/> is no longer the current registration, or on the server if
    /// another registered player holds the replacement's hero or party</returns>
    bool ReplacePlayer(Player registeredPlayer, Player replacementPlayer);
    bool TryGetPlayer(string controllerId, out Player player);

    /// <summary>Resolves the Player registered with the given hero id.</summary>
    bool TryGetPlayerByHeroId(string heroId, out Player player);

    /// <summary>True while <paramref name="player"/> is still its controller's registration, not removed or replaced.</summary>
    bool IsCurrentRegistration(Player player);

    /// <summary>
    /// Checks whether the given game object (hero, party, clan) belongs to a registered player.
    /// </summary>
    /// <param name="obj">The game object to look up</param>
    /// <returns>true if the object is player controlled</returns>
    bool Contains(object obj);

    /// <summary>Associates a connected peer with its controller's current registration.</summary>
    /// <returns>Whether the peer was bound to the specified registration.</returns>
    bool TrySetPeer(Player player, NetPeer peer);

    /// <summary>
    /// Resolves the currently associated peer for a registered controller.
    /// </summary>
    bool TryGetPeer(string controllerId, out NetPeer peer);

    /// <summary>
    /// Detaches a peer and returns its former registration, or null if it was unbound.
    /// </summary>
    Player ClearPeer(NetPeer peer);

    /// <summary>
    /// Deletes a player's registration entirely: the Player entry, every peer link, and the
    /// controlled-object markers on its hero/party/clan. The game objects themselves are
    /// untouched. Used when a player's character is deleted; afterwards a rejoin with the same
    /// controller id goes through character creation again.
    /// </summary>
    /// <param name="player">The player to delete from the registry</param>
    /// <returns>true if the player was registered and is now removed</returns>
    bool RemovePlayer(Player player);

    /// <summary>
    /// Resolves any peer bound to a player, superseded ones too; use <see cref="TryGetCurrentPlayer(NetPeer, out Player)"/> to authorize requests.
    /// </summary>
    bool TryGetPlayer(NetPeer peer, out Player player);

    /// <summary>
    /// Resolves the controller a peer currently stands for; a stale peer of a player that reconnected stands for nobody.
    /// </summary>
    bool TryGetCurrentController(NetPeer peer, out string controllerId);

    /// <summary>Resolves a peer's current registration for authorizing requests on the game thread.
    /// Returns false for a superseded peer.</summary>
    bool TryGetCurrentPlayer(NetPeer peer, out Player player);

    /// <summary>
    /// Resolves the Player controlling the given hero.
    /// </summary>
    bool TryGetPlayer(Hero hero, out Player player);

    /// <summary>
    /// Resolves the Player controlling the given party.
    /// </summary>
    bool TryGetPlayer(MobileParty mobileParty, out Player player);

    /// <summary>
    /// Resolves every player whose party is on the given map event side, with its hero and party.
    /// </summary>
    IEnumerable<(Player Player, Hero Hero, MobileParty Party)> GetPlayersOnSide(MapEventSide side);

    /// <summary>
    /// Checks whether a message sender is the peer controlling the given hero, logging a warning
    /// when it isn't, so a handler can ignore a request made for another player's hero.
    /// </summary>
    bool IsSenderControllingHero(object sender, string heroId);

    /// <summary>
    /// Checks whether a message sender is the peer controlling the given party, logging a warning
    /// when it isn't, so a handler can ignore a request made with a stale or wrong party id.
    /// </summary>
    bool IsSenderControllingParty(object sender, string mobilePartyId);

    /// <summary>
    /// Resolves the player who sent a message and their party, but only when that party is the named one and fights in the
    /// battle. Reads the object registry, so call it on the game thread.
    /// </summary>
    bool TryGetSenderPartyInBattle(object sender, string mobilePartyId, MapEvent mapEvent, out Player player, out MobileParty party);

    /// <summary>
    /// Resolves the hero controlled by the peer that sent a message, so a handler can check what
    /// that player may do. Reads the object registry, so call it on the game thread.
    /// </summary>
    bool TryGetSenderHero(object sender, out Hero hero);

    /// <summary>Checks whether this registration has a current connected peer.</summary>
    bool IsConnected(Player player);

    /// <summary>
    /// Checks whether any connected player's current clan matches <paramref name="clanMatches"/>. Reads the object
    /// registry, so call it on the game thread.
    /// </summary>
    bool HasConnectedPlayer(Func<Clan, bool> clanMatches);

    /// <summary>Gets the controller's current peer only while that peer is connected.</summary>
    bool TryGetCurrentConnectedPeer(string controllerId, out NetPeer peer);

    /// <summary>Gets the connected peer of the player whose hero is <paramref name="heroId"/>.</summary>
    bool TryGetConnectedPeerByHeroId(string heroId, out NetPeer peer);

    /// <summary>
    /// Checks whether the given mobileParty's owner is disconnected.
    /// </summary>
    bool IsOwnerOfPartyDisconnected(MobileParty party);

    /// <summary>
    /// Checks whether the given hero's owner is disconnected.
    /// </summary>
    bool IsOwnerOfHeroDisconnected(Hero hero);
}

/// <inheritdoc cref="IPlayerManager"/>
public class PlayerManager : IPlayerManager
{
    // Key is controlled entity, value is control info
    private static readonly ConditionalWeakTable<object, ControlledObjectInfo> PlayerObjects = new();
    private readonly ILogger logger;
    private readonly IObjectManager objectManager;
    private readonly IControllerIdProvider controllerIdProvider;
    private readonly IMessageBroker messageBroker;
    private readonly ConcurrentDictionary<NetPeer, Player> peerToPlayer = new(ReferenceComparer<NetPeer>.Instance);
    private readonly Dictionary<string, NetPeer> controllerToPeer = new();

    // Guards _players, controllerToPeer, the hero/party hold check, and PlayerObjects marker writes/removals:
    // registrations mutate on the game thread (e.g. a player deletion) while join handlers read them on the network thread.
    private readonly object registrySync = new();

    public IReadOnlyCollection<Player> Players
    {
        get
        {
            lock (registrySync)
            {
                return _players.Values.ToArray();
            }
        }
    }

    // Keyed by controller id so a controller can only ever resolve to one player. Player has no
    // value equality, so a set of instances happily accepted a second registration for a
    // controller that already had one: a registration whose hero no longer existed sent its owner
    // back through character creation, the created character registered the same controller
    // again, and every later lookup for it threw inside a message handler — killing the join with
    // no reply and leaving that client on the validation screen until its deadline expired.
    private readonly Dictionary<string, Player> _players = new Dictionary<string, Player>();

    public PlayerManager(
        ILogger logger,
        IObjectManager objectManager,
        IControllerIdProvider controllerIdProvider,
        IMessageBroker messageBroker)
    {
        this.logger = logger;
        this.objectManager = objectManager;
        this.controllerIdProvider = controllerIdProvider;
        this.messageBroker = messageBroker;
    }

    /// <inheritdoc cref="IPlayerManager.AddPlayer(Player)"/>
    public bool AddPlayer(Player player)
    {
        if (player == null) return false;

        if (string.IsNullOrEmpty(player.ControllerId))
        {
            logger.Error("Refusing to register a player with no controller id (hero {HeroId})", player.HeroId);
            return false;
        }

        lock (registrySync)
        {
            if (_players.TryGetValue(player.ControllerId, out var registered))
            {
                // Keep the existing registration rather than replacing it silently: the caller
                // owns that decision, and the join flow already deregisters a dead registration
                // before creating a replacement. Reaching this means an unexpected double-add, or
                // a save written before this fix that carries two entries for one controller.
                if (!ReferenceEquals(registered, player))
                    logger.Error(
                        "Controller {ControllerId} is already registered to hero {RegisteredHeroId}; " +
                        "refusing to also register hero {HeroId}",
                        player.ControllerId, registered.HeroId, player.HeroId);

                return false;
            }

            if (RefusesHeroOrPartyHeldByAnotherPlayer(player)) return false;

            _players.Add(player.ControllerId, player);

            // Add player objects for IsPlayer extension (i.e. MobilePartyExtensions). Marked under the
            // lock so a second registration can't pass the hold check before these markers exist.
            AddPlayerObject<MobileParty>(player.ControllerId, player.MobilePartyId);
            AddPlayerObject<Hero>(player.ControllerId, player.HeroId);
            AddPlayerObject<Clan>(player.ControllerId, player.OriginalClanId ?? player.ClanId);
        }

        return true;
    }

    public bool ReplacePlayer(Player registeredPlayer, Player replacementPlayer)
    {
        if (registeredPlayer == null || replacementPlayer == null ||
            string.IsNullOrEmpty(registeredPlayer.ControllerId) ||
            registeredPlayer.ControllerId != replacementPlayer.ControllerId)
            return false;

        lock (registrySync)
        {
            if (!IsCurrentRegistration(registeredPlayer)) return false;

            if (RefusesHeroOrPartyHeldByAnotherPlayer(replacementPlayer)) return false;

            replacementPlayer.CopyMetadataFrom(registeredPlayer);
            if (ModInformation.IsServer && replacementPlayer.HeroId == registeredPlayer.HeroId)
                replacementPlayer.CrimeRatings = registeredPlayer.CrimeRatings;
            _players[registeredPlayer.ControllerId] = replacementPlayer;

            foreach (var peer in peerToPlayer
                .Where(kvp => ReferenceEquals(kvp.Value, registeredPlayer))
                .Select(kvp => kvp.Key).ToArray())
            {
                peerToPlayer[peer] = replacementPlayer;
            }

            ReplacePlayerObject<MobileParty>(registeredPlayer.ControllerId, registeredPlayer.MobilePartyId, replacementPlayer.MobilePartyId);
            ReplacePlayerObject<Hero>(registeredPlayer.ControllerId, registeredPlayer.HeroId, replacementPlayer.HeroId);
            ReplacePlayerObject<Clan>(registeredPlayer.ControllerId,
                registeredPlayer.OriginalClanId ?? registeredPlayer.ClanId,
                replacementPlayer.OriginalClanId ?? replacementPlayer.ClanId);
        }

        return true;
    }

    // Two controllers on one hero or party would both pass every sender check, so the server refuses it; clients mirror
    // the server's registry. The clan is left out because a player can keep another player's clan as its original clan.
    // Call under registrySync, so the hold check and the marker write are one step. Logs the refusal.
    private bool RefusesHeroOrPartyHeldByAnotherPlayer(Player player)
    {
        if (ModInformation.IsClient) return false;

        bool held = IsHeldByAnotherPlayer<Hero>(player.ControllerId, player.HeroId) ||
            IsHeldByAnotherPlayer<MobileParty>(player.ControllerId, player.MobilePartyId);
        if (held)
        {
            logger.Error(
                "Refusing to register hero {HeroId} with party {PartyId}: another registered player already controls it",
                player.HeroId, player.MobilePartyId);
        }

        return held;
    }

    private bool IsHeldByAnotherPlayer<T>(string controllerId, string networkId)
    {
        return !string.IsNullOrEmpty(networkId) &&
            objectManager.TryGetObject<T>(networkId, out var obj) &&
            TryGetRegisteredMarker(obj, out var control) &&
            control.ObjectControllerId != controllerId;
    }

    private bool TryGetRegisteredMarker(object obj, out ControlledObjectInfo control)
    {
        return PlayerObjects.TryGetValue(obj, out control) && _players.ContainsKey(control.ObjectControllerId);
    }

    private void ReplacePlayerObject<T>(string controllerId, string oldId, string newId)
    {
        if (oldId == newId) return;

        RemovePlayerObject<T>(controllerId, oldId);
        AddPlayerObject<T>(controllerId, newId);
    }

    private void AddPlayerObject<T>(string controllerId, string networkId)
    {
        // Not every player has every object (e.g. no clan yet)
        if (string.IsNullOrEmpty(networkId))
            return;

        if (!objectManager.TryGetObjectWithLogging<T>(networkId, out var obj))
            return;

        if (TryGetRegisteredMarker(obj, out _))
        {
            logger.Error("{objType} was already added to {field}", obj.GetType(), nameof(PlayerObjects));
            return;
        }

        // Clear any marker left by a removed controller before adding the new owner.
        PlayerObjects.Remove(obj);
        PlayerObjects.Add(obj, new ControlledObjectInfo(controllerId, controllerIdProvider));

        if (obj is MobileParty mobileParty)
        {
            InvalidatePlayerPartySpeedCache(mobileParty);
        }

        if (obj is Hero hero)
        {
            InvalidatePlayerCaravanCaches(hero);
        }
    }

    private void InvalidatePlayerPartySpeedCache(MobileParty mobileParty)
    {
        GameThread.RunSafe(() =>
        {
            mobileParty._partyPureSpeedLastCheckVersion = -1;
        }, context: nameof(PlayerManager));
    }

    private void InvalidatePlayerCaravanCaches(Hero hero)
    {
        GameThread.RunSafe(() =>
        {
            if (hero.OwnedCaravans == null) return;

            foreach (var ownedCaravan in hero.OwnedCaravans)
            {
                ownedCaravan.Party._partyMemberSizeLastCheckVersion = -1;
                ownedCaravan.Party.MobileParty._partyPureSpeedLastCheckVersion = -1;
            }
        }, context: nameof(PlayerManager));
    }

    public bool TryGetPlayer(string controllerId, out Player player)
    {
        player = null;

        if (string.IsNullOrEmpty(controllerId)) return false;

        lock (registrySync)
        {
            return _players.TryGetValue(controllerId, out player);
        }
    }

    public bool IsCurrentRegistration(Player player) =>
        TryGetPlayer(player.ControllerId, out var registered) && ReferenceEquals(registered, player);

    /// <inheritdoc cref="IPlayerManager.Contains(object)"/>
    public bool Contains(object obj)
    {
        return obj != null && TryGetControlledObjectInfo(obj, out _);
    }

    public static bool TryGetControlledObjectInfo(object obj, out ControlledObjectInfo info)
    {
        // A coop clan can outlive its original player's registration after succession.
        if (obj is Clan clan && clan.Leader != null && PlayerObjects.TryGetValue(clan.Leader, out info)) return true;
        return PlayerObjects.TryGetValue(obj, out info);
    }

    public bool TrySetPeer(Player player, NetPeer peer)
    {
        lock (registrySync)
        {
            // Disconnect removes the binding under this same lock. If it ran first, the peer can no longer bind.
            if (!IsCurrentRegistration(player) || peer.ConnectionState != ConnectionState.Connected) return false;

            peerToPlayer[peer] = player;
            controllerToPeer[player.ControllerId] = peer;
        }

        return true;
    }

    public bool TryGetPeer(string controllerId, out NetPeer peer)
    {
        lock (registrySync)
        {
            return controllerToPeer.TryGetValue(controllerId, out peer);
        }
    }

    public Player ClearPeer(NetPeer peer)
    {
        lock (registrySync)
        {
            if (!peerToPlayer.TryRemove(peer, out var player)) return null;

            if (controllerToPeer.TryGetValue(player.ControllerId, out var currentPeer) &&
                ReferenceEquals(currentPeer, peer))
                controllerToPeer.Remove(player.ControllerId);

            return player;
        }
    }

    /// <inheritdoc cref="IPlayerManager.RemovePlayer(Player)"/>
    public bool RemovePlayer(Player player)
    {
        if (player == null || string.IsNullOrEmpty(player.ControllerId)) return false;

        lock (registrySync)
        {
            // Match the instance, not just the controller id: a caller holding a superseded
            // Player must not deregister whoever currently holds that controller.
            if (!IsCurrentRegistration(player)) return false;

            _players.Remove(player.ControllerId);
            controllerToPeer.Remove(player.ControllerId);

            // A rejoin adds a fresh peer link without clearing the old one, so sweep every peer
            // still mapped to this player, not just the current one.
            foreach (var stalePeer in peerToPlayer
                         .Where(kvp => ReferenceEquals(kvp.Value, player))
                         .Select(kvp => kvp.Key).ToArray())
            {
                peerToPlayer.TryRemove(stalePeer, out _);
            }

            RemovePlayerObject<MobileParty>(player.ControllerId, player.MobilePartyId);
            RemovePlayerObject<Hero>(player.ControllerId, player.HeroId);
            RemovePlayerObject<Clan>(player.ControllerId, player.OriginalClanId ?? player.ClanId);
        }

        messageBroker.Publish(this, new PlayerRegistrationRemoved(player.ControllerId, player.CharacterObjectId));
        return true;
    }

    private void RemovePlayerObject<T>(string controllerId, string networkId)
    {
        if (string.IsNullOrEmpty(networkId)) return;

        // The object may already be gone (e.g. a destroyed party); nothing to unmark then.
        if (!objectManager.TryGetObject<T>(networkId, out var obj)) return;

        // A client can keep a registration for an object another player holds, so only unmark this controller's.
        if (!PlayerObjects.TryGetValue(obj, out var control) || control.ObjectControllerId != controllerId) return;

        PlayerObjects.Remove(obj);

        if (obj is MobileParty mobileParty)
        {
            InvalidatePlayerPartySpeedCache(mobileParty);
        }
    }

    public bool TryGetPlayer(NetPeer peer, out Player player)
    {
        return peerToPlayer.TryGetValue(peer, out player);
    }

    public bool TryGetCurrentController(NetPeer peer, out string controllerId)
    {
        if (TryGetCurrentPlayer(peer, out var player))
        {
            controllerId = player.ControllerId;
            return true;
        }

        controllerId = null;
        return false;
    }

    public bool TryGetCurrentPlayer(NetPeer peer, out Player player)
    {
        player = null;
        if (peer == null) return false;

        lock (registrySync)
        {
            if (!peerToPlayer.TryGetValue(peer, out var boundPlayer) ||
                !controllerToPeer.TryGetValue(boundPlayer.ControllerId, out var currentPeer) ||
                !ReferenceEquals(currentPeer, peer))
                return false;

            // The registry entry is the source of truth, and it also fails once the controller is no longer registered
            return _players.TryGetValue(boundPlayer.ControllerId, out player);
        }
    }

    /// <inheritdoc cref="IPlayerManager.TryGetPlayerByHeroId(string, out Player)"/>
    public bool TryGetPlayerByHeroId(string heroId, out Player player)
    {
        player = Players.FirstOrDefault(registered => registered.HeroId == heroId);
        return player != null;
    }

    public bool TryGetPlayer(Hero hero, out Player player)
    {
        player = null;
        return hero != null && TryGetControlledObjectInfo(hero, out var control)
            && TryGetPlayer(control.ObjectControllerId, out player);
    }

    /// <inheritdoc cref="IPlayerManager.TryGetPlayer(MobileParty, out Player)"/>
    public bool TryGetPlayer(MobileParty mobileParty, out Player player)
    {
        player = null;
        return mobileParty != null && TryGetControlledObjectInfo(mobileParty, out var control)
            && TryGetPlayer(control.ObjectControllerId, out player);
    }

    /// <inheritdoc cref="IPlayerManager.GetPlayersOnSide(MapEventSide)"/>
    public IEnumerable<(Player Player, Hero Hero, MobileParty Party)> GetPlayersOnSide(MapEventSide side)
    {
        foreach (var player in Players)
        {
            if (objectManager.TryGetObject<Hero>(player.HeroId, out var hero) &&
                objectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var party) &&
                party.Party.MapEventSide == side)
                yield return (player, hero, party);
        }
    }

    public bool IsSenderControllingHero(object sender, string heroId)
    {
        if (sender is NetPeer peer && TryGetCurrentPlayer(peer, out var player) && player.HeroId == heroId) return true;

        logger.Warning("Ignoring a request for hero {HeroId} from a peer that does not control it", heroId);
        return false;
    }

    public bool IsSenderControllingParty(object sender, string mobilePartyId)
    {
        var peer = sender as NetPeer;
        if (!string.IsNullOrEmpty(mobilePartyId) && TryGetCurrentPlayer(peer, out var player) &&
            player.MobilePartyId == mobilePartyId) return true;

        logger.Warning("Ignoring a request for party {PartyId} from peer {PeerId}, which does not control it", mobilePartyId, peer?.Id);
        return false;
    }

    public bool TryGetSenderPartyInBattle(object sender, string mobilePartyId, MapEvent mapEvent, out Player player, out MobileParty party)
    {
        party = null;
        return TryGetCurrentPlayer(sender as NetPeer, out player) &&
            player.MobilePartyId == mobilePartyId &&
            objectManager.TryGetObject(mobilePartyId, out party) &&
            mapEvent.FindMapEventParty(party.Party) != null;
    }

    public bool TryGetSenderHero(object sender, out Hero hero)
    {
        hero = null;
        return sender is NetPeer peer && TryGetCurrentPlayer(peer, out var player) &&
            objectManager.TryGetObjectWithLogging(player.HeroId, out hero);
    }

    public bool IsConnected(Player player)
    {
        lock (registrySync)
        {
            return IsCurrentRegistration(player) && TryGetConnectedPeerUnderLock(player.ControllerId, out _);
        }
    }

    public bool HasConnectedPlayer(Func<Clan, bool> clanMatches)
    {
        foreach (Player player in Players)
        {
            if (!IsConnected(player)) continue;

            Clan clan = GetCurrentClan(player);
            if (clan != null && clanMatches(clan)) return true;
        }

        return false;
    }

    // Player.ClanId can lag a coop clan join until the next reconnect or save, so the hero's clan comes first.
    private Clan GetCurrentClan(Player player)
    {
        if (objectManager.TryGetObject(player.HeroId, out Hero hero) && hero.Clan != null) return hero.Clan;

        return objectManager.TryGetObject(player.ClanId, out Clan clan) ? clan : null;
    }

    public bool TryGetCurrentConnectedPeer(string controllerId, out NetPeer peer)
    {
        lock (registrySync)
        {
            return TryGetConnectedPeerUnderLock(controllerId, out peer);
        }
    }

    public bool TryGetConnectedPeerByHeroId(string heroId, out NetPeer peer)
    {
        peer = null;
        return TryGetPlayerByHeroId(heroId, out var player) && TryGetCurrentConnectedPeer(player.ControllerId, out peer);
    }

    private bool TryGetConnectedPeerUnderLock(string controllerId, out NetPeer peer)
    {
        if (controllerToPeer.TryGetValue(controllerId, out peer) &&
            peer.ConnectionState == ConnectionState.Connected)
            return true;

        peer = null;
        return false;
    }

    public bool IsOwnerOfPartyDisconnected(MobileParty party) =>
        Players.Any(player =>
            !IsConnected(player) &&
            objectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var playerParty) &&
            ReferenceEquals(playerParty, party));

    public bool IsOwnerOfHeroDisconnected(Hero hero) =>
        Players.Any(player =>
            !IsConnected(player) &&
            objectManager.TryGetObject<Hero>(player.HeroId, out var playerHero) &&
            ReferenceEquals(playerHero, hero));
}

public class ControlledObjectInfo
{
    public readonly string ObjectControllerId;
    public readonly IControllerIdProvider ControllerIdProvider;

    public ControlledObjectInfo(string controllerId, IControllerIdProvider controllerIdProvider)
    {
        ObjectControllerId = controllerId;
        ControllerIdProvider = controllerIdProvider;
    }

    public bool IsControlled => ObjectControllerId == ControllerIdProvider.ControllerId;
}
