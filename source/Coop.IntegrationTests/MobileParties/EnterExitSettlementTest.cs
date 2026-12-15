using Common.Util;
using Coop.Core.Client.Services.MobileParties.Handlers;
using Coop.Core.Client.Services.MobileParties.Messages;
using GameInterface.Services.MobileParties.Messages;
using Coop.Core.Server.Services.MobileParties.Messages;
using Coop.IntegrationTests.Environment;
using Coop.IntegrationTests.Environment.Instance;
using Coop.IntegrationTests.Kingdoms;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.Kingdoms;
using GameInterface.Services.MobileParties.Messages.Behavior;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using GameInterface.Services.Settlements.Interfaces;
using Moq;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Siege;

namespace Coop.IntegrationTests.MobileParties
{
    // Shares the serialized game-thread collection: every test that marks a game thread must be
    // serialized against the others, or two concurrently marked threads overwrite the single
    // process-wide registration.
    [Collection(KingdomSyncGameThreadCollection.Name)]
    public class EnterExitSettlementTest
    {
        internal TestEnvironment TestEnvironment { get; }

        public EnterExitSettlementTest()
        {
            TestEnvironment = new TestEnvironment();
        }

        /// <summary>
        /// Verify sending StartSettlementEncounterAttempted on one client applies the entry through
        /// ISettlementInterface.PartyEnterSettlement on every other client.
        /// </summary>
        [Fact]
        public void EnterSettlement_AppliesViaSettlementInterface_OnOtherClients()
        {
            // Arrange
            var client1 = TestEnvironment.Clients.First();

            // Register the same party/settlement on the server and all clients (consistent ids) so the
            // request resolves end-to-end and the receiving clients can apply the entry.
            var party = ObjectHelper.SkipConstructor<MobileParty>();
            var settlement = ObjectHelper.SkipConstructor<Settlement>();
            RegisterPartyForClient(client1, party, "party1");
            TestEnvironment.RegisterObjectInNetwork(settlement, "settlement1");

            // Act
            GameThreadTestRunner.Run(() =>
                client1.SimulateMessage(this, new StartSettlementEncounterAttempted(party, settlement)));

            // Assert
            foreach (var client in TestEnvironment.Clients.Where(c => c != client1))
            {
                client.Resolve<Mock<ISettlementInterface>>()
                    .Verify(s => s.PartyEnterSettlement(party, settlement), Times.Once);
            }
        }

        [Fact]
        public void EnterAttempts_WhileRequestPending_SendOneRequest()
        {
            var client1 = TestEnvironment.Clients.First();
            var party = ObjectHelper.SkipConstructor<MobileParty>();
            var settlement = ObjectHelper.SkipConstructor<Settlement>();
            TestEnvironment.RegisterObjectInNetwork(party, "party1");
            TestEnvironment.RegisterObjectInNetwork(settlement, "settlement1");
            var message = new StartSettlementEncounterAttempted(party, settlement);
            var router = client1.Resolve<TestNetworkRouter>();
            router.IsMessageRoutingEnabled = false;

            GameThreadTestRunner.Run(() =>
            {
                client1.SimulateMessage(this, message);
                client1.SimulateMessage(this, message);
            });

            Assert.Equal(1, client1.NetworkSentMessages.GetMessageCount<NetworkRequestStartSettlementEncounter>());
        }

        [Fact]
        public void EnterAttempt_WhileLeaveRequestPending_IsQueued()
        {
            var client1 = TestEnvironment.Clients.First();
            var party = ObjectHelper.SkipConstructor<MobileParty>();
            var settlement = ObjectHelper.SkipConstructor<Settlement>();
            TestEnvironment.RegisterObjectInNetwork(party, "party1");
            TestEnvironment.RegisterObjectInNetwork(settlement, "settlement1");
            var router = client1.Resolve<TestNetworkRouter>();
            router.IsMessageRoutingEnabled = false;

            GameThreadTestRunner.Run(() =>
            {
                client1.SimulateMessage(this, new EndSettlementEncounterAttempted(party));
                client1.SimulateMessage(this, new StartSettlementEncounterAttempted(party, settlement));
                client1.SimulateMessage(this, new EndSettlementEncounterAttempted(party));
            });

            Assert.Equal(1, client1.NetworkSentMessages.GetMessageCount<NetworkRequestEndSettlementEncounter>());
            Assert.Equal(0, client1.NetworkSentMessages.GetMessageCount<NetworkRequestStartSettlementEncounter>());
        }

