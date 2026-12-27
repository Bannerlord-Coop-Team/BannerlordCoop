using Common.Commands;
using Common.Network;
using Coop.Api.Commands;
using Coop.Api.Messaging;
using GameInterface.Configuration;
using GameInterface.Services.CampaignService.Commands;
using GameInterface.Services.CampaignService.Messages;
using Moq;
using Xunit;

namespace GameInterface.Tests.Services.CampaignService;

/// <summary>The console command that turns practice battles on or off for the running session.</summary>
public class PracticeBattlesEnabledCommandTests
{
    [Fact]
    public void Command_ChangesOnlyPracticeBattles_AndSendsItToEveryPlayer()
    {
        var options = new ModOptions(new ModOptionsData { VoiceEnabled = false, WandererLimit = 75 });
        var network = new Mock<INetwork>();
        var broker = new Mock<IMessageBroker>();
        var command = new ModOptionsCommands.PracticeBattlesEnabledCoopCommand(
            network.Object, broker.Object, () => options, changed => options = changed);
        Assert.Equal("coop.debug.mod_config.practice_battles_enabled", $"{command.Prefix}.{command.Name}");
        Assert.False(options.PracticeBattlesEnabled);

        foreach (var enabled in new[] { true, false })
        {
            Assert.True(command.ProcessCommand(new CoopCommandArgsFactory().FromValues(new[] { enabled ? "true" : "false" })).Succeeded);

            Assert.Equal(enabled, options.PracticeBattlesEnabled);
            Assert.False(options.VoiceEnabled);
            Assert.Equal(75, options.WandererLimit);
            broker.Verify(x => x.Publish(It.IsAny<object>(),
                It.Is<ModConfigApplied>(m => m.ModOptions.PracticeBattlesEnabled == enabled)), Times.Once);
            network.Verify(x => x.SendAll(
                It.Is<NetworkLoadModConfig>(m => m.ModOptions.PracticeBattlesEnabled == enabled)), Times.Once);
        }
    }
}
