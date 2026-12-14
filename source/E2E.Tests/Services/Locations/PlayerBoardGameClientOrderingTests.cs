using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using GameInterface.Services.Entity;
using GameInterface.Services.Locations.BoardGames;
using GameInterface.Services.Locations.BoardGames.Messages;
using HarmonyLib;
using SandBox.BoardGames.MissionLogics;
using System.Reflection;
using TaleWorlds.MountAndBlade.Source.Missions.Handlers;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Locations;

/// <summary>Client-side ordering of player board-game messages that arrive while Started is still queued.</summary>
public sealed class PlayerBoardGameClientOrderingTests : IDisposable
{
    private const string GameId = "BoardGameOrderingGame";
    private const string InitiatorId = "BoardGameInitiator";
    private const string ResponderId = "BoardGameResponder";

    private static readonly FieldInfo ActiveGameField = AccessTools.Field(typeof(PlayerBoardGameCoordinator), "activeGame");
    private static ExplicitBoardGameHandler? startedHandler;

    private readonly E2ETestEnvironment environment;
    private readonly EnvironmentInstance responder;

    public PlayerBoardGameClientOrderingTests(ITestOutputHelper output)
    {
        environment = new E2ETestEnvironment(output);
        responder = environment.Clients.ElementAt(1);
        responder.Resolve<IControllerIdProvider>().SetControllerId(ResponderId);
    }

    public void Dispose()
    {
        startedHandler = null;
        environment.Dispose();
    }

    [Fact]
    public void CancelledQueuedBehindStarted_EndsTheGame()
    {
        var harmony = PatchStartLocalGame("e2e.playerboardgame.ordering.cancel");

        try
        {
            responder.SimulateMessage(this, Started(), markGameThread: false);
            responder.SimulateMessage(this, new NetworkPlayerBoardGameCancelled(GameId, InitiatorId), markGameThread: false);

            responder.PumpGameThread();

            Assert.Null(ActiveGameField.GetValue(responder.Resolve<PlayerBoardGameCoordinator>()));
            Assert.True(startedHandler!.Uninstalled);
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    [Fact]
    public void CancelledForAnotherGameOrSender_KeepsTheGame()
    {
        var harmony = PatchStartLocalGame("e2e.playerboardgame.ordering.reject");

        try
        {
            responder.SimulateMessage(this, Started(), markGameThread: false);
            responder.SimulateMessage(this, new NetworkPlayerBoardGameCancelled("OtherGame", InitiatorId), markGameThread: false);
            responder.SimulateMessage(this, new NetworkPlayerBoardGameCancelled(GameId, "BoardGameBystander"), markGameThread: false);

            responder.PumpGameThread();

            Assert.NotNull(ActiveGameField.GetValue(responder.Resolve<PlayerBoardGameCoordinator>()));
            Assert.False(startedHandler!.Uninstalled);
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    private static NetworkPlayerBoardGameStarted Started()
        => new NetworkPlayerBoardGameStarted(GameId, InitiatorId, ResponderId, boardGameType: 4);

    private static Harmony PatchStartLocalGame(string id)
    {
        var harmony = new Harmony(id);
        harmony.Patch(
            AccessTools.Method(typeof(PlayerBoardGameCoordinator), "StartLocalGame"),
            prefix: new HarmonyMethod(typeof(PlayerBoardGameClientOrderingTests), nameof(StartWithoutMission)));
        return harmony;
    }

    // The real start needs a live location mission; this sets the same active game it would.
    private static bool StartWithoutMission(object __instance, NetworkPlayerBoardGameStarted message)
    {
        startedHandler = new ExplicitBoardGameHandler();
        var logic = new MissionBoardGameLogic { Handler = startedHandler };
        var clientGameType = AccessTools.Inner(typeof(PlayerBoardGameCoordinator), "ClientGame");
        var clientGame = Activator.CreateInstance(clientGameType, message.GameId, ResponderId, message.InitiatorControllerId, logic);
        ActiveGameField.SetValue(__instance, clientGame);
        return false;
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