        [Fact]
        public void SuppressedLeave_SendsQueuedEnterRequest()
        {
            var client1 = TestEnvironment.Clients.First();
            var party = ObjectHelper.SkipConstructor<MobileParty>();
            var settlement = ObjectHelper.SkipConstructor<Settlement>();
            TestEnvironment.RegisterObjectInNetwork(party, "party1");
            TestEnvironment.RegisterObjectInNetwork(settlement, "settlement1");
            client1.Resolve<TestNetworkRouter>().IsMessageRoutingEnabled = false;

            GameThreadTestRunner.Run(() =>
            {
                client1.SimulateMessage(this, new EndSettlementEncounterAttempted(party));
                client1.SimulateMessage(this, new StartSettlementEncounterAttempted(party, settlement));
                client1.SimulateMessage(
                    TestEnvironment.Server.NetPeer,
                    new NetworkSettlementEncounterLeaveResult(
                        Handle(client1, party),
                        SettlementEncounterLeaveOutcome.Suppressed));
            });

            Assert.Equal(1, client1.NetworkSentMessages.GetMessageCount<NetworkRequestEndSettlementEncounter>());
            Assert.Equal(1, client1.NetworkSentMessages.GetMessageCount<NetworkRequestStartSettlementEncounter>());

            GameThreadTestRunner.Run(() =>
                client1.SimulateMessage(
                    TestEnvironment.Server.NetPeer,
                    new NetworkStartSettlementEncounter(
                        new NetworkRequestStartSettlementEncounter(
                            Handle(client1, party), Handle(client1, settlement)))));

            client1.Resolve<Mock<ISettlementInterface>>()
                .Verify(s => s.StartSettlementEncounter(party, settlement), Times.Once);
        }

        [Fact]
        public void SuppressedLeave_AllowsNextLeaveRequest()
        {
            var client1 = TestEnvironment.Clients.First();
            var party = ObjectHelper.SkipConstructor<MobileParty>();
            TestEnvironment.RegisterObjectInNetwork(party, "party1");
            TestEnvironment.Server.Resolve<IKingdomCreationSettlementTracker>()
                .Track("party1", "settlement1");

            GameThreadTestRunner.Run(() =>
            {
                client1.SimulateMessage(this, new EndSettlementEncounterAttempted(party));
                client1.SimulateMessage(this, new EndSettlementEncounterAttempted(party));
            });

            Assert.Equal(2, client1.NetworkSentMessages.GetMessageCount<NetworkRequestEndSettlementEncounter>());
            Assert.Equal(
                2,
                TestEnvironment.Server.NetworkSentMessages
                    .GetMessages<NetworkSettlementEncounterLeaveResult>()
                    .Count(message => message.Outcome == SettlementEncounterLeaveOutcome.Suppressed));
            Assert.DoesNotContain(
                TestEnvironment.Server.NetworkSentMessages.GetMessages<NetworkSettlementEncounterLeaveResult>(),
                message => message.Outcome == SettlementEncounterLeaveOutcome.Applied);
        }

