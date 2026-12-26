using Common;
using Common.Commands;
using Common.Network;
using Coop.Api.Commands;
using Coop.Api.Messaging;
using GameInterface.Configuration;
using GameInterface.Services.CampaignService.Commands;
using GameInterface.Services.CampaignService.Messages;
using Moq;
using System;
using Xunit;

namespace GameInterface.Tests.Services.CampaignService;

/// <summary>The console command that turns practice battles on or off for the running session.</summary>
[Collection("ModConfigSerial")]
public class PracticeBattlesEnabledCommandTests : IDisposable
{
    private const string CommandName = "coop.debug.mod_config.practice_battles_enabled";
    private readonly bool wasServer = ModInformation.IsServer;
    private readonly ModOptions previousOptions = ModConfigProvider.ModOptions;
    private readonly Mock<INetwork> network = new();
    private readonly Mock<IMessageBroker> broker = new();
    private readonly CoopCommandRegistry registry;

    public PracticeBattlesEnabledCommandTests()
    {
        registry = new CoopCommandRegistry(
            new[] { new ModOptionsCommands.PracticeBattlesEnabledCoopCommand(network.Object, broker.Object) },
            Mock.Of<Serilog.ILogger>());
        ModInformation.IsServer = true;
        ModConfigProvider.ModOptions = new ModOptions(new ModOptionsData { VoiceEnabled = false, WandererLimit = 75 });
    }

    public void Dispose()
    {
        ModInformation.IsServer = wasServer;
        ModConfigProvider.ModOptions = previousOptions;
    }

    [Fact]
    public void ServerCommand_ChangesOnlyPracticeBattles_AndSendsItToEveryPlayer()
    {
        Assert.False(ModConfigProvider.ModOptions.PracticeBattlesEnabled);

        foreach (var enabled in new[] { true, false })
        {
            Assert.True(Run(enabled ? "true" : "false").Succeeded);

            Assert.Equal(enabled, ModConfigProvider.ModOptions.PracticeBattlesEnabled);
            Assert.False(ModConfigProvider.ModOptions.VoiceEnabled);
            Assert.Equal(75, ModConfigProvider.ModOptions.WandererLimit);
            broker.Verify(x => x.Publish(It.IsAny<object>(),
                It.Is<ModConfigApplied>(m => m.ModOptions.PracticeBattlesEnabled == enabled)), Times.Once);
            network.Verify(x => x.SendAll(
                It.Is<NetworkLoadModConfig>(m => m.ModOptions.PracticeBattlesEnabled == enabled)), Times.Once);
        }
    }

    [Fact]
    public void WrongValueOrClient_ChangesAndSendsNothing()
    {
        Assert.False(Run("maybe").Succeeded);
        ModInformation.IsServer = false;
        Assert.Equal("command_wrong_side", Run("true").ErrorCode);

        Assert.False(ModConfigProvider.ModOptions.PracticeBattlesEnabled);
        broker.VerifyNoOtherCalls();
        network.VerifyNoOtherCalls();
    }

    private CoopCommandResult Run(string value)
        => registry.ProcessCommand(CommandName, new CoopCommandArgsFactory().FromValues(new[] { value }));
}
