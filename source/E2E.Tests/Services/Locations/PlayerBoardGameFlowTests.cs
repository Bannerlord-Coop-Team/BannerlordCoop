using Coop.Api.Messaging;
using Common.Network;
using Common.Network.Messages;
using Common.Util;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.MockEngine;
using E2E.Tests.Services.MapEvents;
using GameInterface.Services.Entity;
using GameInterface.Services.Locations.BoardGames;
using GameInterface.Services.Locations.BoardGames.Messages;
using GameInterface.Services.Players;
using HarmonyLib;
using Helpers;
using LiteNetLib;
using SandBox;
using SandBox.BoardGames;
using SandBox.BoardGames.MissionLogics;
using SandBox.CampaignBehaviors;
using System;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.Missions;
using TaleWorlds.MountAndBlade.Source.Missions.Handlers;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Locations;

public sealed class PlayerBoardGameFlowTests : MapEventTestBase
{
    private const string InitiatorId = "BoardGameInitiator";
    private const string TargetId = "BoardGameTarget";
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
        using var _ = PatchClientBoardGameUi();

        var (initiatorClient, targetClient) = SetUpBoardGamePlayers();

        var challenge = SendChallenge(initiatorClient);
        Assert.Equal(InitiatorId, challenge.InitiatorControllerId);
        Assert.Equal(TargetId, challenge.TargetControllerId);
        Assert.Equal(Tablut, challenge.BoardGameType);