        [Fact]
        public void SuppressedLeave_AppliesDeferredApprovedEnter()
        {
            var client1 = TestEnvironment.Clients.First();
            var party = ObjectHelper.SkipConstructor<MobileParty>();
            var settlement = ObjectHelper.SkipConstructor<Settlement>();
            TestEnvironment.RegisterObjectInNetwork(party, "party1");
            TestEnvironment.RegisterObjectInNetwork(settlement, "settlement1");
            client1.Resolve<TestNetworkRouter>().IsMessageRoutingEnabled = false;

            GameThreadTestRunner.Run(() =>
            {
                client1.SimulateMessage(this, new StartSettlementEncounterAttempted(party, settlement));
                client1.SimulateMessage(this, new EndSettlementEncounterAttempted(party));
                client1.SimulateMessage(
                    TestEnvironment.Server.NetPeer,
                    new NetworkStartSettlementEncounter(
                        new NetworkRequestStartSettlementEncounter(
                            Handle(client1, party), Handle(client1, settlement))));
            });

            client1.Resolve<Mock<ISettlementInterface>>()
                .Verify(s => s.StartSettlementEncounter(party, settlement), Times.Never);

            GameThreadTestRunner.Run(() =>
                client1.SimulateMessage(
                    TestEnvironment.Server.NetPeer,
                    new NetworkSettlementEncounterLeaveResult(
                        Handle(client1, party),
                        SettlementEncounterLeaveOutcome.Suppressed)));

            client1.Resolve<Mock<ISettlementInterface>>()
                .Verify(s => s.StartSettlementEncounter(party, settlement), Times.Once);
        }

        [Fact]
        public void ConfirmedLeave_DiscardsDeferredApprovedEnter()
        {
            var client1 = TestEnvironment.Clients.First();
            var party = ObjectHelper.SkipConstructor<MobileParty>();
            var settlement = ObjectHelper.SkipConstructor<Settlement>();
            TestEnvironment.RegisterObjectInNetwork(party, "party1");
            TestEnvironment.RegisterObjectInNetwork(settlement, "settlement1");
            client1.Resolve<TestNetworkRouter>().IsMessageRoutingEnabled = false;
            var settlementMock = client1.Resolve<Mock<ISettlementInterface>>();

            GameThreadTestRunner.Run(() =>
            {
                client1.SimulateMessage(this, new StartSettlementEncounterAttempted(party, settlement));
                client1.SimulateMessage(this, new EndSettlementEncounterAttempted(party));
            });
            Assert.Equal(0, StartCallCount());

            GameThreadTestRunner.Run(() =>
                client1.SimulateMessage(
                    TestEnvironment.Server.NetPeer,
                    new NetworkStartSettlementEncounter(
                        new NetworkRequestStartSettlementEncounter(
                            Handle(client1, party), Handle(client1, settlement)))));
            Assert.Equal(0, StartCallCount());

            GameThreadTestRunner.Run(() =>
                client1.SimulateMessage(
                    TestEnvironment.Server.NetPeer,
                    new NetworkSettlementEncounterLeaveResult(
                        Handle(client1, party),
                        SettlementEncounterLeaveOutcome.Applied)));
            Assert.Equal(0, StartCallCount());

            GameThreadTestRunner.Run(() =>
                client1.SimulateMessage(
                    TestEnvironment.Server.NetPeer,
                    new NetworkSettlementEncounterLeaveResult(
                        Handle(client1, party),
                        SettlementEncounterLeaveOutcome.Suppressed)));

            Assert.Equal(0, StartCallCount());

            int StartCallCount() => settlementMock.Invocations.Count(
                invocation => invocation.Method.Name == nameof(ISettlementInterface.StartSettlementEncounter));
        }

        [Fact]
        public void RejectedEnterAttempt_AllowsNextRequestAfterRetryDelay()
        {
            var client1 = TestEnvironment.Clients.First();
            var party = ObjectHelper.SkipConstructor<MobileParty>();
            var settlement = ObjectHelper.SkipConstructor<Settlement>();
            TestEnvironment.RegisterObjectInNetwork(party, "party1");
            TestEnvironment.RegisterObjectInNetwork(settlement, "settlement1");
            var router = client1.Resolve<TestNetworkRouter>();
            router.IsMessageRoutingEnabled = false;
            long now = 0;
            client1.Resolve<ClientSettlementExitEnterHandler>().Timestamp = () => now;

            GameThreadTestRunner.Run(() =>
                client1.SimulateMessage(this, new StartSettlementEncounterAttempted(party, settlement)));

            // The refusal arrives a tick after the request, and the wait starts when it arrives.
            long rejectedAt = 1;
            now = rejectedAt;
            GameThreadTestRunner.Run(() =>
                client1.SimulateMessage(
                    TestEnvironment.Server.NetPeer,
                    new NetworkSettlementEncounterRejected(
                        new NetworkRequestStartSettlementEncounter(
                            Handle(client1, party), Handle(client1, settlement)))));

            now = rejectedAt + ClientSettlementExitEnterHandler.RejectedEntryRetryTicks - 1;
            GameThreadTestRunner.Run(() =>
                client1.SimulateMessage(this, new StartSettlementEncounterAttempted(party, settlement)));

            Assert.Equal(1, client1.NetworkSentMessages.GetMessageCount<NetworkRequestStartSettlementEncounter>());

            now = rejectedAt + ClientSettlementExitEnterHandler.RejectedEntryRetryTicks;
            GameThreadTestRunner.Run(() =>
                client1.SimulateMessage(this, new StartSettlementEncounterAttempted(party, settlement)));

            Assert.Equal(2, client1.NetworkSentMessages.GetMessageCount<NetworkRequestStartSettlementEncounter>());
        }

