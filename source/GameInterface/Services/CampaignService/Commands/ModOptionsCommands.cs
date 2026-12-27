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

    private static ModOptions ReadOptions() => ModConfigProvider.ModOptions;

    private static void StoreOptions(ModOptions options) => ModConfigProvider.ModOptions = options;

    /// <summary>Changes one on/off option until the server restarts and sends the new options to every player.</summary>
    private sealed class SessionSwitch
    {
        private readonly INetwork network;
        private readonly IMessageBroker broker;
        private readonly string optionName;
        private readonly Func<ModOptions> readOptions;
        private readonly Action<ModOptions> storeOptions;
        private readonly Func<ModOptions, bool, ModOptions> withOption;

        public SessionSwitch(INetwork network, IMessageBroker broker, string optionName,
            Func<ModOptions> readOptions, Action<ModOptions> storeOptions, Func<ModOptions, bool, ModOptions> withOption)
        {
            this.network = network;
            this.broker = broker;
            this.optionName = optionName;
            this.readOptions = readOptions;
            this.storeOptions = storeOptions;
            this.withOption = withOption;
        }

        public static IExpectedArgs[] Args() => new IExpectedArgs[] { new ExpectedArgs("value", "true or false", isRequired: true) };

        public CoopCommandResult Set(ICoopCommand command, ICoopCommandArgs args)
        {
            if (args.Count != 1 || !bool.TryParse(args[0], out bool enabled))
                return Failed($"Usage: {command.Prefix}.{command.Name} true|false");

            var options = withOption(readOptions(), enabled);
            storeOptions(options);
            broker.Publish(command, new ModConfigApplied(options));
            network.SendAll(new NetworkLoadModConfig(options));
            return Succeeded(optionName + (enabled ? " enabled" : " disabled") + " for this session.");
        }
    }

    public sealed class VoiceEnabledCoopCommand : ICoopCommand
    {
        private readonly SessionSwitch voice;
        public VoiceEnabledCoopCommand(INetwork network, IMessageBroker broker)
        {
            voice = new SessionSwitch(network, broker, "Server voice", ReadOptions, StoreOptions,
                (options, enabled) => new ModOptions(options, voiceEnabled: enabled));
        }
        public string Prefix => "coop.debug.mod_config";
        public string Name => "voice_enabled";
        public CoopCommandSide Side => CoopCommandSide.Server;
        public string Description => "Enables or disables voice for the entire server this session.";
        public IExpectedArgs[] ExpectedArgs { get; } = SessionSwitch.Args();
        public CoopCommandResult ProcessCommand(ICoopCommandArgs args) => voice.Set(this, args);
    }

    /// <summary>[Server] Turns practice battles between players on or off until the server stops.</summary>
    public sealed class PracticeBattlesEnabledCoopCommand : ICoopCommand
    {
        private readonly SessionSwitch practiceBattles;
        public PracticeBattlesEnabledCoopCommand(INetwork network, IMessageBroker broker)
            : this(network, broker, ReadOptions, StoreOptions) { }

        internal PracticeBattlesEnabledCoopCommand(
            INetwork network, IMessageBroker broker, Func<ModOptions> readOptions, Action<ModOptions> storeOptions)
        {
            practiceBattles = new SessionSwitch(network, broker, "Practice battles", readOptions, storeOptions,
                (options, enabled) => new ModOptions(options, practiceBattlesEnabled: enabled));
        }
        public string Prefix => "coop.debug.mod_config";
        public string Name => "practice_battles_enabled";
        public CoopCommandSide Side => CoopCommandSide.Server;
        public string Description => "Allows or blocks practice battles between players for this session.";
        public IExpectedArgs[] ExpectedArgs { get; } = SessionSwitch.Args();
        public CoopCommandResult ProcessCommand(ICoopCommandArgs args) => practiceBattles.Set(this, args);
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
