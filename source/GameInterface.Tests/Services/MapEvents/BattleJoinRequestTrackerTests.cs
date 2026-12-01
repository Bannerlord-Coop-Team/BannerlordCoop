using Common.Util;
using GameInterface.Services.MapEvents;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using Xunit;

namespace GameInterface.Tests.Services.MapEvents;

/// <summary>Covers the pending join identity and how a reply releases a party's request.</summary>
public class BattleJoinRequestTrackerTests
{
    [Fact]
    public void TryStart_WhileWaiting_KeepsTheOriginalJoinUntilItsReply()
    {
        var tracker = new BattleJoinRequestTracker();
        var party = ObjectHelper.SkipConstructor<PartyBase>();
        var battle = ObjectHelper.SkipConstructor<MapEvent>();
        var encounter = ObjectHelper.SkipConstructor<PlayerEncounter>();
        Assert.True(tracker.TryStart(party, battle, "request", encounter));

        Assert.False(tracker.TryStart(party, battle, "second-request", encounter));
        Assert.False(tracker.TryComplete("other-request", out _));
        Assert.True(tracker.TryGetPendingJoin(party, out var pending));
        Assert.Same(battle, pending.MapEvent);
        Assert.Same(encounter, pending.Encounter);

        Assert.True(tracker.TryComplete("request", out var completed));
        Assert.Same(party, completed.Party);
        Assert.Same(battle, completed.MapEvent);
        Assert.Same(encounter, completed.Encounter);
        Assert.False(tracker.TryGetPendingJoin(party, out _));
        Assert.True(tracker.TryStart(party, battle, "next-request", encounter));
    }

    [Fact]
    public void IsPendingForBattleOf_WhenEncounterIsRebuilt_MatchesItsBattle()
    {
        var tracker = new BattleJoinRequestTracker();
        var party = ObjectHelper.SkipConstructor<PartyBase>();
        var battle = ObjectHelper.SkipConstructor<MapEvent>();
        var original = ObjectHelper.SkipConstructor<PlayerEncounter>();
        original._mapEvent = battle;
        var rebuilt = ObjectHelper.SkipConstructor<PlayerEncounter>();
        rebuilt._mapEvent = battle;
        var unrelated = ObjectHelper.SkipConstructor<PlayerEncounter>();
        unrelated._mapEvent = ObjectHelper.SkipConstructor<MapEvent>();
        Assert.True(tracker.TryStart(party, battle, "request", original));

        Assert.True(tracker.IsPendingForBattleOf(party, rebuilt));
        Assert.False(tracker.IsPendingForBattleOf(party, unrelated));
    }
}
