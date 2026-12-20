using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using Coop.Core.Client.Messages;
using Coop.Core.Client.Services.Heroes.Messages;
using Coop.Core.Server.Connections.Messages;
using GameInterface.Services.AdvancedStart.Data;
using GameInterface.Services.AdvancedStart.Interfaces;
using GameInterface.Services.AdvancedStart.Messages;
using GameInterface.Services.Heroes.Interfaces;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using LiteNetLib;
using Serilog;
using TaleWorlds.CampaignSystem;

namespace Coop.Core.Server.Connections.States;

/// <summary>
/// State representing a connection creating a character
/// </summary>
public class CreateCharacterState : ConnectionStateBase
{
    private readonly ILogger Logger = LogManager.GetLogger<CreateCharacterState>();
    private readonly IObjectManager objectManager;
    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IHeroInterface heroInterface;
    private readonly IPlayerManager playerManager;
    private readonly IPlayerCreationRollback playerCreationRollback;
    private readonly IExistingPlayerSender existingPlayerSender;
    private readonly IAdvancedStartInterface advancedStartInterface;
    private readonly IPlayerAccessControl playerAccessControl;

    public CreateCharacterState(
        IConnectionLogic connectionLogic,
        IObjectManager objectManager,
        IMessageBroker messageBroker,
        INetwork network,
        IHeroInterface heroInterface,
        IPlayerManager playerManager,
        IPlayerCreationRollback playerCreationRollback,
        IExistingPlayerSender existingPlayerSender,
        IAdvancedStartInterface advancedStartInterface,
        IPlayerAccessControl playerAccessControl)
        : base(connectionLogic)
    {
        this.objectManager = objectManager;
        this.messageBroker = messageBroker;
        this.network = network;
        this.heroInterface = heroInterface;
        this.playerManager = playerManager;
        this.playerCreationRollback = playerCreationRollback;
        this.existingPlayerSender = existingPlayerSender;
        this.advancedStartInterface = advancedStartInterface;
        this.playerAccessControl = playerAccessControl;
        messageBroker.Subscribe<NetworkTransferNewHero>(Handle_NetworkTransferNewHero);
        messageBroker.Subscribe<NetworkRequestAdvancedStartPolicy>(Handle_NetworkRequestAdvancedStartPolicy);
        messageBroker.Subscribe<AdvancedStartPolicyChanged>(Handle_AdvancedStartPolicyChanged);
    }

    public override void Dispose()
    {
        messageBroker.Unsubscribe<NetworkTransferNewHero>(Handle_NetworkTransferNewHero);
        messageBroker.Unsubscribe<NetworkRequestAdvancedStartPolicy>(Handle_NetworkRequestAdvancedStartPolicy);
        messageBroker.Unsubscribe<AdvancedStartPolicyChanged>(Handle_AdvancedStartPolicyChanged);
    }

    internal void Handle_NetworkRequestAdvancedStartPolicy(MessagePayload<NetworkRequestAdvancedStartPolicy> obj)
    {
        if (obj.Who as NetPeer != ConnectionLogic.Peer) return;

        SendAdvancedStartPolicy();
    }

    // A player still creating a character or picking a start gets the new policy, so their open window can lock
    // what was taken instead of their pick silently falling back to the default start.
    internal void Handle_AdvancedStartPolicyChanged(MessagePayload<AdvancedStartPolicyChanged> obj)
    {
        SendAdvancedStartPolicy();
    }

    private void SendAdvancedStartPolicy()
    {
        var netPeer = ConnectionLogic.Peer;

        GameThread.RunSafe(() =>
        {
            AdvancedStartPolicy policy = null;
            try
            {
                policy = advancedStartInterface.CreatePolicy();
            }
            finally
            {
                // The joiner waits on this reply, so a policy that failed to build goes as null, which turns the window off.
                // Immediate because the join queue drops ordinary sends to a peer until its save snapshot is taken.
                network.SendImmediate(netPeer, new NetworkAdvancedStartPolicy(policy));
            }
        }, context: nameof(SendAdvancedStartPolicy));
    }

