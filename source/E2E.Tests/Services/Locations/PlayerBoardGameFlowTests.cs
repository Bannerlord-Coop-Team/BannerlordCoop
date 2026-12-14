using Common.Messaging;
using Common.Network;
using Common.Network.Messages;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Services.MapEvents;
using GameInterface.Services.Entity;
using GameInterface.Services.Locations.BoardGames;
using GameInterface.Services.Locations.BoardGames.Messages;
using GameInterface.Services.Players;
using HarmonyLib;
using LiteNetLib;
using SandBox.BoardGames;
using SandBox.BoardGames.MissionLogics;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.MountAndBlade.Source.Missions.Handlers;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Locations;

public sealed class PlayerBoardGameFlowTests : MapEventTestBase
{
    private const string InitiatorId = "BoardGameInitiator";
    private const string ReceiverId = "BoardGameReceiver";
    private const int Tablut = (int)CultureObject.BoardGameType.Tablut;

    private static readonly string[] ClientUiHandlers =
    {
        "Handle_NetworkPlayerBoardGameChallenge",
        "Handle_NetworkPlayerBoardGameStarted",
        "Handle_NetworkPlayerBoardGameChallengeDeclined",
    };

    public PlayerBoardGameFlowTests(ITestOutputHelper output) : base(output)
    {
    }

    [Fact]
    public void PlayerBoardGame_AcceptedChallenge_StartsAndRelaysOnlyParticipantMoves()
    {
        var harmony = PatchClientBoardGameUi("e2e.playerboardgame.clientui");

        try
        {
            var (initiatorClient, receiverClient) = SetUpBoardGamePlayers();

            var challenge = SendChallenge(initiatorClient);
            Assert.Equal(InitiatorId, challenge.InitiatorControllerId);
            Assert.Equal(ReceiverId, challenge.TargetControllerId);
            Assert.Equal(Tablut, challenge.BoardGameType);

            var started = AcceptChallenge(receiverClient, challenge);
            Assert.Equal(InitiatorId, started.InitiatorControllerId);
            Assert.Equal(ReceiverId, started.ResponderControllerId);
            Assert.Equal(Tablut, started.BoardGameType);

            Server.NetworkSentMessages.Clear();
            initiatorClient.Call(() => initiatorClient.Resolve<INetwork>().SendAll(
                new NetworkPlayerBoardGameMove(started.GameId, InitiatorId, fromIndex: 2, toIndex: 17)));

            var relayed = Server.NetworkSentMessages.GetMessages<NetworkPlayerBoardGameMove>().Single();
            Assert.Equal(started.GameId, relayed.GameId);
            Assert.Equal(InitiatorId, relayed.SenderControllerId);
            Assert.Equal(2, relayed.FromIndex);
            Assert.Equal(17, relayed.ToIndex);

            Server.NetworkSentMessages.Clear();
            receiverClient.Call(() => receiverClient.Resolve<INetwork>().SendAll(
                new NetworkPlayerBoardGameMove(started.GameId, InitiatorId, fromIndex: 2, toIndex: 17)));

            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerBoardGameMove>());

            receiverClient.Call(() => receiverClient.Resolve<INetwork>().SendAll(
                new NetworkPlayerBoardGameCancelled(started.GameId, ReceiverId)));

            var cancelled = Server.NetworkSentMessages.GetMessages<NetworkPlayerBoardGameCancelled>().Single();
            Assert.Equal(started.GameId, cancelled.GameId);
            Assert.Equal(ReceiverId, cancelled.SenderControllerId);

            Server.NetworkSentMessages.Clear();
            initiatorClient.Call(() => initiatorClient.Resolve<INetwork>().SendAll(
                new NetworkPlayerBoardGameMove(started.GameId, InitiatorId, fromIndex: 2, toIndex: 17)));

            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerBoardGameMove>());
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    [Fact]
    public void RequestFromSupersededInitiatorPeer_DoesNotCreateChallenge()
    {
        var harmony = PatchClientBoardGameUi("e2e.playerboardgame.stale.initiator");

        try
        {
            var (initiatorClient, _) = SetUpBoardGamePlayers();

            // The initiator reconnected, so its old peer is still bound but no longer current.
            Server.Call(() => Server.Resolve<IPlayerManager>().BindRegisteredPeer(
                InitiatorId, NetPeerExtensions.CreateConnectedPeer()));

            Server.NetworkSentMessages.Clear();
            initiatorClient.Call(() => initiatorClient.Resolve<INetwork>().SendAll(
                new NetworkRequestPlayerBoardGame(ReceiverId, Tablut)));

            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerBoardGameChallenge>());
            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerBoardGameChallengeDeclined>());
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    [Fact]
    public void PlayerBoardGameCompletion_UninstallsHandlerAndSuppressesNativePostGameConversation()
    {
        var handler = new ExplicitBoardGameHandler();

        Server.Call(() =>
        {
            var logic = new MissionBoardGameLogic { Handler = handler };
            var completeLocalGame = AccessTools.Method(typeof(PlayerBoardGameCoordinator), "CompleteLocalGame");
            var startConversationAfterGameEnd = AccessTools.Method(
                typeof(PlayerBoardGameCoordinator),
                "StartConversationAfterGameEndInternal");

            Assert.NotNull(completeLocalGame);
            Assert.NotNull(startConversationAfterGameEnd);
            completeLocalGame.Invoke(
                Server.Resolve<PlayerBoardGameCoordinator>(),
                new object[] { logic, GameOverEnum.PlayerOneWon });

            Assert.False((bool)startConversationAfterGameEnd.Invoke(
                Server.Resolve<PlayerBoardGameCoordinator>(),
                new object[] { logic }));
        });

        Assert.True(handler.Uninstalled);
    }

