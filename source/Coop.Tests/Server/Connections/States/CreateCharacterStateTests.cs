using Autofac;
using Common;
using Coop.Api.Messaging;
using Coop.Core.Client.Messages;
using Coop.Core.Client.Services.Heroes.Messages;
using Coop.Core.Server;
using Coop.Core.Server.Connections;
using Coop.Core.Server.Connections.Messages;
using Coop.Core.Server.Connections.States;
using Coop.Tests.Mocks;
using GameInterface.Services.AdvancedStart.Data;
using GameInterface.Services.AdvancedStart.Interfaces;
using GameInterface.Services.Entity;
using GameInterface.Services.GameState.Interfaces;
using GameInterface.Services.Heroes.Data;
using GameInterface.Services.Heroes.Interfaces;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using GameInterface.Services.Players.Messages;
using LiteNetLib;
using Moq;
using System;
using System.Linq;
using System.Runtime.Serialization;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using Xunit;
using Xunit.Abstractions;

namespace Coop.Tests.Server.Connections.States
{
    public class CreateCharacterStateTests
    {
        private const string TestCharacterObjectId = "CharacterObject_test";

        private readonly IConnectionLogic connectionLogic;
        private readonly NetPeer playerPeer;
        private readonly NetPeer differentPeer;
        private readonly ServerTestComponent serverComponent;

        public CreateCharacterStateTests(ITestOutputHelper output)
        {
            serverComponent = new ServerTestComponent(output);

            var container = serverComponent.Container;

            var network = container.Resolve<TestNetwork>();

            playerPeer = network.CreatePeer();
            differentPeer = network.CreatePeer();
            connectionLogic = container.Resolve<ConnectionLogic>(new TypedParameter(typeof(NetPeer), playerPeer));
        }

        [Fact]
        public void TransferSave_TransitionState_LoadingState()
        {
            connectionLogic.SetState<CreateCharacterState>();

            connectionLogic.TransferSave(serverComponent.BindPeerToPlayer(playerPeer));

            Assert.IsType<LoadingState>(connectionLogic.State);
        }

        [Fact]
        public void UnusedStatesMethods_DoNothing()
        {
            connectionLogic.SetState<CreateCharacterState>();

            connectionLogic.CreateCharacter();
            connectionLogic.Load();
            connectionLogic.EnterCampaign();
            connectionLogic.EnterMission();

            Assert.IsType<CreateCharacterState>(connectionLogic.State);
        }

        [Fact]
        public void NetworkTransferNewHero_SendsHeroIdsToJoiningPeer()
        {
            // Arrange
            SetupUnpackedHero();
            var currentState = connectionLogic.SetState<CreateCharacterState>();

            // Act
            var payload = new MessagePayload<NetworkTransferNewHero>(
                playerPeer, new NetworkTransferNewHero("MyId", Array.Empty<byte>()));
            currentState.Handle_NetworkTransferNewHero(payload);

            // Assert — the joining peer is sent the server-assigned ids, then we send the save and wait
            // for the client to load (LoadingState).
            var message = Assert.Single(
                serverComponent.TestNetwork.GetPeerMessagesFromType<NetworkHeroRecieved>(playerPeer));
            Assert.IsType<NetworkHeroRecieved>(message);
            Assert.IsType<LoadingState>(connectionLogic.State);
        }

        [Fact]
        public void NetworkTransferNewHero_BroadcastsNewHeroToOtherPeers()
        {
            // Arrange
            SetupUnpackedHero();
            var currentState = connectionLogic.SetState<CreateCharacterState>();
            byte[] heroData = { 1, 2, 3 };

            // Act
            var payload = new MessagePayload<NetworkTransferNewHero>(
                playerPeer, new NetworkTransferNewHero("MyId", heroData));
            currentState.Handle_NetworkTransferNewHero(payload);

            // Assert — every other connected peer is told a new player hero was created, and the broadcast Player
            // carries the new player's CharacterObject id so other clients register it instead of falling back to
            // the default character object.
            var message = Assert.Single(
                serverComponent.TestNetwork.GetPeerMessagesFromType<NetworkNewPlayerHeroCreated>(differentPeer));
            var created = Assert.IsType<NetworkNewPlayerHeroCreated>(message);
            Assert.Equal(TestCharacterObjectId, created.Player.CharacterObjectId);
            Assert.Equal(heroData, created.HeroData);
            Assert.Equal((uint)1, created.RegistrationHandles.Hero);
            Assert.Equal((uint)9, created.RegistrationHandles.PrisonRoster);
            serverComponent.Container.Resolve<Mock<IHeroInterface>>()
                .Verify(x => x.ServerUnpackHero(heroData), Times.Once);
            Assert.IsType<LoadingState>(connectionLogic.State);
        }