        [Fact]
        public void StaleEnterResponse_DoesNotClearOrApplyPendingRequest()
        {
            var client1 = TestEnvironment.Clients.First();
            var party = ObjectHelper.SkipConstructor<MobileParty>();
            var pendingSettlement = ObjectHelper.SkipConstructor<Settlement>();
            var staleSettlement = ObjectHelper.SkipConstructor<Settlement>();
            TestEnvironment.RegisterObjectInNetwork(party, "party1");
            TestEnvironment.RegisterObjectInNetwork(pendingSettlement, "settlement1");
            TestEnvironment.RegisterObjectInNetwork(staleSettlement, "settlement2");
            var router = client1.Resolve<TestNetworkRouter>();
            router.IsMessageRoutingEnabled = false;

            GameThreadTestRunner.Run(() =>
                client1.SimulateMessage(
                    this,
                    new StartSettlementEncounterAttempted(party, pendingSettlement)));

            GameThreadTestRunner.Run(() =>
                client1.SimulateMessage(
                    TestEnvironment.Server.NetPeer,
                    new NetworkStartSettlementEncounter(
                        new NetworkRequestStartSettlementEncounter(
                            Handle(client1, party), Handle(client1, staleSettlement)))));
            GameThreadTestRunner.Run(() =>
                client1.SimulateMessage(
                    this,
                    new StartSettlementEncounterAttempted(party, staleSettlement)));

            client1.Resolve<Mock<ISettlementInterface>>()
                .Verify(s => s.StartSettlementEncounter(It.IsAny<MobileParty>(), It.IsAny<Settlement>()), Times.Never);
            Assert.Equal(1, client1.NetworkSentMessages.GetMessageCount<NetworkRequestStartSettlementEncounter>());
        }

        [Fact]
        public void EnterSettlement_PartyAlreadyInMapEvent_IsRejectedBeforeBroadcast()
        {
            var client1 = TestEnvironment.Clients.First();
            var party = ObjectHelper.SkipConstructor<MobileParty>();
            party.Party = ObjectHelper.SkipConstructor<PartyBase>();
            party.Party.MobileParty = party;
            party.Party._mapEventSide = ObjectHelper.SkipConstructor<MapEventSide>();
            var settlement = ObjectHelper.SkipConstructor<Settlement>();
            RegisterPartyForClient(client1, party, "party1");
            TestEnvironment.RegisterObjectInNetwork(settlement, "settlement1");
            TestEnvironment.Server.NetworkSentMessages.Clear();

            GameThreadTestRunner.Run(() =>
                client1.SimulateMessage(this, new StartSettlementEncounterAttempted(party, settlement)));

            TestEnvironment.Server.Resolve<Mock<ISettlementInterface>>()
                .Verify(s => s.PartyEnterSettlement(It.IsAny<MobileParty>(), It.IsAny<Settlement>()), Times.Never);
            Assert.Equal(
                1,
                TestEnvironment.Server.NetworkSentMessages.GetMessageCount<NetworkSettlementEncounterRejected>());
            var informationMessage = Assert.Single(
                TestEnvironment.Server.NetworkSentMessages.GetMessages<SendInformationMessage>());
            Assert.Equal(
                "Unable to enter the settlement: your party is already in a map event.",
                informationMessage.Text);
            Assert.Equal(0, TestEnvironment.Server.NetworkSentMessages.GetMessageCount<NetworkPartyEnterSettlement>());
        }