    [Theory]
    [InlineData(InitiatorId)]
    [InlineData(ReceiverId)]
    public void PlayerDisconnected_AfterPeerCleared_CancelsActiveGame(string leavingControllerId)
    {
        var harmony = PatchClientBoardGameUi("e2e.playerboardgame.disconnect.game");

        try
        {
            var (initiatorClient, receiverClient) = SetUpBoardGamePlayers();
            var started = AcceptChallenge(receiverClient, SendChallenge(initiatorClient));
            var leavingClient = leavingControllerId == InitiatorId ? initiatorClient : receiverClient;

            Server.NetworkSentMessages.Clear();
            DisconnectAfterPeerCleared(leavingClient.NetPeer);

            var cancelled = Server.NetworkSentMessages.GetMessages<NetworkPlayerBoardGameCancelled>().Single();
            Assert.Equal(started.GameId, cancelled.GameId);
            Assert.Equal(leavingControllerId, cancelled.SenderControllerId);
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    [Fact]
    public void PlayerDisconnected_AfterPeerCleared_DeclinesChallengeToDroppedTarget()
    {
        var harmony = PatchClientBoardGameUi("e2e.playerboardgame.disconnect.challenge");

        try
        {
            var (initiatorClient, receiverClient) = SetUpBoardGamePlayers();

            var challenge = SendChallenge(initiatorClient);

            Server.NetworkSentMessages.Clear();
            DisconnectAfterPeerCleared(receiverClient.NetPeer);

            var declined = Server.NetworkSentMessages.GetMessages<NetworkPlayerBoardGameChallengeDeclined>().Single();
            Assert.Equal(challenge.ChallengeId, declined.ChallengeId);
            Assert.Equal(InitiatorId, declined.InitiatorControllerId);
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    private static Harmony PatchClientBoardGameUi(string harmonyId)
    {
        var harmony = new Harmony(harmonyId);
        foreach (var handler in ClientUiHandlers)
        {
            harmony.Patch(
                AccessTools.Method(typeof(PlayerBoardGameCoordinator), handler),
                prefix: new HarmonyMethod(typeof(PlayerBoardGameFlowTests), nameof(SuppressClientBoardGameUi)));
        }

        return harmony;
    }

    private (EnvironmentInstance Initiator, EnvironmentInstance Receiver) SetUpBoardGamePlayers()
    {
        var clients = Clients.Take(2).ToArray();
        clients[0].Resolve<IControllerIdProvider>().SetControllerId(InitiatorId);
        clients[1].Resolve<IControllerIdProvider>().SetControllerId(ReceiverId);

        CreatePlayerHeroParty(InitiatorId);
        CreatePlayerHeroParty(ReceiverId);

        Server.Call(() =>
        {
            var playerManager = Server.Resolve<IPlayerManager>();
            playerManager.BindRegisteredPeer(InitiatorId, clients[0].NetPeer);
            playerManager.BindRegisteredPeer(ReceiverId, clients[1].NetPeer);
        }, MapEventDisabledMethods);

        return (clients[0], clients[1]);
    }

    private NetworkPlayerBoardGameChallenge SendChallenge(EnvironmentInstance initiatorClient)
    {
        Server.NetworkSentMessages.Clear();
        initiatorClient.Call(() => initiatorClient.Resolve<INetwork>().SendAll(
            new NetworkRequestPlayerBoardGame(ReceiverId, Tablut)));

        return Server.NetworkSentMessages.GetMessages<NetworkPlayerBoardGameChallenge>().Single();
    }

    private NetworkPlayerBoardGameStarted AcceptChallenge(EnvironmentInstance receiverClient, NetworkPlayerBoardGameChallenge challenge)
    {
        Server.NetworkSentMessages.Clear();
        receiverClient.Call(() => receiverClient.Resolve<INetwork>().SendAll(
            new NetworkRespondPlayerBoardGameChallenge(challenge.ChallengeId, accepted: true)));

        return Server.NetworkSentMessages.GetMessages<NetworkPlayerBoardGameStarted>().Single();
    }

    // Another disconnect handler can clear the peer binding before the coordinator sees the message.
    private void DisconnectAfterPeerCleared(NetPeer peer)
    {
        Server.Call(() =>
        {
            Assert.NotNull(Server.Resolve<IPlayerManager>().ClearPeer(peer));
            Server.Resolve<IMessageBroker>().Publish(this, new PlayerDisconnected(peer, default(DisconnectInfo)));
        });
    }

    public static bool SuppressClientBoardGameUi() => false;

    private sealed class ExplicitBoardGameHandler : IBoardGameHandler
    {
        public bool Uninstalled { get; private set; }

        void IBoardGameHandler.SwitchTurns()
        {
        }

        void IBoardGameHandler.DiceRoll(int roll)
        {
        }

        void IBoardGameHandler.Install()
        {
        }

        void IBoardGameHandler.Uninstall() => Uninstalled = true;

        void IBoardGameHandler.Activate()
        {
        }
    }
}