        [Fact]
        public void NetworkTransferNewHero_AnnouncesBeforeAuthoritativeServerSetup()
        {
            // Arrange
            var hero = SetupUnpackedHero();
            var heroInterfaceMock = serverComponent.Container.Resolve<Mock<IHeroInterface>>();
            var creationWasSentBeforeSetup = false;
            var joiningPeerWasAnsweredBeforeSetup = false;
            heroInterfaceMock
                .Setup(h => h.SetupServerHero(hero))
                .Callback(() =>
                {
                    creationWasSentBeforeSetup = serverComponent.TestNetwork.SentNetworkMessages
                        .TryGetValue(differentPeer.Id, out var messages) &&
                        messages.OfType<NetworkNewPlayerHeroCreated>().Any();
                    joiningPeerWasAnsweredBeforeSetup = serverComponent.TestNetwork.ImmediateSends.Count != 0;
                });
            var currentState = connectionLogic.SetState<CreateCharacterState>();

            // Act
            var payload = new MessagePayload<NetworkTransferNewHero>(
                playerPeer, new NetworkTransferNewHero("MyId", Array.Empty<byte>()));
            currentState.Handle_NetworkTransferNewHero(payload);

            // Assert
            Assert.True(creationWasSentBeforeSetup);
            Assert.False(joiningPeerWasAnsweredBeforeSetup);
            heroInterfaceMock.Verify(h => h.SetupServerHero(hero), Times.Once);
        }

        [Fact]
        public void NetworkTransferNewHero_ServerSetupFailureDisconnectsBeforeTransferSave()
        {
            // Arrange
            var hero = SetupUnpackedHero();
            var playerManagerMock = serverComponent.Container.Resolve<Mock<IPlayerManager>>();
            var rollbackMock = serverComponent.Container.Resolve<Mock<IPlayerCreationRollback>>();
            var registrationIds = new[] { "Hero_test", "MobileParty_test", "TroopRoster_MemberRoster_test" };
            rollbackMock
                .Setup(rollback => rollback.RollbackAnnounced(It.IsAny<Player>()))
                .Returns(registrationIds);
            Player registeredPlayer = null;
            playerManagerMock
                .Setup(p => p.AddPlayer(It.IsAny<Player>()))
                .Callback<Player>(player => registeredPlayer = player)
                .Returns(true);
            playerManagerMock
                .Setup(p => p.RemovePlayer(It.IsAny<Player>()))
                .Returns(true);
            serverComponent.Container.Resolve<Mock<IHeroInterface>>()
                .Setup(h => h.SetupServerHero(hero))
                .Throws(new InvalidOperationException("setup failed"));
            var currentState = connectionLogic.SetState<CreateCharacterState>();

            // Act
            var payload = new MessagePayload<NetworkTransferNewHero>(
                playerPeer, new NetworkTransferNewHero("MyId", Array.Empty<byte>()));
            currentState.Handle_NetworkTransferNewHero(payload);

            // Assert
            Assert.Equal(ConnectionState.ShutdownRequested, playerPeer.ConnectionState);
            Assert.DoesNotContain(
                serverComponent.TestNetwork.ImmediateSends,
                send => send.Payload is NetworkHeroRecieved);
            playerManagerMock.Verify(p => p.RemovePlayer(registeredPlayer), Times.Once);
            rollbackMock.Verify(rollback => rollback.RollbackAnnounced(registeredPlayer), Times.Once);

            var remoteMessages = serverComponent.TestNetwork.GetPeerMessages(differentPeer).ToList();
            Assert.Collection(
                remoteMessages,
                message => Assert.IsType<NetworkNewPlayerHeroCreated>(message),
                message =>
                {
                    var rollback = Assert.IsType<NetworkPlayerCreationRolledBack>(message);
                    Assert.Equal(registeredPlayer, rollback.Player);
                    Assert.Equal(registrationIds, rollback.RegistrationIds);
                });
            Assert.IsType<CreateCharacterState>(connectionLogic.State);
        }