    internal void Handle_NetworkTransferNewHero(MessagePayload<NetworkTransferNewHero> obj)
    {
        var netPeer = obj.Who as NetPeer;

        if (netPeer != ConnectionLogic.Peer) return;

        var controllerId = obj.What.PlayerId;
        var data = obj.What.PlayerHero;

        // The lists may have changed while the player created their hero, and no peer was bound for a change to find.
        if (playerAccessControl.DisconnectIfDenied(netPeer, controllerId)) return;

        Logger.Debug("Unpacking hero for {ControllerId}", controllerId);

        var hero = heroInterface.ServerUnpackHero(data);

        if (!TryCreatePlayer(controllerId, hero, out var player))
        {
            Logger.Error("Failed to create player; disconnecting the joining peer");
            ConnectionLogic.Peer.Disconnect();
            return;
        }

        if (!heroInterface.TryGetRegistrationHandles(hero, out var registrationHandles))
        {
            Logger.Error("Failed to capture player graph handles; disconnecting the joining peer");
            RollbackUnregisteredCreation(player);
            return;
        }

        if (!playerManager.AddPlayer(player))
        {
            // Two joins for this controller raced into character creation, or the created hero or party is already
            // another player's. Roll back this attempt's unpacked graph and drop the connection without announcing it.
            Logger.Error(
                "The player registry refused controller {ControllerId}; rolling back and disconnecting the joining peer",
                controllerId);
            RollbackUnregisteredCreation(player);
            return;
        }

        // A peer that drops before binding must not leave an unannounced registration in the next save.
        if (!playerManager.TrySetPeer(player, netPeer))
        {
            Logger.Warning(
                "Could not bind peer {Peer} to the new registration for hero {HeroId}; disconnecting the joiner",
                netPeer.Id, player.HeroId);
            DeregisterAndRollbackCreation(player, then: () => ConnectionLogic.Peer.Disconnect());
            return;
        }

        // A list change between the check above and the bind found no bound peer to disconnect, so check once more. The
        // denial already disconnected the joiner with its reason, so the rollback adds no second disconnect.
        if (playerAccessControl.DisconnectIfDenied(netPeer, controllerId))
        {
            DeregisterAndRollbackCreation(player, then: null);
            return;
        }

        // Send created to all other clients
        var message = new NetworkNewPlayerHeroCreated(controllerId, player, data, registrationHandles);
        network.SendAllBut(netPeer, message);

        // Run authoritative setup only after existing clients can create the referenced hero graph. Follow-up
        // messages use the same reliable-ordered channel; the joining peer is still dropping pre-snapshot deltas.
        bool startApplied;
        try
        {
            heroInterface.SetupServerHero(hero);

            // Before the joiner's save snapshot, so the picked start is part of the world it loads.
            startApplied = advancedStartInterface.ApplySelections(hero, obj.What.AdvancedStart);
        }
        catch (System.Exception exception)
        {
            Logger.Error(
                exception,
                "Failed to set up hero for {ControllerId}; disconnecting the joining peer",
                controllerId);

            RollbackAnnouncedCreation(player, netPeer);
            return;
        }

        // Respond with ids for the creating client
        network.SendImmediate(netPeer, new NetworkHeroRecieved(player));

        ConnectionLogic.TransferSave(player);

        // TransferSave has taken the save snapshot and begun queueing this peer's broadcasts, so tell the
        // joiner about every other existing player. These queue and replay once it enters its campaign.
        existingPlayerSender.SendExistingPlayers(netPeer, controllerId);

        // After the snapshot, so it queues and shows once the joiner is in the world instead of being dropped.
        if (!startApplied)
        {
            network.Send(netPeer, new NetworkAdvancedStartNotApplied());
        }
    }

    private void RollbackAnnouncedCreation(Player player, NetPeer netPeer)
    {
        var registrationIds = System.Array.Empty<string>();
        GameThread.RunCleanupSafe(() =>
        {
            if (!playerManager.RemovePlayer(player))
                Logger.Error("Failed to roll back player registration for {ControllerId}", player.ControllerId);

            // Clients already hold this graph, so it is rolled back even when the registration was already gone.
            registrationIds = playerCreationRollback.RollbackAnnounced(player);
        }, then: () =>
        {
            // Existing clients created this graph before setup ran. This final ordered message removes their
            // player registration and every imported graph object after any setup-side cleanup broadcasts.
            network.SendAllBut(netPeer, new NetworkPlayerCreationRolledBack(player, registrationIds));
            ConnectionLogic.Peer.Disconnect();
        }, context: "CreateCharacterState.RollbackAnnounced");
    }

    private void RollbackUnregisteredCreation(Player player)
    {
        GameThread.RunCleanupSafe(() => playerCreationRollback.RollbackUnannounced(player),
            then: () => ConnectionLogic.Peer.Disconnect(), context: "CreateCharacterState.RollbackUnregistered");
    }

    private void DeregisterAndRollbackCreation(Player player, System.Action? then)
    {
        GameThread.RunCleanupSafe(() =>
        {
            // If the registration changed, its replacement or deletion owns the cleanup.
            if (!playerManager.RemovePlayer(player)) return;
            playerCreationRollback.RollbackUnannounced(player);
        }, then: then, context: "CreateCharacterState.DeregisterAndRollback");
    }

    private bool TryCreatePlayer(string controllerId, Hero hero, out Player player)
    {
        player = null;

        if (!objectManager.TryGetIdWithLogging(hero, out var heroId))
            return false;
        if (!objectManager.TryGetIdWithLogging(hero.PartyBelongedTo, out var mobilePartyId))
            return false;
        if (!objectManager.TryGetIdWithLogging(hero.Clan, out var clanId))
            return false;
        if (!objectManager.TryGetIdWithLogging(hero.CharacterObject, out var characterObjectId))
            return false;

        player = new Player(controllerId, heroId, mobilePartyId, clanId, characterObjectId);
        return true;
    }

    public override void CreateCharacter()
    {
    }

    public override void EnterCampaign()
    {
    }

    public override void EnterMission()
    {
    }

    public override void Load()
    {
    }

    public override void TransferSave(Player acknowledgedPlayer)
    {
        // SetTransferSaveState packages and sends the save synchronously; then move to LoadingState to await the
        // client reporting it has entered the campaign. Load() must run here (not inside the
        // TransferSaveState ctor) so it resolves against TransferSaveState, not this state.
        ConnectionLogic.SetTransferSaveState(acknowledgedPlayer);
        ConnectionLogic.Load();
    }
}
