using Autofac;
using Common.Commands;
using Coop.Core.Server.Connections;
using Coop.Core.Server.Services.Shutdown;
using Coop.Core.Server.Services.Shutdown.Commands;
using Moq;
using System;
using System.Collections.Generic;
using Xunit;

namespace Coop.Tests.Server.Services.Shutdown;

/// <summary>Exercises the dedicated host command with a live join fence and simulated save outcomes.</summary>
public class StopIfEmptyCommandTests
{
    private readonly ServerJoinAdmission admission = new();
    private readonly Mock<IConnectionCollection> connections = new();
    private readonly Mock<IDisposable> timer = new();
    private readonly StopIfEmptyCommand command;
    private Action? tick;
    private bool serving = true;
    private bool acceptSave = true;
    private int saves;
    private IConnectionLogic[] peers = Array.Empty<IConnectionLogic>();

    public StopIfEmptyCommandTests()
    {
        connections.Setup(c => c.GetSnapshot()).Returns(() =>
        {
            Assert.False(admission.TryAdmit(() => Assert.Fail("Join passed the roster fence")));
            return peers;
        });
        command = new StopIfEmptyCommand(admission, connections.Object, () => serving, save =>
        {
            Assert.True(save);
            Assert.False(admission.IsOpen);
            saves++;
            if (acceptSave) serving = false;
        }, check => { tick = check; return timer.Object; });
    }

    [Fact]
    public void RegisteredPeerPreventsStop_ThenSameRunSavesWithJoinsFenced()
    {
        Assert.True(admission.TryAdmit(() => peers = new[] { Mock.Of<IConnectionLogic>() }));
        var occupied = Execute();
        Assert.True(occupied.Succeeded);
        Assert.Matches("^occupied run=[0-9a-f]{32} peers=1$", occupied.Output);
        var run = occupied.Output.Split(' ')[1];
        Assert.True(admission.IsOpen);
        Assert.Equal(0, saves);

        peers = Array.Empty<IConnectionLogic>();
        var stopping = Execute();
        Assert.True(stopping.Succeeded);
        Assert.Equal($"stopping {run} peers=0", stopping.Output);
        admission.Open(); // A concurrent countdown cancellation owns only its own fence.
        tick!();
        Assert.False(admission.TryAdmit(() => Assert.Fail("Join admitted during save")));
        Assert.False(Execute().Succeeded);
        Assert.Equal(1, saves);

        admission.Close(); // A countdown is now holding admission when the async save fails.
        serving = true;
        tick();
        timer.Verify(t => t.Dispose(), Times.Once);
        Assert.False(admission.IsOpen);
        admission.Open();
        Assert.True(admission.IsOpen);
    }

    [Fact]
    public void RefusedSaveReopensAdmission_AndLoadingHostCannotBeStopped()
    {
        serving = false;
        Assert.False(Execute().Succeeded);
        Assert.Equal(0, saves);
        serving = true;
        acceptSave = false;
        Assert.False(Execute().Succeeded);
        timer.Verify(t => t.Dispose(), Times.Once);
        Assert.True(admission.IsOpen);
        Assert.Equal(1, saves);
    }

    [Fact]
    public void AdvertisesOnlyWithTheDedicatedHostsSavedStopSignature()
    {
        var builder = new ContainerBuilder();
        builder.RegisterInstance(admission);
        builder.RegisterInstance(connections.Object).As<IConnectionCollection>();
        StopIfEmptyCommand.Register(builder, null!);
        StopIfEmptyCommand.Register(builder, typeof(OlderHost));
        StopIfEmptyCommand.Register(builder, typeof(CompatibleHost));
        using var container = builder.Build();
        var advertised = Assert.Single(container.Resolve<IEnumerable<ICoopCommand>>());
        Assert.Equal("coop.hosting.stop_if_empty", $"{advertised.Prefix}.{advertised.Name}");
        Assert.Equal(CoopCommandSide.Server, advertised.Side);
        Assert.Empty(advertised.ExpectedArgs);
    }

    private CoopCommandResult Execute() => command.ProcessCommand(new CoopCommandArgsFactory().FromValues(Array.Empty<string>()));

    private static class CompatibleHost
    {
        internal static bool IsServing => true;
        internal static void RequestStop(bool saveWorld) { }
        private static void CancelFailedStop() { }
    }

    private static class OlderHost
    {
        internal static bool IsServing => true;
        internal static void RequestStop(bool saveWorld) { }
    }
}