        [Fact]
        public void NetworkTransferNewHero_ReplaysExistingPlayersToJoiner_ExceptItselfAndHost()
        {
            // Arrange — a pre-existing client, the host, and the joiner's own player are all in the registry.
            SetupUnpackedHero();
            var existingPlayer = new Player("OtherClient", "OtherHero", "OtherParty", "OtherClan", "OtherChar");
            var hostPlayer = new Player(CoopServer.ServerControllerId, "HostHero", "HostParty", "HostClan", "HostChar");
            var joinerPlayer = new Player("MyId", "MyHero", "MyParty", "MyClan", "MyChar");
            serverComponent.Container.Resolve<Mock<IPlayerManager>>()
                .Setup(p => p.Players)
                .Returns(new[] { existingPlayer, hostPlayer, joinerPlayer });

            var currentState = connectionLogic.SetState<CreateCharacterState>();

            // Act
            var payload = new MessagePayload<NetworkTransferNewHero>(
                playerPeer, new NetworkTransferNewHero("MyId", Array.Empty<byte>()));
            currentState.Handle_NetworkTransferNewHero(payload);

            // Assert — only the pre-existing client is replayed to the joiner (as a hero-blob-less
            // NetworkNewPlayerHeroCreated); the joiner's own player and the host are excluded.
            var replayed = serverComponent.TestNetwork
                .GetPeerMessagesFromType<NetworkNewPlayerHeroCreated>(playerPeer)
                .ToList();
            var message = Assert.Single(replayed);
            Assert.Equal(existingPlayer, message.Player);
            Assert.Empty(message.HeroData);
        }

        [Fact]
        public void NetworkTransferNewHero_UnregisteredCharacterObject_DisconnectsOnlyJoiningPeer()
        {
            // Arrange — the hero's CharacterObject is not registered, so TryCreatePlayer must fail to resolve its id
            // (like a missing hero/party/clan) and nothing is broadcast.
            SetupUnpackedHero(registerCharacterObject: false);
            var currentState = connectionLogic.SetState<CreateCharacterState>();
            var gameStateMock = serverComponent.Container.Resolve<Mock<IGameStateInterface>>();
            Assert.NotEqual(ConnectionState.ShutdownRequested, playerPeer.ConnectionState);

            // Act
            var payload = new MessagePayload<NetworkTransferNewHero>(
                playerPeer, new NetworkTransferNewHero("MyId", Array.Empty<byte>()));
            currentState.Handle_NetworkTransferNewHero(payload);

            // Assert — malformed join data ejects only that peer. The standalone server campaign remains
            // running, so its listener and public lobby are not torn down for every other player.
            Assert.Equal(ConnectionState.ShutdownRequested, playerPeer.ConnectionState);
            Assert.NotEqual(ConnectionState.ShutdownRequested, differentPeer.ConnectionState);
            gameStateMock.Verify(x => x.GoToMainMenu(), Times.Never);
            Assert.IsType<CreateCharacterState>(connectionLogic.State);
            Assert.Empty(serverComponent.TestNetwork.SentNetworkMessages);
        }

        [Fact]
        public void NetworkTransferNewHero_HandleCaptureFailureRollsBackPlayerGraph()
        {
            var hero = SetupUnpackedHero();
            var heroInterfaceMock = serverComponent.Container.Resolve<Mock<IHeroInterface>>();
            var rollbackMock = serverComponent.Container.Resolve<Mock<IPlayerCreationRollback>>();
            var missingHandles = default(PlayerRegistrationHandles);
            heroInterfaceMock
                .Setup(h => h.TryGetRegistrationHandles(hero, out missingHandles))
                .Returns(false);
            var currentState = connectionLogic.SetState<CreateCharacterState>();

            currentState.Handle_NetworkTransferNewHero(new MessagePayload<NetworkTransferNewHero>(
                playerPeer, new NetworkTransferNewHero("MyId", Array.Empty<byte>())));

            Assert.Equal(ConnectionState.ShutdownRequested, playerPeer.ConnectionState);
            rollbackMock.Verify(rollback => rollback.RollbackUnannounced(It.IsAny<Player>()), Times.Once);
            Assert.Empty(serverComponent.TestNetwork.SentNetworkMessages);
        }

