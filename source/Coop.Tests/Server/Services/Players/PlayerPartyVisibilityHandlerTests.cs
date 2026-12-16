using Common;
using Coop.Api.Messaging;
using Common.Network.Messages;
using Common.Tests.Utils;
using Coop.Api;
using Coop.Core.Server.Connections;
using Coop.Core.Server.Connections.Messages;
using Coop.Core.Server.Services.Players.Handlers;
using Coop.Core.Server.Services.Players.Messages;
using Coop.Core.Server.Services.Save.Messages;
using Coop.Tests.Mocks;
using GameInterface.Services.Armies;
using GameInterface.Services.Entity;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.PlayerCaptivityService.Messages;
using GameInterface.Services.PartyVisuals.Interfaces;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using GameInterface.Services.SiegeEvents.Interfaces;
using GameInterface.Services.Stances.Interfaces;
using HarmonyLib;
using LiteNetLib;
using Moq;
using Serilog;
using System;
using System.Runtime.Serialization;
using System.Threading;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Siege;
using Xunit;

namespace Coop.Tests.Server.Services.Players;

[Collection(ModInformationRoleCollection.Name)]
public class PlayerPartyVisibilityHandlerTests : IDisposable
{
    private readonly bool wasServer = ModInformation.IsServer;
    private readonly Campaign? previousCampaign;

    public PlayerPartyVisibilityHandlerTests()
    {
        ModInformation.IsServer = true;
        previousCampaign = Campaign.Current;

        var campaign = (Campaign)FormatterServices.GetUninitializedObject(typeof(Campaign));
        campaign.CampaignEventDispatcher = new CampaignEventDispatcher(Array.Empty<CampaignEventReceiver>());
        Campaign.Current = campaign;
    }

