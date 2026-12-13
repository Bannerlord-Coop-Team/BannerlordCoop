using Common;
using Common.Serialization;
using Common.Tests.Utils;
using Coop.Core.Server.Services.Save.Handlers;
using Coop.Core.Server.Services.Save.Messages;
using Coop.Tests.Mocks;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.Heroes.Interfaces;
using GameInterface.Services.Save.Messages;
using Moq;
using System;
using Xunit;

namespace Coop.Tests.Server.Services.Save;

/// <summary>Exercises requests across the network and game thread boundary and the two save results.</summary>
public class CampaignSaveRequestHandlerTests
{
    private const string SaveName = "Coop_123";
    private readonly TestMessageBroker broker = new();
    private readonly TestNetwork network = new();
    private readonly Mock<ISaveInterface> saves = new();

    public CampaignSaveRequestHandlerTests()
    {
        saves.SetupGet(value => value.CampaignSaveName).Returns(SaveName);
        saves.Setup(value => value.TryQueueSave(SaveName)).Returns(true);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Request_ReportsSuccessOnlyAfterBothFilesAreWritten(bool sessionWritten, bool gameSaved)
    {
        using var handler = new CampaignSaveRequestHandler(broker, network, saves.Object);
        var player = network.CreatePeer();
        var other = network.CreatePeer("127.0.0.2");

        broker.Publish(player, new NetworkRequestCampaignSave());
        GameThread.Run(() =>
        {
            broker.Publish(this, new CoopSessionWritten(SaveName, sessionWritten));
            broker.Publish(this, new CoopSessionWritten("TransferSave", true));
            Assert.Empty(network.SentNetworkMessages);
            broker.Publish(this, new GameSaveCompleted(SaveName, gameSaved));
        }, blocking: true);

        saves.Verify(value => value.TryQueueSave(SaveName), Times.Once);
        Assert.False(network.SentNetworkMessages.ContainsKey(other.Id));
        var reply = Assert.Single(network.GetPeerMessagesFromType<SendInformationMessage>(player));
        Assert.Equal(sessionWritten && gameSaved
            ? $"Campaign saved on the server as {SaveName}."
            : "The server failed to save the campaign.", reply.Text);
    }

    [Fact]
    public void SaveLimitReached_ReturnsFailureWithoutAFileNameOrSessionWrite()
    {
        using var handler = new CampaignSaveRequestHandler(broker, network, saves.Object);
        var player = network.CreatePeer();
        var serializer = new ProtoBufSerializer(new SerializableTypeMapper());
        var request = serializer.Serialize(new NetworkRequestCampaignSave());

        broker.Publish(player, serializer.Deserialize<NetworkRequestCampaignSave>(request));
        GameThread.Run(() => broker.Publish(this, new GameSaveCompleted(string.Empty, false)), blocking: true);

        saves.Verify(value => value.TryQueueSave(SaveName), Times.Once);
        var reply = Assert.Single(network.GetPeerMessagesFromType<SendInformationMessage>(player));
        Assert.Equal("The server failed to save the campaign.", reply.Text);
    }

    [Fact]
    public void RequestDuringSave_DoesNotQueueAnotherEvenIfItRunsAfterCompletion()
    {
        using var handler = new CampaignSaveRequestHandler(broker, network, saves.Object);
        var player = network.CreatePeer();
        var other = network.CreatePeer("127.0.0.2");
        var delayed = new GameThread.QueueContext();

        broker.Publish(player, new NetworkRequestCampaignSave());
        broker.Publish(other, new NetworkRequestCampaignSave());
        GameThread.Run(() => { }, blocking: true);
        using (GameThread.ActivateQueue(delayed))
            broker.Publish(player, new NetworkRequestCampaignSave());

        GameThread.Run(() =>
        {
            broker.Publish(this, new CoopSessionWritten(SaveName, true));
            broker.Publish(this, new GameSaveCompleted(SaveName, true));
            using (GameThread.ActivateQueue(delayed))
                GameThread.Instance.Update(TimeSpan.Zero);
        }, blocking: true);

        saves.Verify(value => value.TryQueueSave(It.IsAny<string>()), Times.Once);
        var busy = Assert.Single(network.GetPeerMessagesFromType<SendInformationMessage>(other));
        Assert.Contains("already saving", busy.Text);
        Assert.Collection(network.GetPeerMessagesFromType<SendInformationMessage>(player),
            reply => Assert.Contains("Campaign saved", reply.Text),
            reply => Assert.Equal(busy.Text, reply.Text));
    }
}
