using Autofac;
using Coop.Core.Server.Connections;
using Coop.Core.Server.Connections.States;
using GameInterface.Services.Players.Data;
using LiteNetLib;
using Xunit;
using Xunit.Abstractions;

namespace Coop.Tests.Server.Connections.States;

/// <summary>Checks the transitions available while a connection is transferring its save.</summary>
public class TransferSaveStateTests
{
    private readonly ConnectionLogic connectionLogic;
    private readonly Player acknowledgedPlayer;

    public TransferSaveStateTests(ITestOutputHelper output)
    {
        var serverComponent = new ServerTestComponent(output);
        var playerPeer = serverComponent.TestNetwork.CreatePeer();
        var container = serverComponent.Container;
        container.Resolve<IConnectionMessageQueue>().RegisterPeer(playerPeer);
        connectionLogic = container.Resolve<ConnectionLogic>(new TypedParameter(typeof(NetPeer), playerPeer));
        acknowledgedPlayer = serverComponent.BindPeerToPlayer(playerPeer);
    }

    [Fact]
    public void LoadMethod_TransitionState_LoadingState()
    {
        // Arrange
        connectionLogic.SetTransferSaveState(acknowledgedPlayer);

        // Act
        connectionLogic.Load();

        // Assert
        Assert.IsType<LoadingState>(connectionLogic.State);
    }

    [Fact]
    public void UnusedStatesMethods_DoNothing()
    {
        // Arrange
        connectionLogic.SetTransferSaveState(acknowledgedPlayer);

        // Act
        connectionLogic.CreateCharacter();
        connectionLogic.TransferSave(acknowledgedPlayer);
        connectionLogic.EnterCampaign();
        connectionLogic.EnterMission();

        // Assert
        Assert.IsType<TransferSaveState>(connectionLogic.State);
    }
}