        [Fact]
        public void EnterSettlement_PartyAlreadyInDifferentSettlement_IsRejected()
        {
            var client1 = TestEnvironment.Clients.First();
            var party = ObjectHelper.SkipConstructor<MobileParty>();
            var currentSettlement = ObjectHelper.SkipConstructor<Settlement>();
            var requestedSettlement = ObjectHelper.SkipConstructor<Settlement>();
            party._currentSettlement = currentSettlement;
            RegisterPartyForClient(client1, party, "party1");
            TestEnvironment.RegisterObjectInNetwork(currentSettlement, "settlement1");
            TestEnvironment.RegisterObjectInNetwork(requestedSettlement, "settlement2");
            TestEnvironment.Server.NetworkSentMessages.Clear();

            GameThreadTestRunner.Run(() =>
                client1.SimulateMessage(
                    this,
                    new StartSettlementEncounterAttempted(party, requestedSettlement)));

            TestEnvironment.Server.Resolve<Mock<ISettlementInterface>>()
                .Verify(s => s.PartyEnterSettlement(It.IsAny<MobileParty>(), It.IsAny<Settlement>()), Times.Never);
            Assert.Equal(
                1,
                TestEnvironment.Server.NetworkSentMessages.GetMessageCount<NetworkSettlementEncounterRejected>());
            var informationMessage = Assert.Single(
                TestEnvironment.Server.NetworkSentMessages.GetMessages<SendInformationMessage>());
            Assert.Equal(
                "Unable to enter the settlement: your party is already inside another settlement.",
                informationMessage.Text);
            Assert.Equal(0, TestEnvironment.Server.NetworkSentMessages.GetMessageCount<NetworkPartyEnterSettlement>());
        }

        [Fact]
        public void EnterSettlement_PartyAlreadyInRequestedSettlement_AcknowledgesWithoutReapplyingEntry()
        {
            var client1 = TestEnvironment.Clients.First();
            var party = ObjectHelper.SkipConstructor<MobileParty>();
            var settlement = ObjectHelper.SkipConstructor<Settlement>();
            party._currentSettlement = settlement;
            RegisterPartyForClient(client1, party, "party1");
            TestEnvironment.RegisterObjectInNetwork(settlement, "settlement1");
            TestEnvironment.Server.NetworkSentMessages.Clear();

            GameThreadTestRunner.Run(() =>
                client1.SimulateMessage(
                    this,
                    new StartSettlementEncounterAttempted(party, settlement)));

            TestEnvironment.Server.Resolve<Mock<ISettlementInterface>>()
                .Verify(s => s.PartyEnterSettlement(It.IsAny<MobileParty>(), It.IsAny<Settlement>()), Times.Never);
            Assert.Equal(1, TestEnvironment.Server.NetworkSentMessages.GetMessageCount<NetworkStartSettlementEncounter>());
            Assert.Equal(0, TestEnvironment.Server.NetworkSentMessages.GetMessageCount<NetworkPartyEnterSettlement>());
        }