    public void Dispose()
    {
        ModInformation.IsServer = wasServer;
        Campaign.Current = previousCampaign;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SavedPlayerRegistrationsRestored_PersistsOfflinePartyAsInactiveAndHidden(bool isActive)
    {
        var player = CreatePlayer();
        var party = CreateParty(isActive);
        var playerManager = new Mock<IPlayerManager>();
        playerManager.SetupGet(manager => manager.Players).Returns(new[] { player });

        var objectManager = new Mock<IObjectManager>();
        objectManager
            .Setup(manager => manager.TryGetObjectWithLogging(player.MobilePartyId, out party))
            .Returns(true);

        var broker = new TestMessageBroker();
        using var handler = CreateHandler(broker, playerManager.Object, objectManager.Object);

        broker.Publish(this, new SavedPlayerRegistrationsRestored());

        Assert.False(party.IsActive);
        Assert.False(party.IsVisible);
    }

    [Fact]
    public void SavedPlayerRegistrationsRestored_LeavesConnectedPartyActive()
    {
        var player = CreatePlayer();
        var party = CreateParty();
        var playerManager = new Mock<IPlayerManager>();
        playerManager.SetupGet(manager => manager.Players).Returns(new[] { player });
        var peer = new TestNetwork().CreatePeer();
        playerManager.Setup(manager => manager.TryGetCurrentConnectedPeer(player.ControllerId, out peer)).Returns(true);

        var objectManager = new Mock<IObjectManager>();
        var broker = new TestMessageBroker();
        using var handler = CreateHandler(broker, playerManager.Object, objectManager.Object);

        broker.Publish(this, new SavedPlayerRegistrationsRestored());

        Assert.True(party.IsActive);
        objectManager.VerifyNoOtherCalls();
    }

    [Fact]
    public void SavedPlayerRegistrationsRestored_LeavesSiegeBeforeParking()
    {
        var player = CreatePlayer();
        var party = CreateParty();
        party._besiegerCamp = (BesiegerCamp)FormatterServices.GetUninitializedObject(typeof(BesiegerCamp));

        var playerManager = new Mock<IPlayerManager>();
        playerManager.SetupGet(manager => manager.Players).Returns(new[] { player });

        var objectManager = new Mock<IObjectManager>();
        objectManager
            .Setup(manager => manager.TryGetObjectWithLogging(player.MobilePartyId, out party))
            .Returns(true);

        var siegeEventInterface = new Mock<ISiegeEventInterface>();
        var broker = new TestMessageBroker();
        using var handler = CreateHandler(
            broker,
            playerManager.Object,
            objectManager.Object,
            siegeEventInterface: siegeEventInterface.Object);

        broker.Publish(this, new SavedPlayerRegistrationsRestored());

        siegeEventInterface.Verify(value => value.BreakSiegeForPartyOnly(party), Times.Once);
        Assert.False(party.IsActive);
    }

    [Fact]
    public void CampaignEntry_LeavesSettlementPartyParkedUntilSynchronizationCompletes()
    {
        var peer = new TestNetwork().CreatePeer();
        var player = CreatePlayer();
        var party = CreateParty(isActive: false);
        var hero = CreateActiveHero();
        var settlement = (Settlement)FormatterServices.GetUninitializedObject(typeof(Settlement));
        party._currentSettlement = settlement;
        var playerManager = new Mock<IPlayerManager>();
        playerManager
            .Setup(manager => manager.TryGetCurrentPlayer(peer, out player))
            .Returns(true);

        var objectManager = new Mock<IObjectManager>();
        objectManager
            .Setup(manager => manager.TryGetObjectWithLogging(player.MobilePartyId, out party))
            .Returns(true);
        objectManager
            .Setup(manager => manager.TryGetObjectWithLogging(player.HeroId, out hero))
            .Returns(true);

        var broker = new TestMessageBroker();
        using var handler = CreateHandler(broker, playerManager.Object, objectManager.Object);

        broker.Publish(this, new PlayerCampaignEntered(peer));
        Assert.False(party.IsActive);

        broker.Publish(this, new PlayerCampaignSynchronized(peer));
        GameThread.Run(() => { }, blocking: true);

        Assert.True(party.IsActive);
        Assert.Same(settlement, party.CurrentSettlement);
    }

    [Fact]
    public void CampaignSynchronization_PublishesPlayerJoinedFromThePeerWithItsHero()
    {
        var peer = new TestNetwork().CreatePeer();
        var player = CreatePlayer();
        var playerManager = new Mock<IPlayerManager>();
        playerManager.Setup(manager => manager.TryGetCurrentPlayer(peer, out player)).Returns(true);

        var broker = new TestMessageBroker();
        object? joinedFrom = null;
        broker.Subscribe<PlayerJoined>(payload => joinedFrom = payload.Who);
        using var handler = CreateHandler(broker, playerManager.Object, Mock.Of<IObjectManager>());

        broker.Publish(this, new PlayerCampaignSynchronized(peer));
        GameThread.Run(() => { }, blocking: true);

        var joined = Assert.Single(broker.GetMessagesFromType<PlayerJoined>());
        Assert.Same(peer, joinedFrom);
        Assert.Equal(player.HeroId, joined.HeroId);
    }

    [Fact]
    public void SynchronizationFromSupersededPeer_LeavesPartyParked()
    {
        var network = new TestNetwork();
        var supersededPeer = network.CreatePeer("10.0.0.8");
        var currentPeer = network.CreatePeer();
        var player = CreatePlayer();
        var party = CreateParty(isActive: false);
        var hero = CreateActiveHero();

        var objectManager = new Mock<IObjectManager>();
        objectManager.Setup(manager => manager.TryGetObjectWithLogging(player.MobilePartyId, out party)).Returns(true);
        objectManager.Setup(manager => manager.TryGetObjectWithLogging(player.HeroId, out hero)).Returns(true);
        var playerManager = new PlayerManager(Mock.Of<ILogger>(), objectManager.Object, new ControllerIdProvider(), Mock.Of<IMessageBroker>());
        Assert.True(playerManager.AddPlayer(player));
        Assert.True(playerManager.TrySetPeer(player, supersededPeer));
        Assert.True(playerManager.TrySetPeer(player, currentPeer));

        var broker = new TestMessageBroker();
        using var handler = CreateHandler(broker, playerManager, objectManager.Object);

        broker.Publish(this, new PlayerCampaignSynchronized(supersededPeer));
        GameThread.Run(() => { }, blocking: true);

        Assert.False(party.IsActive);
    }

    [Fact]
    public void SynchronizationFromDisconnectedCurrentPeer_PreservesBattleDeferral()
    {
        var player = CreatePlayer();
        var party = CreateParty();
        var hero = CreateActiveHero();
        var mapEvent = AttachToMapEvent(party);
        var network = new TestNetwork();
        var earlierPeer = network.CreatePeer("10.0.0.8");
        var peer = network.CreatePeer();

        var objectManager = new Mock<IObjectManager>();
        objectManager.Setup(manager => manager.TryGetObjectWithLogging(player.MobilePartyId, out party)).Returns(true);
        objectManager.Setup(manager => manager.TryGetObjectWithLogging(player.HeroId, out hero)).Returns(true);
        var playerManager = new PlayerManager(Mock.Of<ILogger>(), objectManager.Object, new ControllerIdProvider(), Mock.Of<IMessageBroker>());
        Assert.True(playerManager.AddPlayer(player));
        Assert.True(playerManager.TrySetPeer(player, earlierPeer));

        var broker = new TestMessageBroker();
        using var handler = CreateHandler(broker, playerManager, objectManager.Object);

        GameThread.Run(() =>
        {
            earlierPeer.Disconnect();
            broker.Publish(this, new PlayerDisconnected(earlierPeer, default));
            Assert.Single(broker.GetMessagesFromType<PlayerDisconnectedFromMapEvent>());

            Assert.True(playerManager.TrySetPeer(player, peer));
            peer.Disconnect();
            Assert.NotEqual(ConnectionState.Connected, peer.ConnectionState);
            Assert.True(playerManager.TryGetCurrentPlayer(peer, out _));
            broker.Publish(this, new PlayerCampaignSynchronized(peer));
            broker.Publish(this, new PlayerDisconnected(peer, default));
        }, blocking: true);

        Assert.Empty(broker.GetMessagesFromType<PlayerReconnectedToMapEvent>());
        var disconnect = Assert.Single(broker.GetMessagesFromType<PlayerDisconnectedFromMapEvent>());
        Assert.Same(mapEvent, disconnect.MapEvent);
    }

    [Fact]
    public void CaptivityRelease_OfflineOwner_LeavesPartyInactiveHiddenAndWithoutVisual()
    {
        var player = CreatePlayer();
        var party = CreateParty();
        var peer = (NetPeer)FormatterServices.GetUninitializedObject(typeof(NetPeer));
        var (playerManager, connectionCollection, objectManager) =
            CreateReleaseMocks(player, party, peer, isConnected: false, isSynchronized: false);
        var partyVisuals = new Mock<IPartyVisualInterface>();
        var broker = new TestMessageBroker();
        using var handler = CreateHandler(
            broker,
            playerManager.Object,
            objectManager.Object,
            connections: connectionCollection.Object,
            partyVisuals: partyVisuals.Object);

        broker.Publish(this, new PlayerPartyReleasedFromCaptivity(party));

        Assert.False(party.IsActive);
        Assert.False(party.IsVisible);
        partyVisuals.Verify(visuals => visuals.RemoveVisual(party), Times.Once);
        partyVisuals.VerifyNoOtherCalls();
    }

    [Fact]
    public void CaptivityRelease_SynchronizedAtSeaOwner_ActivatesAndShowsParty()
    {
        var player = CreatePlayer();
        var party = CreateParty(isActive: false);
        party._isCurrentlyAtSea = true;
        var peer = new TestNetwork().CreatePeer();
        var (playerManager, connectionCollection, objectManager) =
            CreateReleaseMocks(player, party, peer, isConnected: true, isSynchronized: true);
        var broker = new TestMessageBroker();
        using var handler = CreateHandler(
            broker,
            playerManager.Object,
            objectManager.Object,
            connections: connectionCollection.Object);

        broker.Publish(this, new PlayerPartyReleasedFromCaptivity(party));

        Assert.True(party.IsActive);
        Assert.True(party.IsVisible);
        Assert.True(party.IsInspected);
    }

    [Fact]
    public void CaptivityRelease_LoadingOwner_LeavesPartyParked()
    {
        var player = CreatePlayer();
        var party = CreateParty();
        var peer = new TestNetwork().CreatePeer();
        var (playerManager, connectionCollection, objectManager) =
            CreateReleaseMocks(player, party, peer, isConnected: true, isSynchronized: false);
        var broker = new TestMessageBroker();
        using var handler = CreateHandler(
            broker,
            playerManager.Object,
            objectManager.Object,
            connections: connectionCollection.Object);

        broker.Publish(this, new PlayerPartyReleasedFromCaptivity(party));

        Assert.False(party.IsActive);
        Assert.False(party.IsVisible);
    }

    [Fact]
    public void CaptivityRelease_LoadingOwner_ActivatesAfterCampaignSynchronization()
    {
        var player = CreatePlayer();
        var party = CreateParty();
        var hero = CreateActiveHero();
        var peer = new TestNetwork().CreatePeer();
        var (playerManager, connectionCollection, objectManager) =
            CreateReleaseMocks(player, party, peer, isConnected: true, isSynchronized: false);
        objectManager
            .Setup(manager => manager.TryGetObjectWithLogging(player.MobilePartyId, out party))
            .Returns(true);
        objectManager
            .Setup(manager => manager.TryGetObjectWithLogging(player.HeroId, out hero))
            .Returns(true);
        var broker = new TestMessageBroker();
        using var handler = CreateHandler(
            broker,
            playerManager.Object,
            objectManager.Object,
            connections: connectionCollection.Object);

        broker.Publish(this, new PlayerPartyReleasedFromCaptivity(party));
        Assert.False(party.IsActive);

        broker.Publish(this, new PlayerCampaignSynchronized(peer));
        GameThread.Run(() => { }, blocking: true);

        Assert.True(party.IsActive);
    }

    [Fact]
    public void CaptivityRelease_DeferredMapEventParking_RemainsInactiveAfterFinalization()
    {
        var player = CreatePlayer();
        var party = CreateParty();
        var peer = (NetPeer)FormatterServices.GetUninitializedObject(typeof(NetPeer));
        var mapEvent = AttachToMapEvent(party);

        var (playerManager, connectionCollection, objectManager) =
            CreateReleaseMocks(player, party, peer, isConnected: false, isSynchronized: false);
        objectManager
            .Setup(manager => manager.TryGetObjectWithLogging(player.MobilePartyId, out party))
            .Returns(true);
        var broker = new TestMessageBroker();
        using var handler = CreateHandler(
            broker,
            playerManager.Object,
            objectManager.Object,
            connections: connectionCollection.Object);

        broker.Publish(this, new PlayerDisconnected(peer, default));
        GameThread.Run(() => { }, blocking: true);
        Assert.True(party.IsActive);
        Assert.Single(broker.GetMessagesFromType<PlayerDisconnectedFromMapEvent>());

        party.Party._mapEventSide = null;
        broker.Publish(this, new PlayerPartyReleasedFromCaptivity(party));
        Assert.False(party.IsActive);

        broker.Publish(this, new MapEventFinalized(mapEvent));

        Assert.False(party.IsActive);
        Assert.False(party.IsVisible);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PlayerDisconnected_PublishesConnectionStateChangedAndPlayerLeftWhetherPartyExists(bool partyExists)
    {
        var peer = (NetPeer)FormatterServices.GetUninitializedObject(typeof(NetPeer));
        var player = CreatePlayer();
        var party = partyExists ? CreateParty() : null;
        var playerManager = new Mock<IPlayerManager>();
        playerManager.Setup(manager => manager.ClearPeer(peer)).Returns(player);

        var objectManager = new Mock<IObjectManager>();
        objectManager
            .Setup(manager => manager.TryGetObjectWithLogging(player.MobilePartyId, out party))
            .Returns(partyExists);

        var broker = new TestMessageBroker();
        using var handler = CreateHandler(broker, playerManager.Object, objectManager.Object);

        broker.Publish(this, new PlayerDisconnected(peer, default));
        GameThread.Run(() => { }, blocking: true);

        objectManager.Verify(manager => manager.TryGetObjectWithLogging(player.MobilePartyId, out party), Times.Once);
        playerManager.Verify(manager => manager.ClearPeer(peer), Times.Once);
        Assert.Single(broker.GetMessagesFromType<PlayerConnectionStateChanged>());
        var playerLeft = Assert.Single(broker.GetMessagesFromType<PlayerLeft>());
        Assert.Equal(player.HeroId, playerLeft.HeroId);
    }

    [Fact]
    public void OfflineParkingRequest_OffGameThread_DefersPartyLookup()
    {
        var player = CreatePlayer();
        MobileParty? missingParty = null;
        var objectManager = new Mock<IObjectManager>();
        var broker = new TestMessageBroker();
        using var handler = CreateHandler(broker, Mock.Of<IPlayerManager>(), objectManager.Object);

        var queue = new GameThread.QueueContext();
        using (GameThread.ActivateQueue(queue))
        {
            broker.Publish(this, new OfflinePlayerPartyParkingRequested(player, "join peer disconnected"));
            Assert.Equal(1, queue.Count);
        }
        objectManager.Verify(manager => manager.TryGetObjectWithLogging(player.MobilePartyId, out missingParty), Times.Never);

        GameThread.Run(() =>
        {
            using (GameThread.ActivateQueue(queue))
                GameThread.Instance.Update(TimeSpan.Zero);
        }, blocking: true);

        objectManager.Verify(manager => manager.TryGetObjectWithLogging(player.MobilePartyId, out missingParty), Times.Once);
    }

    [Fact]
    public void PlayerDisconnected_ReplacementRebindsBeforeGameThreadDrains_LeavesReplacementPartyActive()
    {
        var supersededPeer = (NetPeer)FormatterServices.GetUninitializedObject(typeof(NetPeer));
        var replacementPeer = new TestNetwork().CreatePeer();
        var player = CreatePlayer();
        var party = CreateParty(isActive: true);

        NetPeer? noPeer = null;
        var playerManager = new Mock<IPlayerManager>();
        playerManager.Setup(manager => manager.ClearPeer(supersededPeer)).Returns(player);
        playerManager.Setup(manager => manager.TryGetCurrentConnectedPeer(player.ControllerId, out noPeer)).Returns(false);

        var objectManager = new Mock<IObjectManager>();
        objectManager.Setup(manager => manager.TryGetObjectWithLogging(player.MobilePartyId, out party)).Returns(true);

        var partyVisuals = new Mock<IPartyVisualInterface>();
        var broker = new TestMessageBroker();
        using var handler = CreateHandler(broker, playerManager.Object, objectManager.Object, partyVisuals: partyVisuals.Object);

        var queue = new GameThread.QueueContext();
        using (GameThread.ActivateQueue(queue))
        {
            // Publish disconnect while no replacement is bound yet; the parking check must re-read on the game thread.
            broker.Publish(this, new PlayerDisconnected(supersededPeer, default));
            Assert.Equal(1, queue.Count);
        }

        playerManager.Setup(manager => manager.TryGetCurrentConnectedPeer(player.ControllerId, out replacementPeer)).Returns(true);

        using var drained = new ManualResetEventSlim(false);
        GameThread.EnqueueSafe(() =>
        {
            using (GameThread.ActivateQueue(queue))
                GameThread.Instance.Update(TimeSpan.Zero);
            drained.Set();
        });
        Assert.True(drained.Wait(TimeSpan.FromSeconds(5)), "queued disconnect handler did not drain on game thread");

        playerManager.Verify(manager => manager.ClearPeer(supersededPeer), Times.Once);
        Assert.Single(broker.GetMessagesFromType<PlayerConnectionStateChanged>());
        Assert.True(party.IsActive);
        Assert.True(party.IsVisible);
        partyVisuals.Verify(visuals => visuals.RemoveVisual(It.IsAny<MobileParty>()), Times.Never);
    }

    [Fact]
    public void CurrentPeerDisconnects_ParksPartyAfterBattleDespiteStalePeer()
    {
        var player = CreatePlayer();
        var party = CreateParty();
        var mapEvent = AttachToMapEvent(party);
        var network = new TestNetwork();
        var stalePeer = network.CreatePeer("10.0.0.8");
        var currentPeer = network.CreatePeer();

        var objectManager = new Mock<IObjectManager>();
        objectManager.Setup(manager => manager.TryGetObjectWithLogging(player.MobilePartyId, out party)).Returns(true);
        var playerManager = new PlayerManager(Mock.Of<ILogger>(), objectManager.Object, new ControllerIdProvider(), Mock.Of<IMessageBroker>());
        Assert.True(playerManager.AddPlayer(player));
        Assert.True(playerManager.TrySetPeer(player, stalePeer));
        Assert.True(playerManager.TrySetPeer(player, currentPeer));
        Assert.True(playerManager.TryGetCurrentConnectedPeer(player.ControllerId, out var connectedPeer));
        Assert.Same(currentPeer, connectedPeer);
        var broker = new TestMessageBroker();
        using var handler = CreateHandler(broker, playerManager, objectManager.Object);

        currentPeer.Disconnect();
        broker.Publish(this, new PlayerDisconnected(currentPeer, default));
        GameThread.Run(() => { }, blocking: true);
        Assert.Equal(ConnectionState.Connected, stalePeer.ConnectionState);
        Assert.True(playerManager.TryGetPlayer(stalePeer, out var staleRegistration));
        Assert.Same(player, staleRegistration);
        Assert.True(party.IsActive);
        Assert.Single(broker.GetMessagesFromType<PlayerDisconnectedFromMapEvent>());

        party.Party._mapEventSide = null;
        broker.Publish(this, new MapEventFinalized(mapEvent));

        Assert.False(party.IsActive);
        Assert.False(party.IsVisible);
    }

    [Fact]
    public void OfflineParkingAndOldPeerDisconnect_AcrossRegistrationReplacement_PublishesMapEventDisconnectOnce()
    {
        var player = CreatePlayer();
        var party = CreateParty();
        var mapEvent = AttachToMapEvent(party);
        var network = new TestNetwork();
        var oldPeer = network.CreatePeer();
        var objectManager = new Mock<IObjectManager>();
        objectManager.Setup(manager => manager.TryGetObjectWithLogging(player.MobilePartyId, out party)).Returns(true);
        var playerManager = new PlayerManager(Mock.Of<ILogger>(), objectManager.Object, new ControllerIdProvider(), Mock.Of<IMessageBroker>());
        Assert.True(playerManager.AddPlayer(player));
        Assert.True(playerManager.TrySetPeer(player, oldPeer));

        var broker = new TestMessageBroker();
        using var handler = CreateHandler(broker, playerManager, objectManager.Object);

        oldPeer.Disconnect();

        GameThread.Run(() =>
        {
            broker.Publish(this, new OfflinePlayerPartyParkingRequested(player, "rejoin bind failed"));
            Assert.True(playerManager.ReplacePlayer(player, CreatePlayer()));
        }, blocking: true);
        broker.Publish(this, new PlayerDisconnected(oldPeer, default));
        GameThread.Run(() => { }, blocking: true);

        var disconnect = Assert.Single(broker.GetMessagesFromType<PlayerDisconnectedFromMapEvent>());
        Assert.Same(mapEvent, disconnect.MapEvent);
        Assert.True(party.IsActive);

        party.Party._mapEventSide = null;
        broker.Publish(this, new MapEventFinalized(mapEvent));

        Assert.False(party.IsActive);
        Assert.False(party.IsVisible);
    }

    [Fact]
    public void QueuedParkingForFirstBattle_PreservesTheSecondBattlesDeferral()
    {
        var player = CreatePlayer();
        var party = CreateParty();
        var first = AttachToMapEvent(party);
        var objectManager = new Mock<IObjectManager>();
        objectManager.Setup(manager => manager.TryGetObjectWithLogging(player.MobilePartyId, out party)).Returns(true);
        var playerManager = new Mock<IPlayerManager>();
        playerManager.Setup(manager => manager.TryGetPlayer(player.ControllerId, out player)).Returns(true);

        var broker = new TestMessageBroker();
        using var handler = CreateHandler(broker, playerManager.Object, objectManager.Object);
        MapEvent? second = null;
        GameThread.Run(() =>
        {
            broker.Publish(this, new OfflinePlayerPartyParkingRequested(player, "peer dropped in the first battle"));
            broker.Publish(this, new MapEventFinalized(first));
            second = AttachToMapEvent(party);
            broker.Publish(this, new OfflinePlayerPartyParkingRequested(player, "rejoin bind failed in the second battle"));
        }, blocking: true);
        GameThread.Run(() => { }, blocking: true);

        Assert.NotNull(second);
        Assert.True(party.IsActive);
        var disconnects = broker.GetMessagesFromType<PlayerDisconnectedFromMapEvent>();
        Assert.Single(disconnects, message => ReferenceEquals(message.MapEvent, first));
        Assert.Single(disconnects, message => ReferenceEquals(message.MapEvent, second));

        party.Party._mapEventSide = null;
        broker.Publish(this, new MapEventFinalized(second));

        Assert.False(party.IsActive);
        Assert.False(party.IsVisible);
    }

    private static MapEvent AttachToMapEvent(MobileParty party)
    {
        var mapEvent = (MapEvent)FormatterServices.GetUninitializedObject(typeof(MapEvent));
        var side = (MapEventSide)FormatterServices.GetUninitializedObject(typeof(MapEventSide));
        AccessTools.Field(typeof(MapEventSide), "_mapEvent").SetValue(side, mapEvent);
        party.Party._mapEventSide = side;
        return mapEvent;
    }

    private static PlayerPartyVisibilityHandler CreateHandler(
        IMessageBroker broker,
        IPlayerManager playerManager,
        IObjectManager objectManager,
        IConnectionCollection? connections = null,
        IPartyVisualInterface? partyVisuals = null,
        ISiegeEventInterface? siegeEventInterface = null)
    {
        return new PlayerPartyVisibilityHandler(
            broker,
            playerManager,
            connections ?? Mock.Of<IConnectionCollection>(),
            objectManager,
            partyVisuals ?? Mock.Of<IPartyVisualInterface>(),
            siegeEventInterface ?? Mock.Of<ISiegeEventInterface>(),
            Mock.Of<IArmyLeaver>(),
            Mock.Of<IPartyDiplomaticHandlerCampaignBehaviorInterface>());
    }

    private static (Mock<IPlayerManager>, Mock<IConnectionCollection>, Mock<IObjectManager>)
        CreateReleaseMocks(
            Player player,
            MobileParty party,
            NetPeer peer,
            bool isConnected,
            bool isSynchronized)
    {
        var playerManager = new Mock<IPlayerManager>();
        playerManager.SetupGet(manager => manager.Players).Returns(new[] { player });
        playerManager.Setup(manager => manager.TryGetCurrentPlayer(peer, out player)).Returns(isConnected);
        playerManager.Setup(manager => manager.ClearPeer(peer)).Returns(player);
        playerManager.Setup(manager => manager.TryGetCurrentConnectedPeer(player.ControllerId, out peer)).Returns(isConnected);

        string partyId = player.MobilePartyId;
        var objectManager = new Mock<IObjectManager>();
        objectManager.Setup(manager => manager.TryGetIdWithLogging(party, out partyId)).Returns(true);

        var connectionCollection = new Mock<IConnectionCollection>();
        connectionCollection
            .Setup(collection => collection.HasCompletedCampaignSynchronization(peer))
            .Returns(isSynchronized);

        return (playerManager, connectionCollection, objectManager);
    }

    private static Player CreatePlayer() =>
        new Player("PlayerOne", "Hero_One", "Party_One", "Clan_One", "Character_One");

    private static Hero CreateActiveHero()
    {
        var hero = (Hero)FormatterServices.GetUninitializedObject(typeof(Hero));
        hero._heroState = Hero.CharacterStates.Active;
        return hero;
    }

    private static MobileParty CreateParty(bool isActive = true)
    {
        var party = (MobileParty)FormatterServices.GetUninitializedObject(typeof(MobileParty));
        party.Party = (PartyBase)FormatterServices.GetUninitializedObject(typeof(PartyBase));
        party.Party.MobileParty = party;
        party.IsActive = isActive;
        party._isVisible = true;
        return party;
    }
}
