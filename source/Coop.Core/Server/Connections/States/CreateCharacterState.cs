using Common;
using Common.Logging;
using Common.Messaging;
using Common.Network;
using Coop.Core.Client.Messages;
using Coop.Core.Client.Services.Heroes.Messages;
using Coop.Core.Server.Connections.Messages;
using GameInterface.Services.Heroes.Interfaces;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using LiteNetLib;
using Serilog;
using System;
using System.Threading;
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

    public CreateCharacterState(
        IConnectionLogic connectionLogic,
        IObjectManager objectManager,
        IMessageBroker messageBroker,
        INetwork network,
        IHeroInterface heroInterface,
        IPlayerManager playerManager,
        IPlayerCreationRollback playerCreationRollback,
        IExistingPlayerSender existingPlayerSender)
        : base(connectionLogic)
    {
        this.objectManager = objectManager;
        this.messageBroker = messageBroker;
        this.network = network;
        this.heroInterface = heroInterface;
        this.playerManager = playerManager;
        this.playerCreationRollback = playerCreationRollback;
        this.existingPlayerSender = existingPlayerSender;
        messageBroker.Subscribe<NetworkTransferNewHero>(Handle_NetworkTransferNewHero);
    }

    public override void Dispose()
    {
        messageBroker.Unsubscribe<NetworkTransferNewHero>(Handle_NetworkTransferNewHero);
    }

    internal void Handle_NetworkTransferNewHero(MessagePayload<NetworkTransferNewHero> obj)
    {
        var netPeer = obj.Who as NetPeer;

        if (netPeer != ConnectionLogic.Peer) return;

        var controllerId = obj.What.PlayerId;
        var data = obj.What.PlayerHero;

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
            RollbackUnannouncedCreation(player, removeFromRegistry: false);
            return;
        }

        var added = false;
        var peerBound = false;
        var registrationAbandoned = false;
        try
        {
            GameThread.Run(() =>
            {
                if (Volatile.Read(ref registrationAbandoned))
                    return;

                added = playerManager.AddPlayer(player);
                if (added && !Volatile.Read(ref registrationAbandoned))
                    peerBound = playerManager.TrySetPeer(player, netPeer);
            }, blocking: true);
        }
        catch (Exception exception)
        {
            Volatile.Write(ref registrationAbandoned, true);
            Logger.Error(
                exception,
                "Failed to register player for {ControllerId}; rolling back and disconnecting the joining peer",
                controllerId);
            RollbackUnannouncedCreation(player, removeFromRegistry: true);
            return;
        }

        if (!added)
        {
            // Two joins for this controller raced into character creation, or the created hero or party is already
            // another player's. Carrying on would bind and announce the refused registration, so drop the connection.
            Logger.Error(
                "The player registry refused controller {ControllerId} (duplicate controller, or its hero or party " +
                "is already controlled); disconnecting the joining peer",
                controllerId);
            ConnectionLogic.Peer.Disconnect();
            return;
        }

        // First join: associate this peer with the player it just created. A deletion or heir swap on the game thread
        // can already have changed that registration, so bind only to it.
        if (!peerBound)
        {
            Logger.Warning(
                "The registration for hero {HeroId} changed while peer {Peer} was joining; disconnecting the joiner",
                player.HeroId, netPeer.Id);
            ConnectionLogic.Peer.Disconnect();
            return;
        }

        // Send created to all other clients
        var message = new NetworkNewPlayerHeroCreated(controllerId, player, data, registrationHandles);
        network.SendAllBut(netPeer, message);

        // Run authoritative setup only after existing clients can create the referenced hero graph. Follow-up
        // messages use the same reliable-ordered channel; the joining peer is still dropping pre-snapshot deltas.
        try
        {
            heroInterface.SetupServerHero(hero);
        }
        catch (System.Exception exception)
        {
            Logger.Error(
                exception,
                "Failed to set up hero for {ControllerId}; disconnecting the joining peer",
                controllerId);

            var registrationIds = System.Array.Empty<string>();
            GameThread.RunCleanupSafe(() =>
            {
                if (!playerManager.RemovePlayer(player))
                    Logger.Error("Failed to roll back player registration for {ControllerId}", controllerId);

                registrationIds = playerCreationRollback.CaptureRegistrationIds(player);
                playerCreationRollback.Rollback(player, registrationIds);
            }, then: () =>
            {
                // Existing clients created this graph before setup ran. This final ordered message removes their
                // player registration and every imported graph object after any setup-side cleanup broadcasts.
                network.SendAllBut(netPeer, new NetworkPlayerCreationRolledBack(player, registrationIds));
                ConnectionLogic.Peer.Disconnect();
            }, context: "CreateCharacterState.PlayerCreationRollback");
            return;
        }

        // Respond with ids for the creating client
        network.SendImmediate(netPeer, new NetworkHeroRecieved(player));

        ConnectionLogic.TransferSave(player);

        // TransferSave has taken the save snapshot and begun queueing this peer's broadcasts, so tell the
        // joiner about every other existing player. These queue and replay once it enters its campaign.
        existingPlayerSender.SendExistingPlayers(netPeer, controllerId);
    }

    private void RollbackUnannouncedCreation(Player player, bool removeFromRegistry)
    {
        GameThread.RunCleanupSafe(() =>
        {
            // Only remove this attempt's registration if it was added before the poll thread gave up.
            if (removeFromRegistry && playerManager.IsCurrentRegistration(player))
                playerManager.RemovePlayer(player);

            var registrationIds = playerCreationRollback.CaptureRegistrationIds(player);
            playerCreationRollback.Rollback(player, registrationIds);
        }, then: () => ConnectionLogic.Peer.Disconnect(), context: "CreateCharacterState.PlayerCreationRollback");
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
