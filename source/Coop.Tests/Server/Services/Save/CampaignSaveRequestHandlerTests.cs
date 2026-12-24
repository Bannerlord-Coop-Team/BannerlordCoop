using Autofac;
using Autofac.Builder;
using Common;
using Common.Serialization;
using Common.Tests.Utils;
using Coop.Core.Server;
using Coop.Core.Server.Services.Save;
using Coop.Core.Server.Services.Save.Handlers;
using Coop.Core.Server.Services.Save.Messages;
using Coop.Tests.Mocks;
using GameInterface.Configuration;
using GameInterface.CoopSessionData;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.Heroes.Interfaces;
using GameInterface.Services.Heroes.Messages;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using GameInterface.Services.Save.Messages;
using Moq;
using System;
using System.IO;
using TaleWorlds.Core;
using Xunit;

namespace Coop.Tests.Server.Services.Save;

/// <summary>Exercises synchronous file saves and deferred dedicated-server transactions.</summary>
[Collection(ModInformationRoleCollection.Name)]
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
        saves.Setup(value => value.SaveCurrentGameToFile(SaveName, It.IsAny<CampaignSaveMetaDataArgs>())).Returns(() =>
        {
            if (gameSaved) broker.Publish(this, new CoopSessionWritten(SaveName, sessionWritten));
            return new SaveResults(gameSaved, Array.Empty<byte>(), "campaign");
        });
        using var container = BuildServer(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()));
        using var handler = new CampaignSaveRequestHandler(broker, network, container.Resolve<ICampaignSaveRunner>(), config, saves.Object);
        var player = network.CreatePeer();
        var serializer = new ProtoBufSerializer(new SerializableTypeMapper());
        var request = serializer.Serialize(new NetworkRequestCampaignSave());

        broker.Publish(player, serializer.Deserialize<NetworkRequestCampaignSave>(request));
        GameThread.Run(() => { }, blocking: true);
        saves.Verify(value => value.SaveCurrentGameToFile(It.IsAny<string>(), It.IsAny<CampaignSaveMetaDataArgs>()), Times.Never);
        saves.SetupGet(value => value.IsSaving).Returns(false);
        broker.Publish(player, new NetworkRequestCampaignSave());
        GameThread.Run(() => { }, blocking: true);

        saves.Verify(value => value.SaveCurrentGameToFile(SaveName, It.IsAny<CampaignSaveMetaDataArgs>()), Times.Once);
        Assert.Collection(network.GetPeerMessagesFromType<SendInformationMessage>(player),
            reply => Assert.Contains("already saving", reply.Text),
            reply => Assert.Equal(sessionWritten && gameSaved
                ? $"Campaign saved on the server as {SaveName}."
                : "The server failed to save the campaign.", reply.Text));
    }

    private IContainer BuildServer(string userDir)
    {
        var builder = new ContainerBuilder();
        builder.RegisterModule<ServerModule>();
        builder.RegisterInstance(saves.Object).As<ISaveInterface>();
        var container = builder.Build(ContainerBuildOptions.IgnoreStartableComponents);

        // Resolve the shared save manager against a disposable user directory before starting any writes.
        var previous = Environment.GetEnvironmentVariable("BANNERLORD_USER_DIR");
        try
        {
            Environment.SetEnvironmentVariable("BANNERLORD_USER_DIR", userDir);
            container.Resolve<ICoopSaveManager>();
        }
        finally
        {
            Environment.SetEnvironmentVariable("BANNERLORD_USER_DIR", previous);
        }
        return container;
    }

    private sealed class TestSaveInterface : SaveInterface
    {
        public Func<string, SaveResults> WriteCampaign { get; set; } = null!;

        protected override SaveResults WriteCampaignFile(string saveName, CampaignSaveMetaDataArgs? metadata) =>
            WriteCampaign(saveName);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ServerModule_PlayerSaveCommitsBothFilesAndRestoresBothAfterAFailedWrite(bool holdJsonOpen)
    {
        string root = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        using var container = BuildServer(root);
        var runner = Assert.IsType<CampaignSaveRunner>(container.Resolve<ICampaignSaveRunner>());
        var manager = container.Resolve<ICoopSaveManager>();
        var path = Path.Combine(root, "Game Saves", SaveName);
        var players = new Mock<IPlayerManager>();
        players.SetupGet(value => value.Players).Returns(new[] { new Player("player", "hero", "party", "clan", "character") });
        using var session = new SaveGameHandler(broker, manager, new CoopSessionProvider(), players.Object, null!, network, null!);
        saves.SetupGet(value => value.CampaignSaveName).Returns(SaveName);
        bool fail = false;
        var files = new TestSaveInterface
        {
            WriteCampaign = name =>
            {
                broker.Publish(this, new GameSaved(name, campaignId: null));
                File.WriteAllText(path + ".sav", fail ? "partial" : "world");
                return new SaveResults(!fail, Array.Empty<byte>(), "campaign");
            }
        };
        saves.Setup(value => value.SaveCurrentGameToFile(SaveName, It.IsAny<CampaignSaveMetaDataArgs>()))
            .Returns<string, CampaignSaveMetaDataArgs>(files.SaveCurrentGameToFile);

        string RequestSave()
        {
            using var handler = new CampaignSaveRequestHandler(broker, network, runner, config, saves.Object);
            var peer = network.CreatePeer();
            network.Clear();
            broker.Publish(peer, new NetworkRequestCampaignSave());
            GameThread.Run(() => { }, blocking: true);
            return Assert.Single(network.GetPeerMessagesFromType<SendInformationMessage>(peer)).Text;
        }

        try
        {
            Assert.Contains("Campaign saved", RequestSave());
            Assert.Equal("world", File.ReadAllText(path + ".sav"));
            Assert.Single(manager.LoadCoopSession(SaveName).Players);
            // The reader allows an in-place write but denies deletion during both save and rollback.
            using var reader = holdJsonOpen ? File.Open(path + ".json", FileMode.Open, FileAccess.Read, FileShare.ReadWrite) : null;
            players.SetupGet(value => value.Players).Returns(Array.Empty<Player>());
            Assert.Contains("Campaign saved", RequestSave());
            Assert.Empty(manager.LoadCoopSession(SaveName).Players);
            byte[] previous = File.ReadAllBytes(path + ".json");

            players.SetupGet(value => value.Players).Returns(new[] { new Player("other", "hero", "party", "clan", "character") });
            fail = true;
            Assert.Contains("failed to save", RequestSave());
            Assert.Equal("world", File.ReadAllText(path + ".sav"));
            Assert.Equal(previous, File.ReadAllBytes(path + ".json"));
        }
        finally
        {
            string directory = Path.GetDirectoryName(path)!;
            foreach (var file in Directory.GetFiles(directory, SaveName + ".*")) File.Delete(file);
            Directory.Delete(directory);
            Directory.Delete(root);
        }
    }

    [Fact]
    public void FailedWriteBeforeCompletion_ConsumesTheSharedCooldown()
    {
        var runner = new Mock<ICampaignSaveRunner>();
        runner.SetupGet(value => value.SaveName).Returns(SaveName);
        runner.Setup(value => value.TrySave(It.IsAny<CampaignSaveRequest>())).Returns(false);
        using var handler = new CampaignSaveRequestHandler(broker, network, runner.Object, config, saves.Object);
        var player = network.CreatePeer();
        var other = network.CreatePeer("127.0.0.2");

        broker.Publish(player, new NetworkRequestCampaignSave());
        broker.Publish(other, new NetworkRequestCampaignSave());
        GameThread.Run(() => { }, blocking: true);

        Assert.Contains("could not start", Assert.Single(network.GetPeerMessagesFromType<SendInformationMessage>(player)).Text);
        Assert.Contains("every 300 seconds", Assert.Single(network.GetPeerMessagesFromType<SendInformationMessage>(other)).Text);
        runner.Verify(value => value.TrySave(It.IsAny<CampaignSaveRequest>()), Times.Once);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void DedicatedServerSave_WaitsForTheCommit(bool sessionWritten, bool committed)
    {
        var runner = new Mock<ICampaignSaveRunner>();
        runner.SetupGet(value => value.SaveName).Returns(SaveName);
        CampaignSaveRequest? pending = null;
        runner.Setup(value => value.TrySave(It.IsAny<CampaignSaveRequest>()))
            .Callback<CampaignSaveRequest>(request => pending = request).Returns(true);
        using var handler = new CampaignSaveRequestHandler(broker, network, runner.Object, config, saves.Object);
        var player = network.CreatePeer();
        broker.Publish(player, new NetworkRequestCampaignSave());
        GameThread.Run(() =>
        {
            broker.Publish(this, new CoopSessionWritten(SaveName, sessionWritten));
            broker.Publish(this, new CoopSessionWritten("TransferSave", true));
            Assert.False(network.SentNetworkMessages.ContainsKey(player.Id));
            Assert.Equal(sessionWritten, pending!.SessionWritten);
            pending.Completed(committed);
        }, blocking: true);

        var result = Assert.Single(network.GetPeerMessagesFromType<SendInformationMessage>(player));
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
