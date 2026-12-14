using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using GameInterface.Services.Entity;
using GameInterface.Services.Locations.BoardGames;
using GameInterface.Services.Locations.BoardGames.Messages;
using HarmonyLib;
using SandBox.BoardGames.MissionLogics;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Locations;

/// <summary>Client-side ordering of player board-game messages that arrive while Started is still queued.</summary>
public sealed class PlayerBoardGameClientOrderingTests : IDisposable
{
    private const string GameId = "BoardGameOrderingGame";
    private const string InitiatorId = "BoardGameInitiator";
    private const string ResponderId = "BoardGameResponder";

    private static readonly FieldInfo ActiveGameField = AccessTools.Field(typeof(PlayerBoardGameCoordinator), "activeGame");
    private static readonly ConstructorInfo ClientGameConstructor = AccessTools.Constructor(
        AccessTools.Inner(typeof(PlayerBoardGameCoordinator), "ClientGame"),
        new[] { typeof(string), typeof(string), typeof(string), typeof(MissionBoardGameLogic) });
    private static RecordingBoardGameHandler? startedHandler;

    private readonly E2ETestEnvironment environment;
    private readonly EnvironmentInstance responder;
    private readonly Harmony harmony = new Harmony("e2e.playerboardgame.ordering");

    public PlayerBoardGameClientOrderingTests(ITestOutputHelper output)
    {
        environment = new E2ETestEnvironment(output);
        responder = environment.Clients.ElementAt(1);
        responder.Resolve<IControllerIdProvider>().SetControllerId(ResponderId);

        harmony.Patch(
            AccessTools.Method(typeof(PlayerBoardGameCoordinator), "StartLocalGame"),
            prefix: new HarmonyMethod(typeof(PlayerBoardGameClientOrderingTests), nameof(StartWithoutMission)));
    }

    public void Dispose()
    {
        harmony.UnpatchAll(harmony.Id);
        startedHandler = null;
        environment.Dispose();
    }

    [Fact]
    public void CancelledQueuedBehindStarted_EndsTheGame()
    {
        // Both messages queue on the game thread, so Cancelled is checked only after Started applies.
        responder.SimulateMessage(this, new NetworkPlayerBoardGameStarted(GameId, InitiatorId, ResponderId, (int)CultureObject.BoardGameType.Tablut), markGameThread: false);
        responder.SimulateMessage(this, new NetworkPlayerBoardGameCancelled(GameId, InitiatorId), markGameThread: false);

        responder.PumpGameThread();

        Assert.Null(ActiveGameField.GetValue(responder.Resolve<PlayerBoardGameCoordinator>()));
        Assert.True(startedHandler!.Uninstalled);
    }

    // The real start needs a live location mission; this sets the same active game it would.
    private static bool StartWithoutMission(object __instance, NetworkPlayerBoardGameStarted message)
    {
        startedHandler = new RecordingBoardGameHandler();
        var logic = new MissionBoardGameLogic { Handler = startedHandler };
        var clientGame = ClientGameConstructor.Invoke(new object[] { message.GameId, message.ResponderControllerId, message.InitiatorControllerId, logic });
        ActiveGameField.SetValue(__instance, clientGame);
        return false;
    }
}