        [Fact]
        public void NetworkTransferNewHero_ControllerAlreadyRegistered_DisconnectsWithoutAnnouncing()
        {
            // Arrange — two joins for one controller reached character creation before either
            // finished, so the registry refuses the second registration.
            SetupUnpackedHero();
            var playerRegistryMock = serverComponent.Container.Resolve<Mock<IPlayerManager>>();
            var rollbackMock = serverComponent.Container.Resolve<Mock<IPlayerCreationRollback>>();
            playerRegistryMock
                .Setup(p => p.AddPlayer(It.IsAny<Player>()))
                .Returns(false);
            var currentState = connectionLogic.SetState<CreateCharacterState>();

            // Act
            var payload = new MessagePayload<NetworkTransferNewHero>(
                playerPeer, new NetworkTransferNewHero("MyId", Array.Empty<byte>()));
            currentState.Handle_NetworkTransferNewHero(payload);

            // Assert — everything after AddPlayer assumes this peer owns the player it just
            // created. Roll back the unpacked graph and eject only this peer without announcing it.
            Assert.Equal(ConnectionState.ShutdownRequested, playerPeer.ConnectionState);
            Assert.NotEqual(ConnectionState.ShutdownRequested, differentPeer.ConnectionState);
            rollbackMock.Verify(rollback => rollback.RollbackUnannounced(It.IsAny<Player>()), Times.Once);
            playerRegistryMock.Verify(p => p.TrySetPeer(It.IsAny<Player>(), It.IsAny<NetPeer>()), Times.Never);
            Assert.Empty(serverComponent.TestNetwork.SentNetworkMessages);
            Assert.IsType<CreateCharacterState>(connectionLogic.State);
        }

        [Fact]
        public void NetworkTransferNewHero_DeniedWhileCreating_DisconnectsBeforeUnpacking()
        {
            // Arrange — the player was let in, then blacklisted or taken off the whitelist while creating a hero,
            // when no peer was bound yet for the change to disconnect.
            SetupUnpackedHero();
            var accessControl = serverComponent.Container.Resolve<Mock<IPlayerAccessControl>>();
            accessControl.Setup(control => control.DisconnectIfDenied(playerPeer, "MyId")).Returns(true);
            var heroInterfaceMock = serverComponent.Container.Resolve<Mock<IHeroInterface>>();
            var playerRegistryMock = serverComponent.Container.Resolve<Mock<IPlayerManager>>();
            var currentState = connectionLogic.SetState<CreateCharacterState>();

            // Act
            var payload = new MessagePayload<NetworkTransferNewHero>(
                playerPeer, new NetworkTransferNewHero("MyId", Array.Empty<byte>()));
            currentState.Handle_NetworkTransferNewHero(payload);

            // Assert — nothing is unpacked, registered, announced or sent
            accessControl.Verify(control => control.DisconnectIfDenied(playerPeer, "MyId"), Times.Once);
            heroInterfaceMock.Verify(hero => hero.ServerUnpackHero(It.IsAny<byte[]>()), Times.Never);
            playerRegistryMock.Verify(p => p.AddPlayer(It.IsAny<Player>()), Times.Never);
            Assert.Empty(serverComponent.TestNetwork.SentNetworkMessages);
            Assert.IsType<CreateCharacterState>(connectionLogic.State);
        }

        [Fact]
        public void NetworkTransferNewHero_DeniedBeforeTheBind_RollsBackWithoutAnnouncing()
        {
            // Arrange — the lists changed after the first check but before the peer was bound, so the change found
            // no peer to disconnect. Only the check at the bind sees it.
            var hero = SetupUnpackedHero();
            var playerRegistryMock = serverComponent.Container.Resolve<Mock<IPlayerManager>>();
            Player? registeredPlayer = null;
            playerRegistryMock
                .Setup(p => p.AddPlayer(It.IsAny<Player>()))
                .Callback<Player>(player => registeredPlayer = player)
                .Returns(true);
            playerRegistryMock.Setup(p => p.RemovePlayer(It.IsAny<Player>())).Returns(true);
            // Denied only once the peer is bound, so the test fails if the check ran before the bind.
            var accessControl = serverComponent.Container.Resolve<Mock<IPlayerAccessControl>>();
            accessControl.Setup(control => control.DisconnectIfDenied(playerPeer, "MyId"))
                .Returns(() => playerRegistryMock.Invocations.Any(call => call.Method.Name == nameof(IPlayerManager.TrySetPeer)));
            var rollbackMock = serverComponent.Container.Resolve<Mock<IPlayerCreationRollback>>();
            var currentState = connectionLogic.SetState<CreateCharacterState>();

            // Act
            currentState.Handle_NetworkTransferNewHero(new MessagePayload<NetworkTransferNewHero>(
                playerPeer, new NetworkTransferNewHero("MyId", Array.Empty<byte>())));

            // Assert
            accessControl.Verify(control => control.DisconnectIfDenied(playerPeer, "MyId"), Times.Exactly(2));
            Assert.NotNull(registeredPlayer);
            playerRegistryMock.Verify(p => p.TrySetPeer(registeredPlayer, playerPeer), Times.Once);
            playerRegistryMock.Verify(p => p.RemovePlayer(registeredPlayer), Times.Once);
            rollbackMock.Verify(rollback => rollback.RollbackUnannounced(registeredPlayer), Times.Once);
            serverComponent.Container.Resolve<Mock<IHeroInterface>>().Verify(service => service.SetupServerHero(hero), Times.Never);
            Assert.Empty(serverComponent.TestNetwork.SentNetworkMessages);
            Assert.False(serverComponent.TestNetwork.SentPackets.ContainsKey(playerPeer.Id));
            // The mocked denial disconnects nobody, so a peer still connected shows the rollback sent no second,
            // redundant disconnect after the denial's.
            Assert.NotEqual(ConnectionState.ShutdownRequested, playerPeer.ConnectionState);
        }

