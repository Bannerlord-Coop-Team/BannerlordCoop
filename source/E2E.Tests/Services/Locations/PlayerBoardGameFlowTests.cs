using Common.Network;
using Common.Util;
using E2E.Tests.Environment.MockEngine;
using E2E.Tests.Services.MapEvents;
using GameInterface.Services.Entity;
using GameInterface.Services.Locations.BoardGames;
using GameInterface.Services.Locations.BoardGames.Messages;
using GameInterface.Services.Players;
using HarmonyLib;
using Helpers;
using SandBox;
using SandBox.BoardGames;
using SandBox.BoardGames.MissionLogics;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.Missions;
using TaleWorlds.MountAndBlade.Source.Missions.Handlers;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Locations;

public sealed class PlayerBoardGameFlowTests : MapEventTestBase
{
    public PlayerBoardGameFlowTests(ITestOutputHelper output) : base(output)
    {
    }

    [Fact]
    public void PlayerBoardGame_AcceptedChallenge_StartsAndRelaysOnlyParticipantMoves()
    {
        var harmony = new Harmony("e2e.playerboardgame.clientui");
        harmony.Patch(
            AccessTools.Method(typeof(PlayerBoardGameCoordinator), "Handle_NetworkPlayerBoardGameChallenge"),
            prefix: new HarmonyMethod(typeof(PlayerBoardGameFlowTests), nameof(SuppressClientBoardGameUi)));
        harmony.Patch(
            AccessTools.Method(typeof(PlayerBoardGameCoordinator), "Handle_NetworkPlayerBoardGameStarted"),
            prefix: new HarmonyMethod(typeof(PlayerBoardGameFlowTests), nameof(SuppressClientBoardGameUi)));

        try
        {
            var clients = Clients.Take(2).ToArray();
            var initiatorClient = clients[0];
            var receiverClient = clients[1];

            initiatorClient.Resolve<IControllerIdProvider>().SetControllerId("BoardGameInitiator");
            receiverClient.Resolve<IControllerIdProvider>().SetControllerId("BoardGameReceiver");

            CreatePlayerHeroParty("BoardGameInitiator");
            CreatePlayerHeroParty("BoardGameReceiver");

            Server.Call(() =>
            {
                var playerManager = Server.Resolve<IPlayerManager>();
                playerManager.BindRegisteredPeer("BoardGameInitiator", initiatorClient.NetPeer);
                playerManager.BindRegisteredPeer("BoardGameReceiver", receiverClient.NetPeer);
            }, MapEventDisabledMethods);

            Server.NetworkSentMessages.Clear();
            initiatorClient.Call(() => initiatorClient.Resolve<INetwork>().SendAll(
                new NetworkRequestPlayerBoardGame("BoardGameReceiver", boardGameType: 4)));

            var challenge = Server.NetworkSentMessages.GetMessages<NetworkPlayerBoardGameChallenge>().Single();
            Assert.Equal("BoardGameInitiator", challenge.InitiatorControllerId);
            Assert.Equal("BoardGameReceiver", challenge.TargetControllerId);
            Assert.Equal(4, challenge.BoardGameType);

            Server.NetworkSentMessages.Clear();
            receiverClient.Call(() => receiverClient.Resolve<INetwork>().SendAll(
                new NetworkRespondPlayerBoardGameChallenge(challenge.ChallengeId, accepted: true)));

            var started = Server.NetworkSentMessages.GetMessages<NetworkPlayerBoardGameStarted>().Single();
            Assert.Equal("BoardGameInitiator", started.InitiatorControllerId);
            Assert.Equal("BoardGameReceiver", started.ResponderControllerId);
            Assert.Equal(4, started.BoardGameType);

            Server.NetworkSentMessages.Clear();
            initiatorClient.Call(() => initiatorClient.Resolve<INetwork>().SendAll(
                new NetworkPlayerBoardGameMove(started.GameId, "BoardGameInitiator", fromIndex: 2, toIndex: 17)));

            var relayed = Server.NetworkSentMessages.GetMessages<NetworkPlayerBoardGameMove>().Single();
            Assert.Equal(started.GameId, relayed.GameId);
            Assert.Equal("BoardGameInitiator", relayed.SenderControllerId);
            Assert.Equal(2, relayed.FromIndex);
            Assert.Equal(17, relayed.ToIndex);

            Server.NetworkSentMessages.Clear();
            receiverClient.Call(() => receiverClient.Resolve<INetwork>().SendAll(
                new NetworkPlayerBoardGameMove(started.GameId, "BoardGameInitiator", fromIndex: 2, toIndex: 17)));

            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerBoardGameMove>());

            receiverClient.Call(() => receiverClient.Resolve<INetwork>().SendAll(
                new NetworkPlayerBoardGameCancelled(started.GameId, "BoardGameReceiver")));

            var cancelled = Server.NetworkSentMessages.GetMessages<NetworkPlayerBoardGameCancelled>().Single();
            Assert.Equal(started.GameId, cancelled.GameId);
            Assert.Equal("BoardGameReceiver", cancelled.SenderControllerId);

            Server.NetworkSentMessages.Clear();
            initiatorClient.Call(() => initiatorClient.Resolve<INetwork>().SendAll(
                new NetworkPlayerBoardGameMove(started.GameId, "BoardGameInitiator", fromIndex: 2, toIndex: 17)));

            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerBoardGameMove>());
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    [Fact]
    public void TavernWin_WithReplicatedGambler_ReportsWinAndEndsGame()
    {
        using var fixture = new MissionEngineFixture();
        var client = Clients.First();
        client.Call(() =>
        {
            var mission = fixture.CreateMission(client);
            mission.MainAgent = mission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.Player));
            var character = ObjectHelper.SkipConstructor<CharacterObject>();
            character._occupation = Occupation.TavernGameHost;
            var gambler = mission.SpawnAgent(new AgentBuildData(character).Controller(AgentControllerType.None));
            gambler.AddComponent(new CampaignAgentComponent(gambler) { AgentNavigator = new AgentNavigator(gambler) });

            var handler = new ExplicitBoardGameHandler();
            var logic = new MissionBoardGameLogic { Mission = mission.Shell, Handler = handler };
            logic.SetBoardGame(CultureObject.BoardGameType.Tablut);
            // Harmony can inline the mission getters past the mock engine.
            mission.Shell._activeAgents = new AgentList(mission.Agents);
            mission.Shell._mainAgent = mission.MainAgent;
            var previousMission = Mission._current;
            var conversation = Campaign.Current.ConversationManager._conversationAgents;
            try
            {
                Mission._current = mission.Shell;
                conversation.Add(gambler);
                logic.DetectOpposingAgent();
            }
            finally
            {
                conversation.Remove(gambler);
                Mission._current = previousMission;
            }

            Assert.Same(gambler, logic.OpposingAgent);

            var results = new List<(Hero Opponent, BoardGameHelper.BoardGameState Result)>();
            CampaignEvents.OnPlayerBoardGameOverEvent.AddNonSerializedListener(logic,
                (hero, result) => results.Add((hero, result)));
            logic.IsGameInProgress = true;
            logic.SetGameOver(GameOverEnum.PlayerOneWon);

            var win = Assert.Single(results);
            Assert.Null(win.Opponent);
            Assert.Equal(BoardGameHelper.BoardGameState.Win, win.Result);
            Assert.True(handler.Uninstalled);
            Assert.False(logic.IsGameInProgress);
            Assert.Null(logic.OpposingAgent);
        });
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
