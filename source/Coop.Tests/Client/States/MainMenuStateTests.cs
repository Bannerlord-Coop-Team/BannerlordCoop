using Autofac;
using Common;
using Coop.Api.Messaging;
using Common.Network.Session.Messages;
using Coop.Core.Client;
using Coop.Core.Client.Messages;
using Coop.Core.Client.States;
using Coop.Core.Common.Services.Connection.Messages;
using Coop.Core.Common.Session;
using Coop.Tests.Extensions;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.GameState.Interfaces;
using GameInterface.Services.UI.Interfaces;
using GameInterface.Services.UI.JoinCancel;
using GameInterface.Services.UI.Messages;
using Moq;
using System;
using System.Threading;
using TaleWorlds.Localization;
using Xunit;
using Xunit.Abstractions;
using IGameInterface = GameInterface.IGameInterface;

namespace Coop.Tests.Client.States
{
    public class MainMenuStateTests
    {
        private readonly IClientLogic clientLogic;
        private readonly ClientTestComponent clientComponent;
        private readonly Mock<ILoadingInterface> loadingInterfaceMock;
        private readonly Mock<IJoinAttemptOverlay> overlayMock;
        private readonly JoinAttemptPresentation joinAttempt;
        private readonly ITestOutputHelper output;

        public MainMenuStateTests(ITestOutputHelper output)
        {
            this.output = output;
            clientComponent = new ClientTestComponent(output);
            var container = clientComponent.Container;

            clientLogic = container.Resolve<IClientLogic>()!;
            loadingInterfaceMock = container.Resolve<Mock<ILoadingInterface>>();
            overlayMock = container.Resolve<Mock<IJoinAttemptOverlay>>();
            joinAttempt = container.Resolve<JoinAttemptPresentation>();
        }

        private static void DrainGameThread() => GameThread.Run(() => { }, blocking: true);

        private MainMenuState StartDialing()
        {
            var state = clientLogic.SetState<MainMenuState>();
            clientLogic.Connect();
            DrainGameThread();
            loadingInterfaceMock.Invocations.Clear();
            overlayMock.Invocations.Clear();
            clientComponent.TestMessageBroker.Messages.Clear();
            return state;
        }

        private static MessagePayload<T> Payload<T>(T message) where T : IMessage =>
            new MessagePayload<T>(null, message);

        [Fact]
        public void Connecting_RaisesTheConnectingScreenWithACancel()
        {
            clientLogic.SetState<MainMenuState>();
            clientLogic.Connect();
            DrainGameThread();

            loadingInterfaceMock.Verify(x => x.ShowLoadingScreen(
                joinAttempt.Title, joinAttempt.Description), Times.Once);
            overlayMock.Verify(x => x.Show(joinAttempt.CancelLabel.ToString()), Times.Once);
        }

