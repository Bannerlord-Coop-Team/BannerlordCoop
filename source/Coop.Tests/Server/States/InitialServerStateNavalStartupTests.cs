#if DEBUG
using Common;
using Common.Messaging;
using Coop.Core.Common.Session;
using Coop.Core.Server;
using Coop.Core.Server.Services.Save;
using Coop.Core.Server.States;
using GameInterface.Registry;
using GameInterface.Services.GameState.Interfaces;
using GameInterface.Services.Modules;
using GameInterface.Services.Modules.Validators;
using GameInterface.Services.UI.Interfaces;
using Moq;
using System;
using Xunit;

namespace Coop.Tests.Server.States;

[Collection(ModInformationRoleCollection.Name)]
public sealed class InitialServerStateNavalStartupTests : IDisposable
{
    private readonly bool previousRole = ModInformation.IsServer;
    private readonly bool previousNavalDlc = ModInformation.IsNavalEnabled;
    private readonly string previousSave = ManagedServerConfig.SaveName;
    private readonly int previousOwner = ManagedServerConfig.OwnerProcessId;

    public InitialServerStateNavalStartupTests()
    {
        ModInformation.IsServer = true;
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(false, "ExplicitSave")]
    [InlineData(true, "ExplicitSave")]
    public void Start_LoadsDebugDefaultOnlyWithoutAnExplicitSave(bool navalEnabled, string saveName)
    {
        ModInformation.IsNavalEnabled = navalEnabled;
        ManagedServerConfig.OwnerProcessId = 0;
        ManagedServerConfig.SaveName = saveName;
        var game = new Mock<IGameStateInterface>();
        using var broker = new MessageBroker();
        using var state = new InitialServerState(Mock.Of<IServerLogic>(), broker, Mock.Of<IRegistryManager>(),
            Mock.Of<ILoadedSaveRepairer>(), Mock.Of<IModuleInfoProvider>(), Mock.Of<IModuleValidator>(),
            game.Object, Mock.Of<ILoadingInterface>());

        state.Start();

        game.Verify(value => value.LoadGameOrStartNew("MP_Naval"), saveName == null && navalEnabled ? Times.Once() : Times.Never());
        game.Verify(value => value.LoadGame("MP"), saveName == null && !navalEnabled ? Times.Once() : Times.Never());
        game.VerifyNoOtherCalls();
    }

    public void Dispose()
    {
        ModInformation.IsServer = previousRole;
        ModInformation.IsNavalEnabled = previousNavalDlc;
        ManagedServerConfig.SaveName = previousSave;
        ManagedServerConfig.OwnerProcessId = previousOwner;
    }
}
#endif