        [Fact]
        public void RequestAdvancedStartPolicy_CreatePolicyThrows_RepliesWithNullPolicy()
        {
            // Arrange
            serverComponent.Container.Resolve<Mock<IAdvancedStartInterface>>()
                .Setup(a => a.CreatePolicy())
                .Throws(new InvalidOperationException("policy failed"));
            var currentState = connectionLogic.SetState<CreateCharacterState>();

            // Act
            currentState.Handle_NetworkRequestAdvancedStartPolicy(new MessagePayload<NetworkRequestAdvancedStartPolicy>(
                playerPeer, new NetworkRequestAdvancedStartPolicy()));
            GameThread.Run(() => { }, blocking: true);

            // Assert: the joiner waits on this reply, so it still comes, with the window turned off.
            var reply = Assert.Single(serverComponent.TestNetwork.ImmediateSends, send => send.Payload is NetworkAdvancedStartPolicy);
            Assert.Equal(playerPeer, reply.Peer);
            Assert.Null(((NetworkAdvancedStartPolicy)reply.Payload).Policy);
        }

        [Theory]
        [InlineData(true, 0)]
        [InlineData(false, 1)]
        public void NetworkTransferNewHero_TellsJoinerOnlyWhenStartNotApplied(bool applied, int expectedNotices)
        {
            // Arrange
            var hero = SetupUnpackedHero();
            var selections = new[] { new AdvancedStartSelection("StartType", "outlaw") };
            serverComponent.Container.Resolve<Mock<IAdvancedStartInterface>>()
                .Setup(a => a.ApplySelections(hero, selections)).Returns(applied);
            var currentState = connectionLogic.SetState<CreateCharacterState>();

            // Act
            currentState.Handle_NetworkTransferNewHero(new MessagePayload<NetworkTransferNewHero>(
                playerPeer, new NetworkTransferNewHero("MyId", Array.Empty<byte>(), selections)));

            // Assert
            var notices = serverComponent.TestNetwork.GetPeerMessagesFromType<NetworkAdvancedStartNotApplied>(playerPeer);
            Assert.Equal(expectedNotices, notices.Count());
        }

