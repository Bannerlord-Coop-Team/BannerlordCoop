using System;
using Common;
using Coop.Api.Messaging;
using Common.Network;
using GameInterface.Services.CampaignService.Messages;
using Coop.Api.Commands;
using GameInterface.Configuration;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using static TaleWorlds.Library.CommandLineFunctionality;

namespace GameInterface.Services.CampaignService.Commands;

internal class ModOptionsCommands
{
    private static CoopCommandResult Succeeded(string output) =>
        new CoopCommandResult(true, output);

    private static CoopCommandResult Failed(string output) =>
        new CoopCommandResult(false, output, "command_failed");

    // Changes one on/off option until the server restarts and sends the new options to every player.
    private static CoopCommandResult SetForSession(ICoopCommand command, ICoopCommandArgs args, INetwork network,
        IMessageBroker broker, string optionName, Func<bool, ModOptions> withOption)
    {
        if (args.Count != 1 || !bool.TryParse(args[0], out bool enabled))
            return Failed($"Usage: {command.Prefix}.{command.Name} true|false");
        ModConfigProvider.ModOptions = withOption(enabled);
        broker.Publish(command, new ModConfigApplied(ModConfigProvider.ModOptions));
        network.SendAll(new NetworkLoadModConfig(ModConfigProvider.ModOptions));
        return Succeeded(optionName + (enabled ? " enabled" : " disabled") + " for this session.");
    }

    public sealed class VoiceEnabledCoopCommand : ICoopCommand
    {
        private readonly INetwork network;
        private readonly IMessageBroker broker;
        public VoiceEnabledCoopCommand(INetwork network, IMessageBroker broker)
        {
            this.network = network;
            this.broker = broker;
        }
        public string Prefix => "coop.debug.mod_config";
        public string Name => "voice_enabled";
        public CoopCommandSide Side => CoopCommandSide.Server;
        public string Description => "Enables or disables voice for the entire server this session.";
        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[] { new ExpectedArgs("value", "true or false", isRequired: true) };
        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (!ModInformation.IsServer) return Failed("Run this command on the server.");
            return SetForSession(this, args, network, broker,
                "Server voice", enabled => new ModOptions(ModConfigProvider.ModOptions, voiceEnabled: enabled));
        }
    }

    /// <summary>[Server] Turns practice battles between players on or off until the server stops.</summary>
    public sealed class PracticeBattlesEnabledCoopCommand : ICoopCommand
    {
        private readonly INetwork network;
        private readonly IMessageBroker broker;
        public PracticeBattlesEnabledCoopCommand(INetwork network, IMessageBroker broker)
        {
            this.network = network;
            this.broker = broker;
        }
        public string Prefix => "coop.debug.mod_config";
        public string Name => "practice_battles_enabled";
        public CoopCommandSide Side => CoopCommandSide.Server;
        public string Description => "Allows or blocks practice battles between players for this session.";
        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[] { new ExpectedArgs("value", "true or false", isRequired: true) };
        public CoopCommandResult ProcessCommand(ICoopCommandArgs args) => SetForSession(this, args, network, broker,
            "Practice battles", enabled => new ModOptions(ModConfigProvider.ModOptions, practiceBattlesEnabled: enabled));
    }

    public sealed class ModConfigListCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.mod_config";

        public string Name => "list";

        public string Description => "Reports list.";

        public CoopCommandSide Side => CoopCommandSide.Both;

        public IExpectedArgs[] ExpectedArgs { get; } = Array.Empty<IExpectedArgs>();

        public CoopCommandResult ProcessCommand(ICoopCommandArgs strings)
        {
            StringBuilder stringBuilder = new();

            var modOptions = ModConfigProvider.ModOptions;

            foreach (PropertyInfo property in typeof(ModOptions).GetProperties(BindingFlags.Instance | BindingFlags.Public))
            {
                string name = property.Name;
                string value = property.GetValue(modOptions)?.ToString() ?? "null";

                stringBuilder.AppendLine($"{name}: {value}");
            }

            return Succeeded(stringBuilder.ToString());
        }
    }
}
