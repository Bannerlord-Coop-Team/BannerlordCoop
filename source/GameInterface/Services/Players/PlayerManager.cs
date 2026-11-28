using Common;
using GameInterface.Services.Entity;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players.Data;
using LiteNetLib;
using Serilog;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.Players;

/// <summary>
/// Keeps track & managers all players on the server/client. 
/// </summary>
public interface IPlayerManager
{
    IReadOnlyCollection<Player> Players { get; }

    /// <summary>
    /// Adds a player to the registry. A controller already registered is refused, so deregister the old one first
    /// (<see cref="RemovePlayer"/>) when replacing it. The server also refuses a registration whose hero or party
    /// another registered player already controls.
    /// </summary>
    /// <param name="player">The player to be added to the registry</param>
    /// <returns>if the player was added to the registry</returns>
    bool AddPlayer(Player player);
    /// <summary>Swaps a registration for its replacement.</summary>
    /// <returns>false if <paramref name="registeredPlayer"/> is no longer the current registration, or on the server if
    /// another registered player holds the replacement's hero or party</returns>
    bool ReplacePlayer(Player registeredPlayer, Player replacementPlayer);
    bool TryGetPlayer(string controllerId, out Player player);

    /// <summary>True while <paramref name="player"/> is still its controller's registration, not removed or replaced.</summary>
    bool IsCurrentRegistration(Player player);

    /// <summary>
    /// Checks whether the given game object (hero, party, clan) belongs to a registered player.
    /// </summary>
    /// <param name="obj">The game object to look up</param>
    /// <returns>true if the object is player controlled</returns>
    bool Contains(object obj);

    /// <summary>
    /// Associates a peer with <paramref name="player"/>, but only while it is still its controller's registration.
    /// </summary>
    /// <returns>false, binding nothing, if the registration was removed or replaced since the caller read it</returns>
    bool TrySetPeer(Player player, NetPeer peer);

    /// <summary>
    /// Resolves the currently associated peer for a registered controller.
    /// </summary>
    bool TryGetPeer(string controllerId, out NetPeer peer);

    /// <summary>
    /// Removes a peer's association, for example, on disconnect. The Player
    /// registration is untouched, only the live peer link is dropped.
    /// </summary>
    void ClearPeer(NetPeer peer);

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
    /// Resolves the Player currently bound to a peer. Rebinding a controller to a new peer drops the superseded peer
    /// immediately so stale connections cannot authorize requests.
    /// </summary>
    bool TryGetPlayer(NetPeer peer, out Player player);

    /// <summary>
    /// Resolves the controller a peer currently stands for; a stale peer of a player that reconnected stands for nobody.
    /// </summary>
    bool TryGetCurrentController(NetPeer peer, out string controllerId);

    /// <summary>
    /// Resolves the registration of the controller a peer currently stands for; a stale peer resolves nothing.
    /// Use this (not <see cref="TryGetPlayer(NetPeer, out Player)"/>) to authorize requests from a peer on the game thread.
    /// </summary>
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
    /// Resolves the hero controlled by the peer that sent a message, so a handler can check what
    /// that player may do. Reads the object registry, so call it on the game thread.
    /// </summary>
    bool TryGetSenderHero(object sender, out Hero hero);

    /// <summary>
    /// Checks whether the given player has a connected peer.
    /// </summary>
    bool IsConnected(Player player);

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
    // Keyed by peer identity rather than endpoint so a reconnecting peer never collides with a superseded instance.
    private readonly ConcurrentDictionary<NetPeer, Player> peerToPlayer = new(PeerReferenceComparer.Instance);
    private readonly Dictionary<string, NetPeer> controllerToPeer = new();

    private sealed class PeerReferenceComparer : IEqualityComparer<NetPeer>
    {
        public static readonly PeerReferenceComparer Instance = new();
        public bool Equals(NetPeer x, NetPeer y) => ReferenceEquals(x, y);
        public int GetHashCode(NetPeer obj) => RuntimeHelpers.GetHashCode(obj);
    }

    // Guards _players and controllerToPeer: registrations mutate on the game thread (e.g. a
    // player deletion) while join handlers read them on the network thread.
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