        [Fact]
        public void NetworkTransferNewHero_DisconnectBetweenAddAndBind_RollsBackUnannouncedRegistration()
        {
            var hero = SetupUnpackedHero();
            var playerRegistry = serverComponent.Container.Resolve<Mock<IPlayerManager>>();
            var rollback = serverComponent.Container.Resolve<Mock<IPlayerCreationRollback>>();
            var manager = new PlayerManager(Mock.Of<Serilog.ILogger>(), Mock.Of<IObjectManager>(),
                new ControllerIdProvider(), Mock.Of<IMessageBroker>());
            Player addedPlayer = null;
            playerRegistry.Setup(registry => registry.AddPlayer(It.IsAny<Player>())).Returns((Player player) =>
            {
                bool added = manager.AddPlayer(player);
                addedPlayer = player;
                playerPeer.Disconnect();
                return added;
            });
            playerRegistry.Setup(registry => registry.TrySetPeer(It.IsAny<Player>(), It.IsAny<NetPeer>()))
                .Returns((Player player, NetPeer peer) => manager.TrySetPeer(player, peer));
            playerRegistry.Setup(registry => registry.RemovePlayer(It.IsAny<Player>()))
                .Returns((Player player) => manager.RemovePlayer(player));

            var state = connectionLogic.SetState<CreateCharacterState>();
            state.Handle_NetworkTransferNewHero(new MessagePayload<NetworkTransferNewHero>(
                playerPeer, new NetworkTransferNewHero("MyId", Array.Empty<byte>())));

            Assert.NotNull(addedPlayer);
            Assert.Empty(manager.Players);
            Assert.False(manager.TryGetPlayer(playerPeer, out _));
            rollback.Verify(handler => handler.RollbackUnannounced(addedPlayer), Times.Once);
            serverComponent.Container.Resolve<Mock<IHeroInterface>>().Verify(service => service.SetupServerHero(hero), Times.Never);
            Assert.Empty(serverComponent.TestNetwork.SentNetworkMessages);
            Assert.Equal(ConnectionState.ShutdownRequested, playerPeer.ConnectionState);
        }

        /// <summary>
        /// Configures the mocked <see cref="IHeroInterface.ServerUnpackHero"/> to return a hero whose
        /// hero/party/clan/character-object are registered in the (real) object manager, so
        /// <see cref="CreateCharacterState.Handle_NetworkTransferNewHero"/> can resolve their ids instead of
        /// early-returning.
        /// </summary>
        /// <param name="registerCharacterObject">
        /// When false, the hero's CharacterObject is left unregistered so TryCreatePlayer fails to resolve its id.
        /// </param>
        private Hero SetupUnpackedHero(bool registerCharacterObject = true)
        {
            var objectManager = serverComponent.Container.Resolve<IObjectManager>();
            var heroInterfaceMock = serverComponent.Container.Resolve<Mock<IHeroInterface>>();
            var playerRegistryMock = serverComponent.Container.Resolve<Mock<IPlayerManager>>();

            // Construct stubs without running constructors (no live campaign required) and wire the hero to a party,
            // clan, and character object. CreateCharacterState.TryCreatePlayer resolves ids for all four.
            var party = (MobileParty)FormatterServices.GetUninitializedObject(typeof(MobileParty));
            var hero = (Hero)FormatterServices.GetUninitializedObject(typeof(Hero));
            var clan = (Clan)FormatterServices.GetUninitializedObject(typeof(Clan));
            var characterObject = (CharacterObject)FormatterServices.GetUninitializedObject(typeof(CharacterObject));
            hero._partyBelongedTo = party;
            hero._clan = clan;
            hero._characterObject = characterObject;

            Assert.True(objectManager.AddExisting("Hero_test", hero));
            Assert.True(objectManager.AddExisting("MobileParty_test", party));
            Assert.True(objectManager.AddExisting("Clan_test", clan));
            if (registerCharacterObject)
                Assert.True(objectManager.AddExisting(TestCharacterObjectId, characterObject));

            heroInterfaceMock
                .Setup(h => h.ServerUnpackHero(It.IsAny<byte[]>()))
                .Returns(hero);
            var handles = new PlayerRegistrationHandles(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12);
            heroInterfaceMock
                .Setup(h => h.TryGetRegistrationHandles(hero, out handles))
                .Returns(true);
            // The join save only goes to a peer that still plays the player it was told, so the peer plays the added
            // player once this state binds it
            Player boundPlayer = null;
            playerRegistryMock
                .Setup(p => p.AddPlayer(It.IsAny<Player>()))
                .Returns(true);
            serverComponent.Container.Resolve<Mock<IAdvancedStartInterface>>()
                .Setup(a => a.ApplySelections(It.IsAny<Hero>(), It.IsAny<AdvancedStartSelection[]>()))
                .Returns(true);
            playerRegistryMock
                .Setup(p => p.TrySetPeer(It.IsAny<Player>(), It.IsAny<NetPeer>()))
                .Callback<Player, NetPeer>((player, _) => boundPlayer = player)
                .Returns(true);
            playerRegistryMock
                .Setup(p => p.TryGetCurrentPlayer(It.IsAny<NetPeer>(), out It.Ref<Player>.IsAny))
                .Callback((NetPeer peer, out Player current) => { current = boundPlayer; })
                .Returns(() => boundPlayer != null);

            return hero;
        }
    }
}
