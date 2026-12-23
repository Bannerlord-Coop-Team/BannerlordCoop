using Common.Commands;
using Coop.Api.Commands;
using Coop.Core.Server.Connections;
using Coop.Core.Server.Services.Shutdown;
using Coop.Core.Server.Services.Shutdown.Commands;
using Moq;
using System;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Coop.Tests.Server.Services.Shutdown;

/// <summary>Exercises the dedicated host command with a live join fence and simulated save outcomes.</summary>
public class StopIfEmptyCommandTests
{
    private readonly ServerJoinAdmission admission = new();
    private readonly Mock<IConnectionCollection> connections = new();
    private readonly Mock<ISavedServerStop> host = new();
    private readonly Mock<IServerShutdownCoordinator> shutdown = new();
    private readonly StopIfEmptyCommand command;
    private Action<bool>? finishSave;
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
        host.SetupGet(h => h.IsServing).Returns(() => serving);
        host.Setup(h => h.TryRequestSavedExit(It.IsAny<Action<bool>>())).Returns((Action<bool> completed) =>
        {
            Assert.False(admission.IsOpen);
            saves++;
            if (!acceptSave) return false;
            finishSave = completed;
            serving = false;
            return true;
        });
        command = new StopIfEmptyCommand(admission, connections.Object, host.Object, shutdown.Object);
    }

    [Fact]
    public void OccupiedServerReopensJoinsWithoutSaving()
    {
        Assert.True(admission.TryAdmit(() => peers = new[] { Mock.Of<IConnectionLogic>() }));
        var occupied = Execute();
        Assert.True(occupied.Succeeded);
        Assert.Matches("^occupied run=[0-9a-f]{32} peers=1$", occupied.Output);
        Assert.True(admission.IsOpen);
        Assert.Equal(0, saves);
    }

    [Fact]
    public void FailedSaveReportsFailureAndReopensJoinsForRetry()
    {
        var stopping = Execute();
        Assert.True(stopping.Succeeded);
        Assert.Matches("^stopping run=[0-9a-f]{32} peers=0$", stopping.Output);
        var run = stopping.Output.Split(' ')[1];
        CoopCommandResult? completion = null;
        Assert.IsType<DeferredCoopCommandResult>(stopping).Completion.Observe(result => completion = result);
        Assert.False(admission.TryAdmit(() => Assert.Fail("Join admitted during save")));
        Assert.Null(completion);
        var secondStop = Execute();
        Assert.False(secondStop.Succeeded);
        Assert.Equal("The dedicated host is not serving.", secondStop.Output);
        Assert.Equal(1, saves);

        // The mock marks a requested save as not serving. A failed save restores serving so retry can be tested.
        serving = true;
        finishSave!(false);
        Assert.NotNull(completion);
        Assert.False(completion.Succeeded);
        Assert.Equal($"save_failed {run} peers=0", completion.Output);
        Assert.True(admission.IsOpen);

        var retry = Execute();
        Assert.True(retry.Succeeded);
        Assert.Equal(stopping.Output, retry.Output);
    }

    [Fact]
    public async Task InFlightRegistrationIsCountedBeforeDecidingWhetherToSave()
    {
        using var registering = new ManualResetEventSlim();
        using var releaseRegistration = new ManualResetEventSlim();
        using var commandStarted = new ManualResetEventSlim();
        using var snapshotRead = new ManualResetEventSlim();
        connections.Setup(c => c.GetSnapshot()).Returns(() =>
        {
            snapshotRead.Set();
            return peers;
        });
        var registration = Task.Factory.StartNew(() => admission.TryAdmit(() =>
        {
            registering.Set();
            if (!releaseRegistration.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
            peers = new[] { Mock.Of<IConnectionLogic>() };
        }), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        Task<CoopCommandResult> stop;
        bool readBeforeRegistrationFinished;
        try
        {
            Assert.True(registering.Wait(TimeSpan.FromSeconds(5)));
            stop = Task.Factory.StartNew(() =>
            {
                commandStarted.Set();
                return Execute();
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            Assert.True(commandStarted.Wait(TimeSpan.FromSeconds(5)));
            const int rosterReadWindowMilliseconds = 300;
            // Give a command that skips the fence time to read the roster before the registration releases it.
            await Task.WhenAny(stop, Task.Delay(rosterReadWindowMilliseconds));
            readBeforeRegistrationFinished = snapshotRead.IsSet;
        }
        finally
        {
            releaseRegistration.Set();
        }
        Assert.True(await registration.WaitAsync(TimeSpan.FromSeconds(5)));
        var result = await stop.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(readBeforeRegistrationFinished, "The command read the roster while registration held admission.");
        Assert.Matches("^occupied run=[0-9a-f]{32} peers=1$", result.Output);
        Assert.Equal(0, saves);
    }

    [Fact]
    public void CountdownWithOpenJoinsKeepsOwnershipOfShutdown()
    {
        shutdown.SetupGet(value => value.IsRestartActive).Returns(true);

        Assert.False(Execute().Succeeded);
        Assert.True(admission.IsOpen);
        Assert.Equal(0, saves);
    }

    [Fact]
    public void SuccessfulSaveReportsCompletionAndKeepsAdmissionClosedUntilExit()
    {
        var stopping = Execute();
        var run = stopping.Output.Split(' ')[1];
        CoopCommandResult? completion = null;
        Assert.IsType<DeferredCoopCommandResult>(stopping).Completion.Observe(result => completion = result);
        Assert.Null(completion);

        finishSave!(true);

        Assert.NotNull(completion);
        Assert.True(completion.Succeeded);
        Assert.Equal($"saved {run} peers=0", completion.Output);
        Assert.False(admission.IsOpen);
    }

    [Fact]
    public void RefusedSaveReopensJoins()
    {
        acceptSave = false;
        Assert.False(Execute().Succeeded);
        Assert.True(admission.IsOpen);
        Assert.Equal(1, saves);
    }

    private CoopCommandResult Execute() => command.ProcessCommand(new CoopCommandArgsFactory().FromValues(Array.Empty<string>()));
}
