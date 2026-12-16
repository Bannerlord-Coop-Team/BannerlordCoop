using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network.Messages;
using Common.Util;
using Coop.Api;
using Coop.Core.Server.Connections;
using Coop.Core.Server.Connections.Messages;
using Coop.Core.Server.Services.Players.Messages;
using Coop.Core.Server.Services.Save.Messages;
using GameInterface.Services.Armies;
using GameInterface.Services.Heroes.HeirSelection.Messages;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.PartyVisuals.Interfaces;
using GameInterface.Services.PlayerCaptivityService.Messages;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using GameInterface.Services.Players.Messages;
using GameInterface.Services.SiegeEvents.Interfaces;
using GameInterface.Services.Stances.Interfaces;
using LiteNetLib;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;

namespace Coop.Core.Server.Services.Players.Handlers;
/// <summary>
/// Server-side: hides a disconnected player's party from the map and stops it being simulated, then
/// restores it once the peer has synchronized the campaign. Parties in a MapEvent remain active so reconnect
/// saves preserve their battle membership. Parking also runs vanilla's diplomatic settlement check, so a town at war
/// with the party ejects it, because its offline owner can't open the slink away menu.
/// <see cref="MobileParty.IsActive"/> syncs through AutoSync. <see cref="IPartyVisualInterface"/>
/// replicates the separate lifetime of the rendered map figure. It also publishes the addon events
/// <see cref="PlayerJoined"/> and <see cref="PlayerLeft"/>, since it resolves the player on both paths.
/// </summary>
internal class PlayerPartyVisibilityHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<PlayerPartyVisibilityHandler>();

    private readonly IMessageBroker messageBroker;
    private readonly IPlayerManager playerManager;
    private readonly IConnectionCollection connectionCollection;
    private readonly IObjectManager objectManager;
    private readonly IPartyVisualInterface partyVisuals;
    private readonly ISiegeEventInterface siegeEventInterface;
    private readonly IArmyLeaver armyLeaver;
    private readonly IPartyDiplomaticHandlerCampaignBehaviorInterface diplomaticHandler;
    private readonly Dictionary<MobileParty, (MapEvent MapEvent, string ControllerId)> deferredMapEventParking = new();

    public PlayerPartyVisibilityHandler(
        IMessageBroker messageBroker,
        IPlayerManager playerManager,
        IConnectionCollection connectionCollection,
        IObjectManager objectManager,
        IPartyVisualInterface partyVisuals,
        ISiegeEventInterface siegeEventInterface,
        IArmyLeaver armyLeaver,
        IPartyDiplomaticHandlerCampaignBehaviorInterface diplomaticHandler)
    {
        this.messageBroker = messageBroker;
        this.playerManager = playerManager;
        this.connectionCollection = connectionCollection;
        this.objectManager = objectManager;
        this.partyVisuals = partyVisuals;
        this.siegeEventInterface = siegeEventInterface;
        this.armyLeaver = armyLeaver;
        this.diplomaticHandler = diplomaticHandler;

        messageBroker.Subscribe<PlayerDisconnected>(Handle_PlayerDisconnected);
        messageBroker.Subscribe<PlayerCampaignSynchronized>(Handle_PlayerCampaignSynchronized);
        messageBroker.Subscribe<PlayerHeirSelectionRequested>(Handle_PlayerHeirSelectionRequested);
        messageBroker.Subscribe<PlayerHeirSelectionCompleted>(Handle_PlayerHeirSelectionCompleted);
        messageBroker.Subscribe<PlayerPartyReleasedFromCaptivity>(Handle_PlayerPartyReleasedFromCaptivity);
        messageBroker.Subscribe<MapEventFinalized>(Handle_MapEventFinalized);
        messageBroker.Subscribe<SavedPlayerRegistrationsRestored>(Handle_SavedPlayerRegistrationsRestored);
        messageBroker.Subscribe<OfflinePlayerPartyParkingRequested>(Handle_OfflinePlayerPartyParkingRequested);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<PlayerDisconnected>(Handle_PlayerDisconnected);
        messageBroker.Unsubscribe<PlayerCampaignSynchronized>(Handle_PlayerCampaignSynchronized);
        messageBroker.Unsubscribe<PlayerHeirSelectionRequested>(Handle_PlayerHeirSelectionRequested);
        messageBroker.Unsubscribe<PlayerHeirSelectionCompleted>(Handle_PlayerHeirSelectionCompleted);
        messageBroker.Unsubscribe<PlayerPartyReleasedFromCaptivity>(Handle_PlayerPartyReleasedFromCaptivity);
        messageBroker.Unsubscribe<MapEventFinalized>(Handle_MapEventFinalized);
        messageBroker.Unsubscribe<SavedPlayerRegistrationsRestored>(Handle_SavedPlayerRegistrationsRestored);
        messageBroker.Unsubscribe<OfflinePlayerPartyParkingRequested>(Handle_OfflinePlayerPartyParkingRequested);
        deferredMapEventParking.Clear();
    }

    private void Handle_OfflinePlayerPartyParkingRequested(
        MessagePayload<OfflinePlayerPartyParkingRequested> payload)
    {
        GameThread.RunSafe(() => ParkIfOffline(payload.What.Player, payload.What.Reason));
    }

    private void Handle_SavedPlayerRegistrationsRestored(
        MessagePayload<SavedPlayerRegistrationsRestored> payload)
    {
        if (ModInformation.IsClient) return;

        foreach (var player in playerManager.Players)
        {
            // One party's broken siege, army or town state must not stop the rest being parked
            try
            {
                ParkIfOffline(player, "its saved player is offline");
            }
            catch (Exception e)
            {
                Logger.Error(e, "Could not park offline party {PartyId} after its save loaded", player.MobilePartyId);
            }
        }
    }

    /// <summary> A peer dropped: park its party and remove its map figure unless it is in a MapEvent.
    private void Handle_PlayerDisconnected(MessagePayload<PlayerDisconnected> payload)
    {
        if (ModInformation.IsClient) return;

        var peer = payload.What.PlayerId;
        // Detach under the registry lock even when a rejoin has not finished binding.
        var player = playerManager.ClearPeer(peer);
        if (player == null) return;

        messageBroker.Publish(this, new PlayerConnectionStateChanged());

        GameThread.RunSafe(() =>
        {
            // Published from here because this handler clears the peer link the player was just resolved from.
            messageBroker.Publish(this, new PlayerLeft(player.HeroId));
            ParkIfOffline(player, $"peer {peer.Id} disconnected");
        });
    }

    private void ParkIfOffline(Player player, string reason)
    {
        // A reconnect may have bound a live peer to a replacement registration for this controller.
        if (playerManager.TryGetCurrentConnectedPeer(player.ControllerId, out _)) return;
        if (!objectManager.TryGetObjectWithLogging<MobileParty>(player.MobilePartyId, out var party)) return;

        ParkParty(player, party, reason, queueArmyLeave: false);
    }

    private void ParkParty(Player player, MobileParty party, string reason, bool queueArmyLeave)
    {
        var mapEvent = party.MapEvent;
        if (mapEvent != null)
        {
            // The old peer's disconnect and a rejoin can both request parking for this party during the same battle.
            bool alreadyDeferredToThisBattle = deferredMapEventParking.TryGetValue(party, out var deferred) &&
                ReferenceEquals(deferred.MapEvent, mapEvent) && deferred.ControllerId == player.ControllerId;
            if (alreadyDeferredToThisBattle) return;

            deferredMapEventParking[party] = (mapEvent, player.ControllerId);
            messageBroker.Publish(this, new PlayerDisconnectedFromMapEvent(player.ControllerId, mapEvent));
            Logger.Information(
                "Keeping party {PartyId} active in MapEvent {MapEventId} because {Reason}",
                party.StringId,
                mapEvent.StringId,
                reason);
            return;
        }

        var wasActive = party.IsActive;
        ParkOutsideMapEvent(party, queueArmyLeave);

        if (!wasActive)
        {
            Logger.Debug("Party {PartyId} already parked because {Reason}", party.StringId, reason);
            return;
        }

        Logger.Information("Parked party {PartyId} because {Reason}", party.StringId, reason);
    }

    private void Handle_PlayerHeirSelectionRequested(MessagePayload<PlayerHeirSelectionRequested> payload)
    {
        var hero = payload.What.PlayerHero;
        if (hero == null || !hero.IsDead) return;

        if (!objectManager.TryGetIdWithLogging(hero, out var heroId)) return;

        var player = playerManager.Players.FirstOrDefault(candidate => candidate.HeroId == heroId);
        if (player == null)
        {
            Logger.Error("Could not find the registered player for dead hero {HeroId}", heroId);
            return;
        }

        if (!objectManager.TryGetObjectWithLogging<MobileParty>(player.MobilePartyId, out var party)) return;

        ParkParty(player, party, $"player hero {heroId} died", queueArmyLeave: false);
    }

    private void Handle_PlayerHeirSelectionCompleted(MessagePayload<PlayerHeirSelectionCompleted> payload)
    {
        var hero = payload.What.PlayerHero;
        if (hero == null || !hero.IsAlive || hero.IsPrisoner || hero.PartyBelongedToAsPrisoner != null) return;

        if (!objectManager.TryGetIdWithLogging(hero, out var heroId)) return;

        var player = playerManager.Players.FirstOrDefault(candidate => candidate.HeroId == heroId);
        if (player == null ||
            !objectManager.TryGetObjectWithLogging<MobileParty>(player.MobilePartyId, out var party) ||
            party.IsActive)
        {
            return;
        }

        ActivateParty(party);
        Logger.Information($"Activated party {party.StringId} after player {heroId} selected an heir");
    }

    /// <summary> A peer finished campaign synchronization: announce <see cref="PlayerJoined"/>, then un-park its party and rebuild its map figure.
    private void Handle_PlayerCampaignSynchronized(MessagePayload<PlayerCampaignSynchronized> payload)
    {
        if (ModInformation.IsClient) return;

        var peer = payload.What.PlayerId;

        GameThread.RunSafe(() =>
        {
            // LiteNetLib marks a dropped peer disconnected before the poller clears its binding.
            if (peer.ConnectionState != ConnectionState.Connected) return;
            if (!playerManager.TryGetCurrentPlayer(peer, out var player))
            {
                Logger.Error("Could not resolve party for peer {Peer} on campaign entry", peer.Id);
                return;
            }

            // The peer is the source, so an addon can reply to it with ICoopNetwork.SendTo.
            messageBroker.Publish(peer, new PlayerJoined(player.HeroId));

            if (!objectManager.TryGetObjectWithLogging<MobileParty>(player.MobilePartyId, out var party)) return;
            if (!objectManager.TryGetObjectWithLogging<Hero>(player.HeroId, out var hero)) return;

            // Player connected while their hero is already dead.
            // Instead of restoring party bring up heir selection menu.
            if (hero.IsDead)
            {
                messageBroker.Publish(this, new PlayerHeirSelectionRequested(hero));
                return;
            }

            deferredMapEventParking.Remove(party);
            if (party.MapEvent != null)
                messageBroker.Publish(this, new PlayerReconnectedToMapEvent(player.ControllerId, party.MapEvent));

            if (party.IsActive)
            {
                return; // fresh join, never parked, nothing to restore
            }

            // Retrieves the player and outs it to the Hero Object
            // Checks if the player is prisoner or if they belong there
            // If they do, the Debug message appears.
            if (hero.IsPrisoner || hero.PartyBelongedToAsPrisoner != null)
            {
                Logger.Debug("Keeping captive party {PartyId} parked for peer {Peer}",
                    party.StringId,
                    peer.Id);
                return;
            }

            ActivateParty(party);
            Logger.Information("Restored party {PartyId} for reconnected peer {Peer}", party.StringId, peer.Id);
            messageBroker.Publish(this, new PlayerPartyRestoredOnReconnect(party));
        });
    }

    private void Handle_PlayerPartyReleasedFromCaptivity(
        MessagePayload<PlayerPartyReleasedFromCaptivity> payload)
    {
        if (ModInformation.IsClient) return;

        var party = payload.What.PlayerParty;
        if (party == null) return;

        party.IsActive = false;
        party.IsVisible = false;
        partyVisuals.RemoveVisual(party);

        if (!TryGetPlayer(party, out var player) ||
            IsPlayerHeroDead(player) ||
            !playerManager.TryGetCurrentConnectedPeer(player.ControllerId, out var peer) ||
            !connectionCollection.HasCompletedCampaignSynchronization(peer))
        {
            Logger.Information(
                "Kept released party {PartyId} parked because its player is offline or synchronizing",
                party.StringId);
            return;
        }

        ActivateParty(party);
        Logger.Information("Restored released party {PartyId} for peer {Peer}", party.StringId, peer.Id);
    }

    private void ActivateParty(MobileParty party)
    {
        party.IsActive = true;
        partyVisuals.CreateVisual(party);
        party.IsVisible = true;
        party.IsInspected = true;
    }

    private void Handle_MapEventFinalized(MessagePayload<MapEventFinalized> payload)
    {
        if (ModInformation.IsClient) return;

        var mapEvent = payload.What.MapEvent;
        var parties = deferredMapEventParking
            .Where(entry => ReferenceEquals(entry.Value.MapEvent, mapEvent))
            .Select(entry => entry.Key)
            .ToArray();

        var leavingParties = parties.Where(party => ReferenceEquals(party.MapEvent, mapEvent)).ToArray();
        ParkAfterMapEvent(mapEvent, parties.Except(leavingParties));

        // A party whose own removal ended the battle still points at it until vanilla's MapEventSide setter returns,
        // and leaving its siege camp before then skips vanilla picking the camp a new leader,
        // so they are parked next frame, once the setter has cleared it
        if (leavingParties.Length > 0)
            GameThread.EnqueueSafe(() => ParkAfterMapEvent(mapEvent, leavingParties));
    }

    private void ParkAfterMapEvent(MapEvent mapEvent, IEnumerable<MobileParty> parties)
    {
        foreach (var party in parties)
        {
            // A queued park can outlive a reconnect or a new battle's deferral.
            if (!deferredMapEventParking.TryGetValue(party, out var deferred) ||
                !ReferenceEquals(deferred.MapEvent, mapEvent))
                continue;

            deferredMapEventParking.Remove(party);
            if (!playerManager.TryGetPlayer(deferred.ControllerId, out var player)) continue;

            bool connectedAndAlive = playerManager.IsConnected(player) &&
                !IsPlayerHeroDead(player);
            if (connectedAndAlive) continue;

            // A party already pulled into another battle is deferred again, to that battle's end.
            // The army leave is queued because the battle can finalize while vanilla is still looping over the leader's attached parties
            ParkParty(player, party, $"MapEvent {mapEvent.StringId} ended while its player was disconnected or dead", queueArmyLeave: true);
        }
    }

    private void LeaveSiegeBeforeParking(MobileParty party)
    {
        if (party.BesiegerCamp == null) return;

        Logger.Information(
            "Removing disconnected party {PartyId} from its siege camp before parking",
            party.StringId);

        // AI army members leave the siege and the army of their parked leader, otherwise they stay stuck to it; players keep their siege role
        var army = party.Army;
        if (army?.LeaderParty == party)
        {
            foreach (var member in army.Parties.Where(member => member != party && !playerManager.Contains(member)).ToArray())
            {
                // One member's broken state must not stop the leader from being parked
                try
                {
                    if (member.BesiegerCamp != null)
                        siegeEventInterface.BreakSiegeForPartyOnly(member);

                    armyLeaver.Remove(member, army);
                }
                catch (Exception e)
                {
                    Logger.Error(e, "Could not take army member {MemberId} out of parked leader {PartyId}'s siege and army",
                        member.StringId, party.StringId);
                }
            }
        }

        siegeEventInterface.BreakSiegeForPartyOnly(party);
    }

    // The parking steps for a party outside a MapEvent, the counterpart of ActivateParty
    private void ParkOutsideMapEvent(MobileParty party, bool queueArmyLeave)
    {
        LeaveSiegeBeforeParking(party);

        // Parked first, so a throw from the army leave or the town eject still leaves the party off the map
        party.IsActive = false;
        party.IsVisible = false;
        partyVisuals.RemoveVisual(party);

        var followedArmy = party.Army?.LeaderParty != party ? party.Army : null;
        if (queueArmyLeave && followedArmy != null)
            GameThread.EnqueueSafe(() => LeaveArmyThenCheckTown(party, followedArmy));
        else
            LeaveArmyThenCheckTown(party, followedArmy);
    }

    // A follower leaves its army, otherwise vanilla keeps copying the leader's battle side and siege camp onto it while it is attached.
    // Vanilla skips a party attached to an army, so the town is checked after the leave. Its eject doesn't read IsActive, so it still works on the parked party
    private void LeaveArmyThenCheckTown(MobileParty party, Army followedArmy)
    {
        // A queued leave skips an army the party already left
        if (followedArmy != null && party.Army == followedArmy)
        {
            Logger.Information("Removing parked party {PartyId} from the army of {LeaderId}", party.StringId, followedArmy.LeaderParty?.StringId);
            armyLeaver.Remove(party, followedArmy);
        }

        // A party whose player went offline has no client to open the slink away menu, so a town at war with it ejects it
        diplomaticHandler.CheckSettlementSuitability(party);
    }

    private bool TryGetPlayer(MobileParty party, out Player player)
    {
        player = null;
        if (!objectManager.TryGetIdWithLogging(party, out var partyId)) return false;

        player = playerManager.Players.FirstOrDefault(candidate => candidate.MobilePartyId == partyId);
        return player != null;
    }

    private bool IsPlayerHeroDead(Player player)
    {
        return objectManager.TryGetObject<Hero>(player.HeroId, out var hero) && hero.IsDead;
    }
}
