using Common;
using Common.Commands;
using Coop.Api.Commands;
using GameInterface.Tests.Utils.Commands;
using GameInterface;
using Serilog;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using TaleWorlds.Library;
using Xunit;

namespace GameInterface.Tests.Services.Commands;

[Collection(global::GameInterface.Tests.ModInformationRoleCollection.Name)]
public class CharacterFactionCoopCommandTests
{
    private static readonly HashSet<string> OwningTypes = new HashSet<string>
    {
        "AlleyDebugCommand",
        "AlleyRecruitDebugCommand",
        "ArmyDebugCommand",
        "ClanDebugCommands",
        "CompanionsCommands",
        "HeroBoostFighterDebugCommand",
        "HeroConversationDebugCommand",
        "HeroDebugCommand",
        "KingdomDebugCommand",
        "MarriageBarterDebugCommands",
        "RomanceDebugCommand",
        "DeletePlayerCommand",
        "PlayerDebugCommands",
    };

    [Fact]
    public void MigratedCommands_AreDirectCommandsInTheirOwningTypes()
    {
        Type[] commandTypes = GetCommandTypes();

#if DEBUG
        Assert.Equal(152, commandTypes.Length);
#else
        Assert.Equal(142, commandTypes.Length);
#endif
        Assert.All(commandTypes, type =>
        {
            Assert.Equal(typeof(object), type.BaseType);
            Assert.Equal(new[] { typeof(ICoopCommand) }, type.GetInterfaces());
            Assert.NotNull(type.DeclaringType);
            Assert.Contains(type.DeclaringType.Name, OwningTypes);
            Assert.EndsWith("CoopCommand", type.Name);
        });
    }

    [Fact]
    public void MigratedCommands_HaveUniqueNormalizedMetadata()
    {
        ICoopCommand[] commands = CreateCommands();
        var registry = new CoopCommandRegistry(commands, new LoggerConfiguration().CreateLogger());

        Assert.Equal(commands.Length, registry.Commands.Count);
        Assert.Equal(
            commands.Length,
            commands.Select(command => $"{command.Prefix}.{command.Name}").Distinct().Count());
        Assert.All(commands, command =>
        {
            Assert.Matches("^coop(?:\\.[a-z0-9_]+)*$", command.Prefix);
            Assert.Matches("^[a-z0-9]+(?:_[a-z0-9]+)*$", command.Name);
            Assert.False(string.IsNullOrWhiteSpace(command.Description));
            Assert.NotNull(command.ExpectedArgs);
            Assert.All(command.ExpectedArgs, expectedArg =>
            {
                Assert.Matches("^[a-z0-9]+(?:_[a-z0-9]+)*$", expectedArg.Name);
                Assert.False(string.IsNullOrWhiteSpace(expectedArg.Description));
            });
        });
    }

