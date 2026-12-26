using Autofac;
using Coop.Api.Messaging;
using Coop.Core.Server;
using Coop.Core.Server.Services.Save;
using Coop.Core.Server.States;
using GameInterface.Registry;
using GameInterface.Services.GameState.Messages;
using Moq;
using System.Collections.Generic;
using Xunit;
using Xunit.Abstractions;

namespace Coop.Tests.Server.States
{
    public class InitialStateTests
    {
        private readonly ServerTestComponent serverComponent;

        public InitialStateTests(ITestOutputHelper output)
        {
            serverComponent = new ServerTestComponent(output);

            var container = serverComponent.Container;
        }

        [Fact]
        public void InitialStateStart()
        {
            // Arrange
            IServerLogic serverLogic = serverComponent.Container.Resolve<IServerLogic>();

            // Act
            serverLogic.State.Start();

            var payload = new MessagePayload<CampaignReady>(null, new CampaignReady());
            var initialState = Assert.IsType<InitialServerState>(serverLogic.State);
            initialState.Handle_CampaignReady(payload);

            // Assert
            Assert.IsType<ServerRunningState>(serverLogic.State);
        }

        [Fact]
        public void InitialStateStop()
        {
            // Arrange
            IServerLogic serverLogic = serverComponent.Container.Resolve<IServerLogic>();

            // Act
            serverLogic.State.Stop();

            // Assert
            Assert.IsType<InitialServerState>(serverLogic.State);
        }

        [Fact]
        public void CampaignReady_RepairsLoadedSaveAfterPatchingLifetimesAndBeforeRunning()
        {
            var calls = new List<string>();
            var serverLogic = serverComponent.Container.Resolve<IServerLogic>();
            var initialState = Assert.IsType<InitialServerState>(serverLogic.State);
            var registryManager = serverComponent.Container.Resolve<Mock<IRegistryManager>>();
            var loadedSaveRepairer = serverComponent.Container.Resolve<Mock<ILoadedSaveRepairer>>();
            IServerState stateDuringRepair = null;
            registryManager.Setup(manager => manager.RegisterAllGameObjects())
                .Callback(() => calls.Add("register"));
            registryManager.Setup(manager => manager.PatchLifetimes())
                .Callback(() => calls.Add("patch"));
            loadedSaveRepairer.Setup(repairer => repairer.RepairLoadedSave())
                .Callback(() =>
                {
                    stateDuringRepair = serverLogic.State;
                    calls.Add("repair");
                });

            initialState.Handle_CampaignReady(new MessagePayload<CampaignReady>(null, new CampaignReady()));

            Assert.Equal(new[] { "register", "patch", "repair" }, calls);
            Assert.Same(initialState, stateDuringRepair);
            Assert.IsType<ServerRunningState>(serverLogic.State);
        }
    }
}