        var started = AcceptChallenge(targetClient, challenge);
        Assert.Equal(InitiatorId, started.InitiatorControllerId);
        Assert.Equal(TargetId, started.ResponderControllerId);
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
        targetClient.Call(() => targetClient.Resolve<INetwork>().SendAll(
            new NetworkPlayerBoardGameMove(started.GameId, InitiatorId, fromIndex: 2, toIndex: 17)));

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerBoardGameMove>());

        targetClient.Call(() => targetClient.Resolve<INetwork>().SendAll(
            new NetworkPlayerBoardGameCancelled(started.GameId, TargetId)));

        var cancelled = Server.NetworkSentMessages.GetMessages<NetworkPlayerBoardGameCancelled>().Single();
        Assert.Equal(started.GameId, cancelled.GameId);
        Assert.Equal(TargetId, cancelled.SenderControllerId);

        Server.NetworkSentMessages.Clear();
        initiatorClient.Call(() => initiatorClient.Resolve<INetwork>().SendAll(
            new NetworkPlayerBoardGameMove(started.GameId, InitiatorId, fromIndex: 2, toIndex: 17)));

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerBoardGameMove>());
    }

    [Fact]
    public void TavernWin_WithReplicatedGambler_PaysBetAndEndsGame()
    {
        const string controllerId = "TavernBoardGamePlayer";
        const int bet = 100;
        const int startingGold = 1000;
        using var fixture = new MissionEngineFixture();
        var client = Clients.First();
        var (heroId, partyId) = CreatePlayerHeroParty(controllerId);
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        Server.Call(() =>
        {
            Server.Resolve<IPlayerManager>().BindRegisteredPeer(controllerId, client.NetPeer);
            Server.GetRegisteredObject<Hero>(heroId).Gold = startingGold;
        }, MapEventDisabledMethods);

        var handler = new ExplicitBoardGameHandler();
        var logic = new MissionBoardGameLogic { Handler = handler };
        var behavior = new BoardGameCampaignBehavior();
        Exception? completionError = null;
        client.Call(() =>
        {
            var mission = fixture.CreateMission(client);
            mission.MainAgent = mission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.Player));
            var character = ObjectHelper.SkipConstructor<CharacterObject>();
            character._occupation = Occupation.TavernGameHost;
            var gambler = mission.SpawnAgent(new AgentBuildData(character).Controller(AgentControllerType.None));
            gambler.AddComponent(new CampaignAgentComponent(gambler) { AgentNavigator = new AgentNavigator(gambler) });

            logic.Mission = mission.Shell;
            logic.SetBoardGame(CultureObject.BoardGameType.Tablut);
            mission.Shell.MissionBehaviors.Add(logic);
            // Harmony can inline the mission getters past the mock engine.
            mission.Shell._activeAgents = new AgentList(mission.Agents);
            mission.Shell._mainAgent = mission.MainAgent;
            var previousMission = Mission._current;
            var previousMainParty = MobileParty.MainParty;
            var conversation = Campaign.Current.ConversationManager._conversationAgents;
            try
            {
                Mission._current = mission.Shell;
                var party = client.GetRegisteredObject<MobileParty>(partyId);
                party._currentSettlement = client.GetRegisteredObject<Settlement>(settlementId);
                Campaign.Current.MainParty = party;
                conversation.Add(gambler);
                logic.DetectOpposingAgent();
                conversation.Remove(gambler);

                behavior.RegisterEvents();
                behavior.SetBetAmount(bet);
                logic.IsGameInProgress = true;
                completionError = Record.Exception(() => logic.SetGameOver(GameOverEnum.PlayerOneWon));
            }
            finally
            {
                conversation.Remove(gambler);
                Campaign.Current.MainParty = previousMainParty;
                Mission._current = previousMission;
            }
        });

        var payout = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkBoardGameTavernResult>());
        Assert.Equal(bet, payout.BetAmount);
        Assert.Equal(BoardGameHelper.BoardGameState.Win, payout.GameOver);
        Assert.Null(completionError);
        Assert.Equal(0, behavior._betAmount);
        Assert.Equal(0, logic.BetAmount);
        Assert.True(handler.Uninstalled);
        Assert.False(logic.IsGameInProgress);
        Assert.Null(logic.OpposingAgent);

        Server.Call(() => Assert.Equal(startingGold + bet, Server.GetRegisteredObject<Hero>(heroId).Gold));
    }

    [Fact]
    public void PlayerBoardGameLoss_UninstallsHandlerAndLeavesNoPostGameConversation()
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
                new object[] { logic, GameOverEnum.PlayerTwoWon });

            Assert.Equal(BoardGameHelper.BoardGameState.None, logic.BoardGameFinalState);

            Assert.False((bool)startConversationAfterGameEnd.Invoke(
                Server.Resolve<PlayerBoardGameCoordinator>(),
                new object[] { logic }));
        });

        Assert.True(handler.Uninstalled);
    }

    [Theory]
    [InlineData(InitiatorId)]
    [InlineData(TargetId)]
    public void PlayerDisconnected_AfterPeerCleared_CancelsActiveGame(string leavingControllerId)
    {
        using var _ = PatchClientBoardGameUi();

        var (initiatorClient, targetClient) = SetUpBoardGamePlayers();
        var started = AcceptChallenge(targetClient, SendChallenge(initiatorClient));
        var leavingClient = leavingControllerId == InitiatorId ? initiatorClient : targetClient;

        Server.NetworkSentMessages.Clear();
        DisconnectAfterPeerCleared(leavingClient.NetPeer);

        var cancelled = Server.NetworkSentMessages.GetMessages<NetworkPlayerBoardGameCancelled>().Single();
        Assert.Equal(started.GameId, cancelled.GameId);
        Assert.Equal(leavingControllerId, cancelled.SenderControllerId);
    }

    [Fact]
    public void PlayerDisconnected_AfterPeerCleared_DeclinesChallengeToDroppedTarget()
    {
        using var _ = PatchClientBoardGameUi();

        var (initiatorClient, targetClient) = SetUpBoardGamePlayers();

        var challenge = SendChallenge(initiatorClient);

        Server.NetworkSentMessages.Clear();
        DisconnectAfterPeerCleared(targetClient.NetPeer);

        var declined = Server.NetworkSentMessages.GetMessages<NetworkPlayerBoardGameChallengeDeclined>().Single();
        Assert.Equal(challenge.ChallengeId, declined.ChallengeId);
        Assert.Equal(InitiatorId, declined.InitiatorControllerId);
    }

    private static IDisposable PatchClientBoardGameUi()
    {
        var harmony = new Harmony("e2e.playerboardgame.clientui");
        foreach (var handler in ClientUiHandlers)
        {
            harmony.Patch(
                AccessTools.Method(typeof(PlayerBoardGameCoordinator), handler),
                prefix: new HarmonyMethod(typeof(PlayerBoardGameFlowTests), nameof(SuppressClientBoardGameUi)));
        }

        return new UnpatchScope(harmony);
    }

    private (EnvironmentInstance Initiator, EnvironmentInstance Target) SetUpBoardGamePlayers()
    {
        var clients = Clients.Take(2).ToArray();
        clients[0].Resolve<IControllerIdProvider>().SetControllerId(InitiatorId);
        clients[1].Resolve<IControllerIdProvider>().SetControllerId(TargetId);

        CreatePlayerHeroParty(InitiatorId);
        CreatePlayerHeroParty(TargetId);

        Server.Call(() =>
        {
            var playerManager = Server.Resolve<IPlayerManager>();
            playerManager.BindRegisteredPeer(InitiatorId, clients[0].NetPeer);
            playerManager.BindRegisteredPeer(TargetId, clients[1].NetPeer);
        }, MapEventDisabledMethods);

        return (clients[0], clients[1]);
    }

    private NetworkPlayerBoardGameChallenge SendChallenge(EnvironmentInstance initiatorClient)
    {
        Server.NetworkSentMessages.Clear();
        initiatorClient.Call(() => initiatorClient.Resolve<INetwork>().SendAll(
            new NetworkRequestPlayerBoardGame(TargetId, Tablut)));

        return Server.NetworkSentMessages.GetMessages<NetworkPlayerBoardGameChallenge>().Single();
    }

    private NetworkPlayerBoardGameStarted AcceptChallenge(EnvironmentInstance targetClient, NetworkPlayerBoardGameChallenge challenge)
    {
        Server.NetworkSentMessages.Clear();
        targetClient.Call(() => targetClient.Resolve<INetwork>().SendAll(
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

    private sealed class UnpatchScope : IDisposable
    {
        private readonly Harmony harmony;

        public UnpatchScope(Harmony harmony)
        {
            this.harmony = harmony;
        }

        public void Dispose() => harmony.UnpatchAll(harmony.Id);
    }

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
