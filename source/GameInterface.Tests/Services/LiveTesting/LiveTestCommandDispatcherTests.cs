using Common;
using Common.Commands;
using Coop.Api.Commands;
using GameInterface.Services.LiveTesting;
using Moq;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using TaleWorlds.Library;
using Xunit;

namespace GameInterface.Tests.Services.LiveTesting;

public class LiveTestCommandDispatcherTests
{
    private const string DebugCommand = "coop.debug.live_testing_dispatcher_test.capture";
    private const string NonDebugCommand = "live_testing_dispatcher_test.capture";

    private static int nonDebugInvocations;

    static LiveTestCommandDispatcherTests()
    {
        RuntimeHelpers.RunModuleConstructor(typeof(Coop.Tests.Mocks.TestNetwork).Module.ModuleHandle);
    }

    [Fact]
    public void Execute_WhenDebugCommandExists_PreservesArguments()
    {
        var arguments = new List<string>
        {
            "argument with spaces",
            "identifier-42",
        };

        LiveTestCommandResult result = new LiveTestCommandDispatcher().Execute(DebugCommand, arguments);

        Assert.True(result.Found);
        Assert.Equal("argument with spaces|identifier-42", result.Output);
    }

    [Fact]
    public void Execute_WhenFrameworkCommandExists_PreservesStructuredArguments()
    {
        const string commandName = "coop.live_testing_dispatcher_test.framework_capture";
        var registry = new CoopCommandRegistry(
            new[] { new FrameworkCaptureCommand() },
            Mock.Of<ILogger>());
        var dispatcher = new LiveTestCommandDispatcher(registry, new CoopCommandArgsFactory());
        var arguments = new List<string>
        {
            "argument with spaces",
            "quoted \"value\"",
        };

        LiveTestCommandResult result = dispatcher.Execute(commandName, arguments);

        Assert.Contains(commandName, dispatcher.GetCommandNames());
        Assert.True(result.Found);
        Assert.Equal("argument with spaces|quoted \"value\"", result.Output);
    }

    [Fact]
    public void EnsureReady_CollectsCommandFunctions()
    {
        Assert.True(new LiveTestCommandDispatcher().EnsureReady());
    }

    [Fact]
    public void GetCommandNames_ReturnsSortedDebugCommands()
    {
        IReadOnlyList<string> commandNames = new LiveTestCommandDispatcher().GetCommandNames();

        Assert.Contains(DebugCommand, commandNames);
        Assert.DoesNotContain(NonDebugCommand, commandNames);
        Assert.Equal(
            commandNames.OrderBy(command => command, StringComparer.Ordinal),
            commandNames);
    }

    [Fact]
    public void Execute_WhenDebugCommandDoesNotExist_ReturnsNotFound()
    {
        const string command = "coop.debug.live_testing_dispatcher_test.missing";

        LiveTestCommandResult result = new LiveTestCommandDispatcher().Execute(command, new List<string>());

        Assert.False(result.Found);
        Assert.Equal($"Could not find the command {command}", result.Output);
    }

    [Fact]
    public void Execute_WhenCommandIsNotDebug_RejectsWithoutInvokingIt()
    {
        nonDebugInvocations = 0;

        LiveTestCommandResult result = new LiveTestCommandDispatcher().Execute(NonDebugCommand, new List<string>());

        Assert.False(result.Found);
        Assert.Equal("Only registered co-op commands and legacy coop.debug.* commands may be run through live testing", result.Output);
        Assert.Equal(0, nonDebugInvocations);
    }

    [CommandLineFunctionality.CommandLineArgumentFunction("capture", "coop.debug.live_testing_dispatcher_test")]
    private static string CaptureArguments(List<string> arguments)
    {
        return string.Join("|", arguments);
    }

    [CommandLineFunctionality.CommandLineArgumentFunction("capture", "live_testing_dispatcher_test")]
    private static string CaptureNonDebugInvocation(List<string> arguments)
    {
        nonDebugInvocations++;
        return "invoked";
    }

    private sealed class FrameworkCaptureCommand : ICoopCommand
    {
        public string Prefix => "coop.live_testing_dispatcher_test";

        public string Name => "framework_capture";

        public string Description => "Captures structured live-test arguments.";

        public CoopCommandSide Side => CoopCommandSide.Both;

        public IExpectedArgs[] ExpectedArgs => new IExpectedArgs[]
        {
            new ExpectedArgs("first", "The first value to capture."),
            new ExpectedArgs("second", "The second value to capture."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            return new CoopCommandResult(true, string.Join("|", args));
        }
    }
}
