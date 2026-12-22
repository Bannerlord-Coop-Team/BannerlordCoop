using Missions.Agents.Handlers;
using Xunit;

namespace Coop.Tests.Missions.Agents;

/// <summary>Release attempts belong to the installed clip across snapshots and native ticks.</summary>
public class ActionOverrideTests
{
    [Fact]
    public void RepeatedRequests_PreserveBudget_ExhaustedClipRestarts_ClearedClipDoesNot()
    {
        var action = new RemoteAgentActionProcessor.ActionOverride(42, isGuardPresentation: true);
        Assert.True(action.TryStartRelease());
        Assert.False(action.RecordResult(cleared: false));
        Assert.False(action.TryStartRelease());
        Assert.False(action.RecordResult(cleared: false));
        Assert.True(action.RecordResult(cleared: false));
        Assert.False(action.IsReleasing);

        Assert.True(action.TryStartRelease());
        Assert.True(action.IsGuardPresentation);
        Assert.False(action.RecordResult(cleared: true));
        Assert.False(action.TryStartRelease());
    }

    [Fact]
    public void CancelRelease_KeepsTheClipForTheNextExit()
    {
        var action = new RemoteAgentActionProcessor.ActionOverride(42, isGuardPresentation: false);
        Assert.True(action.TryStartRelease());
        Assert.False(action.RecordResult(cleared: false));
        action.CancelRelease();

        Assert.False(action.IsReleasing);
        Assert.True(action.TryStartRelease());
        Assert.False(action.RecordResult(cleared: false));
        Assert.False(action.RecordResult(cleared: false));
        Assert.True(action.RecordResult(cleared: false));
    }
}
