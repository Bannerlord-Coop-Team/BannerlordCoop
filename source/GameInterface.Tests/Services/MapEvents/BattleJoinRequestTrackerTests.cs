using Common.Util;
using GameInterface.Services.MapEvents;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using Xunit;

namespace GameInterface.Tests.Services.MapEvents;

/// <summary>Covers tracking, scoping, and completing pending client battle join requests.</summary>
public class BattleJoinRequestTrackerTests
{
    private readonly BattleJoinRequestTracker tracker = new BattleJoinRequestTracker();
    private readonly PartyBase party = ObjectHelper.SkipConstructor<PartyBase>();
    private readonly MapEvent joinedEvent = ObjectHelper.SkipConstructor<MapEvent>();

    // A waiting join blocks duplicate starts, scopes waiting checks to its map event, and completes by request id without needing a party lookup.
    [Fact]
    public void TryStart_WhileWaiting_ScopesToMapEventAndCompletesByRequestId()
    {
        var otherEvent = ObjectHelper.SkipConstructor<MapEvent>();
        Assert.True(tracker.TryStart(party, joinedEvent, "request"));
        Assert.False(tracker.TryStart(party, joinedEvent, "second-request"));
        Assert.True(tracker.IsWaitingFor(party, joinedEvent));
        Assert.False(tracker.IsWaitingFor(party, otherEvent));
        Assert.True(tracker.TryGetWaiting(party, out var waitingEvent, out var waitingRequestId));
        Assert.Same(joinedEvent, waitingEvent);
        Assert.Equal("request", waitingRequestId);

        Assert.False(tracker.TryComplete("other-request", out _, out _));
        Assert.True(tracker.IsWaitingFor(party, joinedEvent));

        Assert.True(tracker.TryComplete("request", out var completedParty, out var completedEvent));
        Assert.Same(party, completedParty);
        Assert.Same(joinedEvent, completedEvent);
        Assert.False(tracker.IsWaitingFor(party, joinedEvent));
        Assert.False(tracker.TryGetWaiting(party, out _, out _));
        Assert.True(tracker.TryStart(party, joinedEvent, "next-request"));
    }
}
