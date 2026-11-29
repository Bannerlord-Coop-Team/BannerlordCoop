using Common.Util;
using GameInterface.Services.MapEvents;
using TaleWorlds.CampaignSystem.Encounters;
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
        Assert.True(tracker.TryStart(party, joinedEvent, "request", encounter: null));
        Assert.False(tracker.TryStart(party, joinedEvent, "second-request", encounter: null));
        Assert.True(tracker.IsWaitingFor(party, joinedEvent));
        Assert.False(tracker.IsWaitingFor(party, otherEvent));
        Assert.True(tracker.IsWaiting(party));

        Assert.False(tracker.TryComplete("other-request", out _));
        Assert.True(tracker.IsWaitingFor(party, joinedEvent));

        Assert.True(tracker.TryComplete("request", out var completed));
        Assert.Same(party, completed.Party);
        Assert.Same(joinedEvent, completed.MapEvent);
        Assert.False(tracker.IsWaitingFor(party, joinedEvent));
        Assert.False(tracker.IsWaiting(party));
        Assert.True(tracker.TryStart(party, joinedEvent, "next-request", encounter: null));
    }

    [Fact]
    public void TryComplete_ProvisionalAcceptance_KeepsJoinPendingUntilCorrection()
    {
        var encounter = ObjectHelper.SkipConstructor<PlayerEncounter>();
        Assert.True(tracker.TryStart(party, joinedEvent, "request", encounter));

        Assert.True(tracker.TryAcceptProvisionally("request"));

        Assert.True(tracker.IsWaitingFor(party, joinedEvent));
        Assert.False(tracker.TryStart(party, joinedEvent, "new-request", encounter: null));
        Assert.False(tracker.TryComplete("different-request", out _));
        Assert.True(tracker.TryComplete("request", out var corrected));
        Assert.Same(encounter, corrected.Encounter);
        Assert.False(tracker.TryComplete("request", out _));
    }

    [Fact]
    public void ConfirmAttachment_EndsProvisionalJoinOnlyForItsBattle()
    {
        Assert.True(tracker.TryStart(party, joinedEvent, "request", encounter: null));
        Assert.True(tracker.TryAcceptProvisionally("request"));

        tracker.ConfirmAttachment(party, ObjectHelper.SkipConstructor<MapEvent>());
        Assert.True(tracker.IsWaitingFor(party, joinedEvent));

        tracker.ConfirmAttachment(party, joinedEvent);
        Assert.False(tracker.IsWaiting(party));
        Assert.False(tracker.TryComplete("request", out _));
    }
}