        [Fact]
        public void EnterHideout_PlayersCanEnterTogetherAndLeaveIndependently()
        {
            var clients = TestEnvironment.Clients.ToArray();
            var firstClient = clients[0];
            var secondClient = clients[1];
            var firstParty = ObjectHelper.SkipConstructor<MobileParty>();
            firstParty.Party = ObjectHelper.SkipConstructor<PartyBase>();
            var secondParty = ObjectHelper.SkipConstructor<MobileParty>();
            secondParty.Party = ObjectHelper.SkipConstructor<PartyBase>();
            var hideout = ObjectHelper.SkipConstructor<Settlement>();
            hideout.Hideout = ObjectHelper.SkipConstructor<Hideout>();
            RegisterPartyForClient(firstClient, firstParty, "party1", "player1");
            RegisterPartyForClient(secondClient, secondParty, "party2", "player2");
            TestEnvironment.RegisterObjectInNetwork(hideout, "hideout1");

            var settlementInterface = TestEnvironment.Server.Resolve<Mock<ISettlementInterface>>();
            settlementInterface
                .Setup(service => service.PartyEnterSettlement(firstParty, hideout))
                .Callback(() => firstParty._currentSettlement = hideout);
            settlementInterface
                .Setup(service => service.PartyEnterSettlement(secondParty, hideout))
                .Callback(() => secondParty._currentSettlement = hideout);
            settlementInterface
                .Setup(service => service.PartyLeaveSettlement(firstParty))
                .Callback(() => firstParty._currentSettlement = null);

            GameThreadTestRunner.Run(() =>
                firstClient.SimulateMessage(
                    this,
                    new StartSettlementEncounterAttempted(firstParty, hideout)));

            Assert.Same(hideout, firstParty.CurrentSettlement);

            GameThreadTestRunner.Run(() =>
                secondClient.SimulateMessage(
                    this,
                    new StartSettlementEncounterAttempted(secondParty, hideout)));

            Assert.Same(hideout, secondParty.CurrentSettlement);
            Assert.Equal(
                0,
                TestEnvironment.Server.NetworkSentMessages.GetMessageCount<NetworkSettlementEncounterRejected>());

            GameThreadTestRunner.Run(() =>
                firstClient.SimulateMessage(this, new EndSettlementEncounterAttempted(firstParty)));
            Assert.Null(firstParty.CurrentSettlement);
            Assert.Same(hideout, secondParty.CurrentSettlement);
            Assert.Equal(
                1,
                secondClient.NetworkSentMessages.GetMessageCount<NetworkRequestStartSettlementEncounter>());
        }

        /// <summary>
        /// Starting an encounter with a besieged settlement must leave the party outside until the player
        /// chooses a valid siege action, matching vanilla's settlement-encounter flow.
        /// </summary>
        [Fact]
        public void EnterSettlement_BesiegedSettlement_DoesNotApplyEntry()
        {
            var client1 = TestEnvironment.Clients.First();
            var party = ObjectHelper.SkipConstructor<MobileParty>();
            var settlement = ObjectHelper.SkipConstructor<Settlement>();
            settlement.SiegeEvent = ObjectHelper.SkipConstructor<SiegeEvent>();
            RegisterPartyForClient(client1, party, "party1");
            TestEnvironment.RegisterObjectInNetwork(settlement, "settlement1");

            GameThreadTestRunner.Run(() =>
                client1.SimulateMessage(this, new StartSettlementEncounterAttempted(party, settlement)));

            client1.Resolve<Mock<ISettlementInterface>>()
                .Verify(s => s.StartSettlementEncounter(party, settlement), Times.Once);
            TestEnvironment.Server.Resolve<Mock<ISettlementInterface>>()
                .Verify(s => s.PartyEnterSettlement(It.IsAny<MobileParty>(), It.IsAny<Settlement>()), Times.Never);
            foreach (var client in TestEnvironment.Clients.Where(client => client != client1))
            {
                client.Resolve<Mock<ISettlementInterface>>()
                    .Verify(s => s.PartyEnterSettlement(It.IsAny<MobileParty>(), It.IsAny<Settlement>()), Times.Never);
            }
        }

        /// <summary>
        /// Verify sending EndSettlementEncounterAttempted on one client applies the exit through
        /// ISettlementInterface.PartyLeaveSettlement on every other client.
        /// </summary>
        [Fact]
        public void LeaveSettlement_AppliesViaSettlementInterface_OnOtherClients()
        {
            // Arrange
            var client1 = TestEnvironment.Clients.First();

            var party = ObjectHelper.SkipConstructor<MobileParty>();
            party.Party = ObjectHelper.SkipConstructor<PartyBase>();
            RegisterPartyForClient(client1, party, "party1");

            // Act
            GameThreadTestRunner.Run(() =>
                client1.SimulateMessage(this, new EndSettlementEncounterAttempted(party)));

            // Assert
            foreach (var client in TestEnvironment.Clients.Where(c => c != client1))
            {
                client.Resolve<Mock<ISettlementInterface>>()
                    .Verify(s => s.PartyLeaveSettlement(party), Times.Once);
            }
        }