    public PlayerManager(ILogger logger, IObjectManager objectManager, IControllerIdProvider controllerIdProvider)
    {
        this.logger = logger;
        this.objectManager = objectManager;
        this.controllerIdProvider = controllerIdProvider;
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

            if (IsHeroOrPartyHeldByAnotherPlayer(player)) return false;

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

            if (IsHeroOrPartyHeldByAnotherPlayer(replacementPlayer)) return false;

            replacementPlayer.PlatformName = registeredPlayer.PlatformName;
            replacementPlayer.MapTrackedControllerIds = registeredPlayer.MapTrackedControllerIds;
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
    // Call under registrySync, so the hold check and the marker write are one step.
    private bool IsHeroOrPartyHeldByAnotherPlayer(Player player)
    {
        if (ModInformation.IsClient) return false;

        if (!IsHeldByAnotherPlayer<Hero>(player.ControllerId, player.HeroId) &&
            !IsHeldByAnotherPlayer<MobileParty>(player.ControllerId, player.MobilePartyId))
            return false;

        logger.Error(
            "Refusing to register hero {HeroId} with party {PartyId}: another registered player already controls it",
            player.HeroId, player.MobilePartyId);
        return true;
    }

    // A marker left by a controller that is no longer registered doesn't count, AddPlayerObject replaces it.
    private bool IsHeldByAnotherPlayer<T>(string controllerId, string networkId)
    {
        return !string.IsNullOrEmpty(networkId) &&
            objectManager.TryGetObject<T>(networkId, out var obj) &&
            PlayerObjects.TryGetValue(obj, out var control) &&
            control.ObjectControllerId != controllerId &&
            _players.ContainsKey(control.ObjectControllerId);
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

        // Keep a registered player's marker, but take over one whose controller is gone
        if (PlayerObjects.TryGetValue(obj, out var control))
        {
            if (_players.ContainsKey(control.ObjectControllerId))
            {
                logger.Error("{objType} was already added to {field}", obj.GetType(), nameof(PlayerObjects));
                return;
            }

            PlayerObjects.Remove(obj);
        }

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
            // Checked under the same lock as the write, so a removal or replacement can't slip in between
            if (!IsCurrentRegistration(player)) return false;

            // Drop any superseded peer immediately so queued or same-batch packets from it cannot authorize requests.
            if (controllerToPeer.TryGetValue(player.ControllerId, out var previousPeer) &&
                !ReferenceEquals(previousPeer, peer))
                peerToPlayer.TryRemove(previousPeer, out _);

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

    public void ClearPeer(NetPeer peer)
    {
        lock (registrySync)
        {
            if (!peerToPlayer.TryRemove(peer, out var player)) return;

            if (controllerToPeer.TryGetValue(player.ControllerId, out var currentPeer) &&
                ReferenceEquals(currentPeer, peer))
                controllerToPeer.Remove(player.ControllerId);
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
        controllerId = null;
        lock (registrySync)
        {
            if (!peerToPlayer.TryGetValue(peer, out var player) ||
                !controllerToPeer.TryGetValue(player.ControllerId, out var currentPeer) ||
                !ReferenceEquals(currentPeer, peer))
                return false;

            controllerId = player.ControllerId;
            return true;
        }
    }

    public bool TryGetCurrentPlayer(NetPeer peer, out Player player)
    {
        player = null;
        return TryGetCurrentController(peer, out var controllerId) && TryGetPlayer(controllerId, out player);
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

    public bool IsSenderControllingHero(object sender, string heroId)
    {
        if (sender is NetPeer peer && TryGetCurrentPlayer(peer, out var player) && player.HeroId == heroId) return true;

        logger.Warning("Ignoring a request for hero {HeroId} from a peer that does not control it", heroId);
        return false;
    }

    public bool IsSenderControllingParty(object sender, string mobilePartyId)
    {
        var peer = sender as NetPeer;
        if (peer != null && !string.IsNullOrEmpty(mobilePartyId) && TryGetCurrentPlayer(peer, out var player) &&
            player.MobilePartyId == mobilePartyId) return true;

        logger.Warning("Ignoring a request for party {PartyId} from peer {PeerId}, which does not control it", mobilePartyId, peer?.Id);
        return false;
    }

    public bool TryGetSenderHero(object sender, out Hero hero)
    {
        hero = null;
        return sender is NetPeer peer && TryGetCurrentPlayer(peer, out var player) &&
            objectManager.TryGetObjectWithLogging(player.HeroId, out hero);
    }

    public bool IsConnected(Player player)
    {
        return peerToPlayer.Any(kvp =>
         kvp.Value == player && kvp.Key.ConnectionState == ConnectionState.Connected);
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
