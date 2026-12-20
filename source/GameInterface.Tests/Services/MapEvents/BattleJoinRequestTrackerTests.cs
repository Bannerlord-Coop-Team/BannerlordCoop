using Common.Util;
using GameInterface.Services.MapEvents;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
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

        Assert.False(tracker.TryStart(party, ObjectHelper.SkipConstructor<MapEvent>(), "second-request", encounter));
        Assert.False(tracker.TryComplete("other-request", out _));
        Assert.True(tracker.TryGetPendingJoin(party, out _));

        Assert.True(tracker.TryComplete("request", out _));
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
        var rebuilt = EncounterFacingBattle(battle);
        var unrelated = EncounterFacingBattle(ObjectHelper.SkipConstructor<MapEvent>());
        Assert.True(tracker.TryStart(party, battle, "request", original));

        Assert.True(tracker.IsPendingForBattleOf(party, rebuilt));
        Assert.False(tracker.IsPendingForBattleOf(party, unrelated));
    }

    [Fact]
    public void IsPendingForBattleOf_WhenEncounteredPartyLeft_MatchesTheEncountersBattle()
    {
        var tracker = new BattleJoinRequestTracker();
        var party = ObjectHelper.SkipConstructor<PartyBase>();
        var battle = ObjectHelper.SkipConstructor<MapEvent>();
        var encounter = ObjectHelper.SkipConstructor<PlayerEncounter>();
        encounter._mapEvent = battle;
        Assert.True(tracker.TryStart(party, battle, "request", encounter));

        Assert.True(tracker.IsPendingForBattleOf(party, encounter));
    }

    private static PlayerEncounter EncounterFacingBattle(MapEvent battle)
    {
        var encounteredParty = ObjectHelper.SkipConstructor<PartyBase>();
        encounteredParty._mapEventSide = new MapEventSide(battle, BattleSideEnum.Attacker, encounteredParty);
        var encounter = ObjectHelper.SkipConstructor<PlayerEncounter>();
        encounter._encounteredParty = encounteredParty;
        return encounter;
    }
}