        [Fact]
        public void SetSailLeave_LeavesAndSetsSailInOneCall_OnServer()
        {
            var client1 = TestEnvironment.Clients.First();
            var party = ObjectHelper.SkipConstructor<MobileParty>();
            party.Party = ObjectHelper.SkipConstructor<PartyBase>();
            var settlement = ObjectHelper.SkipConstructor<Settlement>();
            RegisterPartyForClient(client1, party, "party1");
            TestEnvironment.RegisterObjectInNetwork(settlement, "settlement1");
            party._currentSettlement = settlement;

            GameThreadTestRunner.Run(() =>
                client1.SimulateMessage(this, new EndSettlementEncounterAttempted(party, SettlementLeaveType.SetSail)));

            Assert.Equal(SettlementLeaveType.SetSail,
                Assert.Single(client1.NetworkSentMessages.GetMessages<NetworkRequestEndSettlementEncounter>()).LeaveType);

            var serverSettlementInterface = TestEnvironment.Server.Resolve<Mock<ISettlementInterface>>();
            serverSettlementInterface.Verify(s => s.PartyLeaveAndSetSail(party), Times.Once);
            serverSettlementInterface.Verify(s => s.PartyLeaveSettlement(party), Times.Never);
            serverSettlementInterface.Verify(s => s.PartyDisembark(party, settlement), Times.Never);
        }

        [Fact]
        public void DisembarkLeave_DisembarksAtLeftSettlementBeforeLeaving_OnServer()
        {
            var client1 = TestEnvironment.Clients.First();
            var party = ObjectHelper.SkipConstructor<MobileParty>();
            party.Party = ObjectHelper.SkipConstructor<PartyBase>();
            var settlement = ObjectHelper.SkipConstructor<Settlement>();
            RegisterPartyForClient(client1, party, "party1");
            TestEnvironment.RegisterObjectInNetwork(settlement, "settlement1");
            party._currentSettlement = settlement;

            var serverSettlementInterface = TestEnvironment.Server.Resolve<Mock<ISettlementInterface>>();
            var calls = new List<string>();
            serverSettlementInterface.Setup(s => s.PartyDisembark(party, settlement)).Callback(() => calls.Add("disembark"));
            serverSettlementInterface.Setup(s => s.PartyLeaveSettlement(party)).Callback(() => calls.Add("leave"));

            GameThreadTestRunner.Run(() =>
                client1.SimulateMessage(this, new EndSettlementEncounterAttempted(party, SettlementLeaveType.Disembark)));

            Assert.Equal(SettlementLeaveType.Disembark,
                Assert.Single(client1.NetworkSentMessages.GetMessages<NetworkRequestEndSettlementEncounter>()).LeaveType);
            Assert.Equal(new[] { "disembark", "leave" }, calls);
            serverSettlementInterface.Verify(s => s.PartyLeaveAndSetSail(party), Times.Never);
        }

        private void RegisterPartyForClient(
            EnvironmentInstance client,
            MobileParty party,
            string partyId,
            string controllerId = "player1")
        {
            TestEnvironment.RegisterObjectInNetwork(party, partyId);
            TestEnvironment.Server.Call(() =>
            {
                var playerManager = TestEnvironment.Server.Resolve<IPlayerManager>();
                var player = new Player(
                    controllerId,
                    string.Empty,
                    partyId,
                    string.Empty,
                    string.Empty);
                Assert.True(playerManager.AddPlayer(player));
                Assert.True(playerManager.TrySetPeer(player, client.NetPeer));
            });
        }

        private static uint Handle(EnvironmentInstance instance, object value)
        {
            Assert.True(instance.Resolve<GameInterface.Services.ObjectManager.IObjectManager>()
                .TryGetHandle(value, out var handle));
            return handle;
        }
    }
}