    [Fact]
    public void TargetedAttributedMethods_AreReplaced()
    {
        MethodInfo[] attributedMethods = typeof(GameInterfaceModule).Assembly.GetTypes()
            .Where(type => OwningTypes.Contains(type.Name))
            .SelectMany(type => type.GetMethods(
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Where(method => method.IsDefined(
                typeof(CommandLineFunctionality.CommandLineArgumentFunction), inherit: false))
            .ToArray();

        Assert.Empty(attributedMethods);
    }

    [Fact]
    public void LogicalNames_UseFixedQuotedArgumentSlots()
    {
        ICoopCommand setGold = CreateCommand("coop.debug.hero", "set_gold");
        ICoopCommand createKingdom = CreateCommand("coop.debug.kingdom", "create");
        ICoopCommand clanEconomy = CreateCommand("coop.debug.clan", "economy");

        Assert.Equal(2, setGold.ExpectedArgs.Length);
        Assert.Contains("quote", setGold.ExpectedArgs[0].Description, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, createKingdom.ExpectedArgs.Length);
        Assert.All(createKingdom.ExpectedArgs, expected => Assert.Contains("quote", expected.Description, StringComparison.OrdinalIgnoreCase));
        Assert.Single(clanEconomy.ExpectedArgs);
        Assert.Contains("quote", clanEconomy.ExpectedArgs[0].Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ClanInfoNames_KeepSummaryAndSeparateFieldDump()
    {
        ICoopCommand info = CreateCommand("coop.debug.clan", "info");
        ICoopCommand fieldDump = CreateCommand("coop.debug.clan", "field_dump");

        Assert.Contains("curated summary", info.Description);
        Assert.Contains("every field", fieldDump.Description);
    }

    [Fact]
    public void KingdomAddDecisionUsage_DescribesFixedDecisionSlots()
    {
        ICoopCommand command = CreateCommand("coop.debug.kingdom", "add_decision_usage");

        CoopCommandResult result = command.ProcessCommand(new TestArgs(Array.Empty<string>()));

        Assert.True(result.Succeeded);
        Assert.Contains("[decisionArg1] [decisionArg2] [decisionArg3]", result.Output);
        Assert.DoesNotContain("decisionTypeArgs", result.Output);
    }

    [Fact]
    public void Registry_RejectsInvalidArgumentCountBeforeCommandLogic()
    {
        bool originalIsServer = ModInformation.IsServer;
        try
        {
            ModInformation.IsServer = true;
            ICoopCommand command = CreateCommand("coop.debug.hero", "set_gold");
            var registry = new CoopCommandRegistry(
                new[] { command },
                new LoggerConfiguration().CreateLogger());

            CoopCommandResult result = registry.ProcessCommand(
                $"{command.Prefix}.{command.Name}",
                new TestArgs(Array.Empty<string>()));

            Assert.False(result.Succeeded);
            Assert.Equal("invalid_arguments", result.ErrorCode);
            Assert.Contains("<hero_name>", result.Output);
        }
        finally
        {
            ModInformation.IsServer = originalIsServer;
        }
    }

    [Theory]
    [InlineData("coop.debug.army", "create", "Command is only available to run on the server", "empire", "town_ES1", "hero", "Raider")]
    [InlineData("coop.debug.romance", "marry", "Command can only be run on the server.", "player", "npc")]
    [InlineData("coop.debug.hero", "kill_npc", "The 'coop.debug.hero.kill_npc' command cannot be used on the client. It is intended for server use only.", "npc", "old_age", "player")]
    [InlineData("coop.debug.kingdom", "force_ally", "Command is only available to run on the server", "empire", "empire_s")]
    [InlineData("coop.debug.kingdom", "force_trade_agreement", "Command is only available to run on the server", "empire", "empire_s")]
    [InlineData("coop.debug.kingdom", "declare_war", "Run this command on the server.", "empire", "empire_s", "hostility", "player")]
    [InlineData("coop.debug.kingdom", "make_peace", "Run this command on the server.", "empire", "empire_s", "player")]
    [InlineData("coop.debug.clan", "change_clan_kingdom", "Command is only available to run on the server", "clan", "empire_s", "defection", "player")]
    [InlineData("coop.debug.clan", "leave_kingdom", "Command is only available to run on the server", "clan", "rebellion", "player")]
    public void ServerCommands_RunOnClient_ReturnExplicitFailures(
        string prefix,
        string name,
        string expectedOutput,
        params string[] args)
    {
        bool originalIsServer = ModInformation.IsServer;
        try
        {
            ModInformation.IsServer = false;
            CoopCommandResult result = CreateCommand(prefix, name).ProcessCommand(new TestArgs(args));

            Assert.False(result.Succeeded);
            Assert.Equal("command_failed", result.ErrorCode);
            Assert.Equal(expectedOutput, result.Output);
        }
        finally
        {
            ModInformation.IsServer = originalIsServer;
        }
    }

    [Theory]
    [InlineData("force_ally")]
    [InlineData("force_trade_agreement")]
    [InlineData("declare_war")]
    [InlineData("make_peace")]
    public void KingdomForceCommands_RegistryRejectsClientExecution(string name)
    {
        bool originalIsServer = ModInformation.IsServer;
        try
        {
            ModInformation.IsServer = false;
            ICoopCommand command = CreateCommand("coop.debug.kingdom", name);
            Assert.Equal(CoopCommandSide.Server, command.Side);
            var registry = new CoopCommandRegistry(
                new[] { command },
                new LoggerConfiguration().CreateLogger());

            CoopCommandResult result = registry.ProcessCommand(
                $"{command.Prefix}.{command.Name}",
                new TestArgs(name == "declare_war"
                    ? new[] { "empire", "empire_s", "default", "player" }
                    : name == "make_peace"
                        ? new[] { "empire", "empire_s", "player" }
                        : new[] { "empire", "empire_s" }));

            Assert.False(result.Succeeded);
            Assert.Equal("command_wrong_side", result.ErrorCode);
        }
        finally
        {
            ModInformation.IsServer = originalIsServer;
        }
    }

    private static ICoopCommand CreateCommand(string prefix, string name) =>
        Assert.Single(CreateCommands(), command => command.Prefix == prefix && command.Name == name);

    private static Type[] GetCommandTypes() =>
        typeof(GameInterfaceModule).Assembly.GetTypes()
            .Where(type => type.IsClass &&
                           !type.IsAbstract &&
                           type.DeclaringType != null &&
                           OwningTypes.Contains(type.DeclaringType.Name) &&
                           typeof(ICoopCommand).IsAssignableFrom(type))
            .ToArray();

    private static ICoopCommand[] CreateCommands() =>
        GetCommandTypes()
            .Select(CommandTestFactory.Create<ICoopCommand>)
            .ToArray();

    private sealed class TestArgs : ICoopCommandArgs
    {
        private readonly IReadOnlyList<string> values;

        public TestArgs(IReadOnlyList<string> values)
        {
            this.values = values;
        }

        public int Count => values.Count;

        public string this[int index] => values[index];

        public IEnumerator<string> GetEnumerator() => values.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