        [Fact]
        public void ReEnteringOnSessionEnd_ShowsNoConnectingScreen()
        {
            // MissionState, CharacterCreationState and ReceivingSavedDataState all re-enter this
            // state when a session ends, with no join in flight to show a screen for.
            clientLogic.SetState<MainMenuState>();
            DrainGameThread();

            loadingInterfaceMock.Verify(x => x.ShowLoadingScreen(
                It.IsAny<TextObject>(), It.IsAny<TextObject>()), Times.Never);
            overlayMock.Verify(x => x.Show(It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public void ReEnteringOnSessionEnd_IgnoresCancel()
        {
            var state = clientLogic.SetState<MainMenuState>();
            DrainGameThread();
            clientComponent.TestMessageBroker.Messages.Clear();

            state.Handle_CancelJoinAttempt(Payload(new CancelJoinAttempt()));
            DrainGameThread();

            Assert.Empty(clientComponent.TestMessageBroker.GetMessagesFromType<EndCoopMode>());
        }

        [Fact]
        public void NetworkConnected_TakesCancelDownAndLeavesTheWindowToTheNextState()
        {
            var state = StartDialing();

            state.Handle_NetworkConnected(Payload(new NetworkConnected()));
            DrainGameThread();

            overlayMock.Verify(x => x.Hide(), Times.Once);
            loadingInterfaceMock.Verify(x => x.HideLoadingScreen(), Times.Never);
        }

        [Fact]
        public void ServerLoadProgress_WhileDialing_ShowsWakingServerOnTheConnectingScreen()
        {
            var state = StartDialing();

            state.Handle_ServerLoadProgressReceived(Payload(new ServerLoadProgressReceived(42)));

            loadingInterfaceMock.Verify(x => x.SetLoadingMessage(joinAttempt.Title,
                It.Is<TextObject>(text => text.ToString() == "Waking Server 42%")), Times.Once);
        }

        [Fact]
        public void CancelJoinAttempt_TakesTheScreenDownAndEndsTheSession()
        {
            var state = StartDialing();

            state.Handle_CancelJoinAttempt(Payload(new CancelJoinAttempt()));
            DrainGameThread();

            overlayMock.Verify(x => x.Hide(), Times.AtLeastOnce);
            loadingInterfaceMock.Verify(x => x.HideLoadingScreen(), Times.AtLeastOnce);
            Assert.Single(clientComponent.TestMessageBroker.GetMessagesFromType<EndCoopMode>());
        }

        [Fact]
        public void CancelJoinAttempt_OnASteamJoin_AbandonsTheLobby()
        {
            var steamComponent = new ClientTestComponent(output, JoinIntent.PlayerSteam);
            var steamLogic = steamComponent.Container.Resolve<IClientLogic>()!;
            var state = steamLogic.SetState<MainMenuState>();
            steamLogic.Connect();
            DrainGameThread();
            steamComponent.TestMessageBroker.Messages.Clear();

            state.Handle_CancelJoinAttempt(Payload(new CancelJoinAttempt()));
            DrainGameThread();

            Assert.Single(steamComponent.TestMessageBroker.GetMessagesFromType<SessionJoinAbandoned>());
        }

        [Fact]
        public void CancelJoinAttempt_OnADirectJoin_LeavesTheLobbyAlone()
        {
            var state = StartDialing();

            state.Handle_CancelJoinAttempt(Payload(new CancelJoinAttempt()));
            DrainGameThread();

            Assert.Empty(clientComponent.TestMessageBroker.GetMessagesFromType<SessionJoinAbandoned>());
        }

        [Fact]
        public void CancelJoinAttempt_AfterTheHandshakeLands_LeavesTheSessionAlone()
        {
            var state = StartDialing();
            state.Handle_NetworkConnected(Payload(new NetworkConnected()));
            DrainGameThread();
            clientComponent.TestMessageBroker.Messages.Clear();

            state.Handle_CancelJoinAttempt(Payload(new CancelJoinAttempt()));
            DrainGameThread();

            Assert.Empty(clientComponent.TestMessageBroker.GetMessagesFromType<EndCoopMode>());
        }

        [Fact]
        public void CancelJoinAttempt_QueuedBehindARejection_DoesNotEndCoopAgain()
        {
            var state = StartDialing();

            using var gameThreadBlocked = new ManualResetEventSlim(false);
            using var releaseGameThread = new ManualResetEventSlim(false);
            try
            {
                GameThread.Run(() =>
                {
                    gameThreadBlocked.Set();
                    releaseGameThread.Wait();
                });
                Assert.True(gameThreadBlocked.Wait(TimeSpan.FromSeconds(5)));

                state.Handle_CancelJoinAttempt(Payload(new CancelJoinAttempt()));
                state.Dispose();
            }
            finally
            {
                releaseGameThread.Set();
                DrainGameThread();
            }

            Assert.Empty(clientComponent.TestMessageBroker.GetMessagesFromType<EndCoopMode>());
        }

        [Fact]
        public void Dispose_WhileDialing_TakesTheWholeScreenDown()
        {
            // Container teardown after a rejected or failed start disposes this state with no
            // transition; missing it strands the player behind the loading screen.
            var state = StartDialing();

            state.Dispose();
            DrainGameThread();

            overlayMock.Verify(x => x.Hide(), Times.AtLeastOnce);
            loadingInterfaceMock.Verify(x => x.HideLoadingScreen(), Times.AtLeastOnce);
        }

        [Fact]
        public void Dispose_AfterTheHandshakeLands_LeavesTheWindowToTheNextState()
        {
            var state = StartDialing();
            state.Handle_NetworkConnected(Payload(new NetworkConnected()));
            DrainGameThread();
            loadingInterfaceMock.Invocations.Clear();
            overlayMock.Invocations.Clear();

            state.Dispose();
            DrainGameThread();

            loadingInterfaceMock.Verify(x => x.HideLoadingScreen(), Times.Never);
            overlayMock.Verify(x => x.Hide(), Times.Never);
        }

        [Fact]
        public void NetworkConnected_WhenPatchingFails_EndsTheJoinWithTheReason()
        {
            var state = StartDialing();
            FailPatching(clientComponent);

            state.Handle_NetworkConnected(Payload(new NetworkConnected()));
            DrainGameThread();

            loadingInterfaceMock.Verify(x => x.HideLoadingScreen(), Times.Once);
            Assert.Single(clientComponent.TestMessageBroker.GetMessagesFromType<EndCoopMode>());
            var popup = Assert.Single(clientComponent.TestMessageBroker.GetMessagesFromType<SendPopupMessage>());
            Assert.Contains("System.Collections.Immutable 1.2.5.0", popup.Text.ToString());
        }

        [Fact]
        public void NetworkConnected_WhenPatchingFails_OnASteamJoin_AbandonsTheLobbyOnTheGameThread()
        {
            var steamComponent = new ClientTestComponent(output, JoinIntent.PlayerSteam);
            var steamLogic = steamComponent.Container.Resolve<IClientLogic>()!;
            var state = steamLogic.SetState<MainMenuState>();
            steamLogic.Connect();
            DrainGameThread();
            FailPatching(steamComponent);
            steamComponent.TestMessageBroker.Messages.Clear();

            // The lobby listener is game-thread only.
            bool? abandonedOnGameThread = null;
            steamComponent.TestMessageBroker.Subscribe<SessionJoinAbandoned>(
                _ => abandonedOnGameThread = GameThread.Instance.IsGameThread);
            Assert.False(GameThread.Instance.IsGameThread, "the caller must model the network thread");

            state.Handle_NetworkConnected(Payload(new NetworkConnected()));
            DrainGameThread();

            Assert.Single(steamComponent.TestMessageBroker.GetMessagesFromType<SessionJoinAbandoned>());
            Assert.True(abandonedOnGameThread);
        }

        [Fact]
        public void NetworkConnected_WhenPatchingFails_DoesNotStartModuleValidation()
        {
            var state = StartDialing();
            FailPatching(clientComponent);

            state.Handle_NetworkConnected(Payload(new NetworkConnected()));
            DrainGameThread();

            Assert.IsType<MainMenuState>(clientLogic.State);
            loadingInterfaceMock.Verify(x => x.SetLoadingMessage(
                It.IsAny<TextObject>(), TextArg.Rendered("Validating modules...")), Times.Never);
        }

        // The load failure from the #3196 logs, thrown by AutoSyncBuilder.Build.
        private static void FailPatching(ClientTestComponent component) =>
            component.Container.Resolve<Mock<IGameInterface>>()
                .Setup(x => x.PatchAll())
                .Throws(new TypeLoadException(
                    "Could not load type 'System.Runtime.InteropServices.ImmutableCollectionsMarshal' from assembly " +
                    "'System.Collections.Immutable, Version=1.2.5.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a'."));

        [Fact]
        public void ValidateModulesMethod_Transitions_ValidateModuleState()
        {
            // Arrange
            var state = clientLogic.SetState<MainMenuState>();

            // Act
            state.ValidateModules();

            // Assert
            Assert.IsType<ValidateModuleState>(clientLogic.State);
        }

        [Fact]
        public void Connect_ValidateModuleState()
        {
            // Arrange
            var mainMenuState = clientLogic.SetState<MainMenuState>();

            var payload = new MessagePayload<NetworkConnected>(
                this, new NetworkConnected());

            // Act
            mainMenuState.Handle_NetworkConnected(payload);

            // Assert
            Assert.IsType<ValidateModuleState>(clientLogic.State);
            loadingInterfaceMock.Verify(x => x.ShowLoadingScreen(
                TextArg.Rendered("Connecting to Coop Server"),
                TextArg.Rendered("Applying patches...")), Times.Once);
            loadingInterfaceMock.Verify(x => x.SetLoadingMessage(
                TextArg.Rendered("Connecting to Coop Server"),
                TextArg.Rendered("Validating modules...")), Times.Once);
        }

        [Fact]
        public void Disconnect_GoesToMainMenu()
        {
            // Arrange
            var mainMenuState = clientLogic.SetState<MainMenuState>();
            var gameStateMock = clientComponent.Container.Resolve<Mock<IGameStateInterface>>();

            // Act
            clientLogic.Disconnect();

            // Assert
            gameStateMock.Verify(x => x.GoToMainMenu(), Times.Once);
        }

        [Fact]
        public void OtherStateMethods_DoNotAlterState()
        {
            clientLogic.Disconnect();
            Assert.IsType<MainMenuState>(clientLogic.State);

            clientLogic.EnterMainMenu();
            Assert.IsType<MainMenuState>(clientLogic.State);

            clientLogic.ExitGame();
            Assert.IsType<MainMenuState>(clientLogic.State);

            clientLogic.LoadSavedData();
            Assert.IsType<MainMenuState>(clientLogic.State);

            clientLogic.StartCharacterCreation();
            Assert.IsType<MainMenuState>(clientLogic.State);

            clientLogic.EnterCampaignState();
            Assert.IsType<MainMenuState>(clientLogic.State);

            clientLogic.EnterMissionState();
            Assert.IsType<MainMenuState>(clientLogic.State);
        }
    }
}
