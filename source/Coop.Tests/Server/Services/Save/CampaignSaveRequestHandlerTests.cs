using Common;
using Common.Serialization;
using Common.Tests.Utils;
using Coop.Core.Server.Services.Save;
using Coop.Core.Server.Services.Save.Handlers;
using Coop.Core.Server.Services.Save.Messages;
using Coop.Tests.Mocks;
using GameInterface.Configuration;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.Heroes.Interfaces;
using GameInterface.Services.Save.Messages;
using Moq;
using System;
using TaleWorlds.Core;
using Xunit;

namespace Coop.Tests.Server.Services.Save;

/// <summary>Exercises synchronous file saves and deferred dedicated-server transactions.</summary>
public class CampaignSaveRequestHandlerTests
{
    private const string SaveName = "player_save_5262";
    private readonly TestMessageBroker broker = new();
    private readonly TestNetwork network = new();
    private readonly Mock<ISaveInterface> saves = new();
    private readonly IModConfig config = Mock.Of<IModConfig>(value => value.Data == new ModConfigData());

    [Fact]
    public void PlayerSavesDisabled_RepliesWithoutStartingASave()
    {
        config.Data.ModOptions.AllowPlayerSaves = false;
        var runner = new Mock<ICampaignSaveRunner>(MockBehavior.Strict);
        using var handler = new CampaignSaveRequestHandler(broker, network, runner.Object, config, saves.Object);
        var player = network.CreatePeer();

        broker.Publish(player, new NetworkRequestCampaignSave());

        var refusal = Assert.Single(network.GetPeerMessagesFromType<SendInformationMessage>(player));
        Assert.Contains("disabled", refusal.Text);
        runner.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void DirectSave_AnswersEvenWhenTheWriteReturnsWithoutASaveEvent(bool sessionWritten, bool gameSaved)
    {
        saves.SetupGet(value => value.CampaignSaveName).Returns(SaveName);
        saves.SetupGet(value => value.IsSaving).Returns(true);
        saves.Setup(value => value.SaveCurrentGameToFile(SaveName, It.IsAny<CampaignSaveMetaDataArgs?>())).Returns(() =>
        {
            if (gameSaved) broker.Publish(this, new CoopSessionWritten(SaveName, sessionWritten));
            return new SaveResults(gameSaved, Array.Empty<byte>(), "campaign");
        });
        using var handler = new CampaignSaveRequestHandler(broker, network, new CampaignSaveRunner(saves.Object), config, saves.Object);
        var player = network.CreatePeer();
        var serializer = new ProtoBufSerializer(new SerializableTypeMapper());
        var request = serializer.Serialize(new NetworkRequestCampaignSave());

        broker.Publish(player, serializer.Deserialize<NetworkRequestCampaignSave>(request));
        GameThread.Run(() => { }, blocking: true);
        saves.Verify(value => value.SaveCurrentGameToFile(It.IsAny<string>(), It.IsAny<CampaignSaveMetaDataArgs?>()), Times.Never);
        saves.SetupGet(value => value.IsSaving).Returns(false);
        broker.Publish(player, new NetworkRequestCampaignSave());
        GameThread.Run(() => { }, blocking: true);

        saves.Verify(value => value.SaveCurrentGameToFile(SaveName, It.IsAny<CampaignSaveMetaDataArgs?>()), Times.Once);
        Assert.Collection(network.GetPeerMessagesFromType<SendInformationMessage>(player),
            reply => Assert.Contains("already saving", reply.Text),
            reply => Assert.Equal(sessionWritten && gameSaved
                ? $"Campaign saved on the server as {SaveName}."
                : "The server failed to save the campaign.", reply.Text));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void RefusedStart_AllowsRetryAndWaitsForTheDedicatedServerCommit(bool sessionWritten, bool committed)
    {
        var runner = new Mock<ICampaignSaveRunner>();
        runner.SetupGet(value => value.SaveName).Returns(SaveName);
        CampaignSaveRequest? pending = null;
        runner.Setup(value => value.TrySave(It.IsAny<CampaignSaveRequest>()))
            .Returns((CampaignSaveRequest request) =>
            {
                bool retry = pending != null;
                pending = request;
                return retry;
            });
        using var handler = new CampaignSaveRequestHandler(broker, network, runner.Object, config, saves.Object);
        var player = network.CreatePeer();
        var other = network.CreatePeer("127.0.0.2");

        broker.Publish(player, new NetworkRequestCampaignSave());
        broker.Publish(other, new NetworkRequestCampaignSave());
        GameThread.Run(() =>
        {
            broker.Publish(this, new CoopSessionWritten(SaveName, sessionWritten));
            broker.Publish(this, new CoopSessionWritten("TransferSave", true));
            Assert.False(network.SentNetworkMessages.ContainsKey(other.Id));
            Assert.Equal(sessionWritten, pending!.SessionWritten);
            pending.Completed(committed);
        }, blocking: true);

        var refusal = Assert.Single(network.GetPeerMessagesFromType<SendInformationMessage>(player));
        Assert.Contains("could not start", refusal.Text);
        var result = Assert.Single(network.GetPeerMessagesFromType<SendInformationMessage>(other));
        Assert.Equal(sessionWritten && committed
            ? $"Campaign saved on the server as {SaveName}."
            : "The server failed to save the campaign.", result.Text);
    }

    [Theory]
    [InlineData(null, 300)]
    [InlineData(45, 45)]
    public void BusySaveThenSharedCooldown_RejectsOverlappingAndDelayedRequests(int? seconds, int expected)
    {
        config.Data.ModOptions.PlayerSaveCooldownSeconds = seconds;
        var runner = new Mock<ICampaignSaveRunner>();
        runner.SetupGet(value => value.SaveName).Returns(SaveName);
        CampaignSaveRequest? pending = null;
        runner.Setup(value => value.TrySave(It.IsAny<CampaignSaveRequest>()))
            .Callback<CampaignSaveRequest>(request => pending = request).Returns(true);
        using var handler = new CampaignSaveRequestHandler(broker, network, runner.Object, config, saves.Object);
        var player = network.CreatePeer();
        var other = network.CreatePeer("127.0.0.2");
        var delayed = new GameThread.QueueContext();

        broker.Publish(player, new NetworkRequestCampaignSave());
        broker.Publish(other, new NetworkRequestCampaignSave());
        GameThread.Run(() => { }, blocking: true);
        var busy = Assert.Single(network.GetPeerMessagesFromType<SendInformationMessage>(other));
        Assert.Contains("already saving", busy.Text);
        using (GameThread.ActivateQueue(delayed))
            broker.Publish(player, new NetworkRequestCampaignSave());

        GameThread.Run(() =>
        {
            broker.Publish(this, new CoopSessionWritten(SaveName, true));
            pending!.Completed(true);
            using (GameThread.ActivateQueue(delayed))
                GameThread.Instance.Update(TimeSpan.Zero);
        }, blocking: true);

        broker.Publish(other, new NetworkRequestCampaignSave());
        GameThread.Run(() => { }, blocking: true);
        runner.Verify(value => value.TrySave(It.IsAny<CampaignSaveRequest>()), Times.Once);
        Assert.Collection(network.GetPeerMessagesFromType<SendInformationMessage>(other),
            reply => Assert.Equal(busy.Text, reply.Text),
            reply => Assert.Contains($"every {expected} seconds", reply.Text));
        Assert.Collection(network.GetPeerMessagesFromType<SendInformationMessage>(player),
            reply => Assert.Contains("Campaign saved", reply.Text),
            reply => Assert.Contains($"every {expected} seconds", reply.Text));
    }
}
