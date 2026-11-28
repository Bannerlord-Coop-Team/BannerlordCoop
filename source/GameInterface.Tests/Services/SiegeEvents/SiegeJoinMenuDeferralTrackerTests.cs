using Common.Util;
using GameInterface.Services.MapEvents;
using GameInterface.Services.SiegeEvents;
using GameInterface.Tests.Utils;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using Xunit;

namespace GameInterface.Tests.Services.SiegeEvents;

/// <summary>
/// Covers when the siege join menu deferral holds, opens, or drops a join_siege_event activation.
/// </summary>
public class SiegeJoinMenuDeferralTrackerTests
{
    private readonly BattleJoinRequestTracker joinRequests = new BattleJoinRequestTracker();
    private readonly SiegeJoinMenuDeferralTracker tracker;
    private readonly MapEvent siege = CreateMapEvent(MapEvent.BattleTypes.Siege);
    private readonly PartyBase mainParty = ObjectHelper.SkipConstructor<PartyBase>();

    public SiegeJoinMenuDeferralTrackerTests()
    {
        tracker = new SiegeJoinMenuDeferralTracker(joinRequests);
    }

    [Fact]
    public void TryDefer_MainPartyJoinNotApplied_Defers()
    {
        Assert.True(joinRequests.TryStart(mainParty, siege, "siege-1", "req-1"));

        Assert.True(tracker.TryDefer(CreateEncounter(siege), mainParty));
    }

    [Fact]
    public void TryDefer_NonSiegeBattle_DoesNotDefer()
    {
        var fieldBattle = CreateMapEvent(MapEvent.BattleTypes.FieldBattle);
        Assert.True(joinRequests.TryStart(mainParty, fieldBattle, "field-1", "req-1"));

        Assert.False(tracker.TryDefer(CreateEncounter(fieldBattle), mainParty));
    }

    [Fact]
    public void TryDefer_JoinByOtherParty_DoesNotDefer()
    {
        Assert.True(joinRequests.TryStart(ObjectHelper.SkipConstructor<PartyBase>(), siege, "siege-1", "req-1"));

        Assert.False(tracker.TryDefer(CreateEncounter(siege), mainParty));
    }

    [Fact]
    public void TryDefer_MainPartyAlreadyJoined_DropsDeferral()
    {
        Assert.True(joinRequests.TryStart(mainParty, siege, "siege-1", "req-1"));
        var encounter = CreateEncounter(siege);
        Assert.True(tracker.TryDefer(encounter, mainParty));
        AttachToMapEvent(mainParty, siege);

        Assert.False(tracker.TryDefer(encounter, mainParty));
        Assert.Equal(SiegeJoinMenuDeferralResult.None, tracker.Consume(siege, encounter, mainParty));
    }

    [Fact]
    public void Consume_SameEncounterAfterJoin_OpensEvenAfterReplyCompletedRequest()
    {
        Assert.True(joinRequests.TryStart(mainParty, siege, "siege-1", "req-1"));
        var encounter = CreateEncounter(siege);
        Assert.True(tracker.TryDefer(encounter, mainParty));
        Assert.True(joinRequests.TryComplete(mainParty, "req-1"));
        AttachToMapEvent(mainParty, siege);

        Assert.Equal(SiegeJoinMenuDeferralResult.Open, tracker.Consume(siege, encounter, mainParty));
        Assert.Equal(SiegeJoinMenuDeferralResult.None, tracker.Consume(siege, encounter, mainParty));
    }

    [Fact]
    public void Consume_MainPartyNotJoinedYet_KeepsDeferral()
    {
        Assert.True(joinRequests.TryStart(mainParty, siege, "siege-1", "req-1"));
        var encounter = CreateEncounter(siege);
        Assert.True(tracker.TryDefer(encounter, mainParty));

        Assert.Equal(SiegeJoinMenuDeferralResult.None, tracker.Consume(siege, encounter, mainParty));

        AttachToMapEvent(mainParty, siege);
        Assert.Equal(SiegeJoinMenuDeferralResult.Open, tracker.Consume(siege, encounter, mainParty));
    }

    [Fact]
    public void Consume_EncounterChanged_DropsDeferral()
    {
        Assert.True(joinRequests.TryStart(mainParty, siege, "siege-1", "req-1"));
        Assert.True(tracker.TryDefer(CreateEncounter(siege), mainParty));
        var changedEncounter = CreateEncounter(siege);
        AttachToMapEvent(mainParty, siege);

        Assert.Equal(SiegeJoinMenuDeferralResult.DroppedForChangedEncounter, tracker.Consume(siege, changedEncounter, mainParty));
        Assert.Equal(SiegeJoinMenuDeferralResult.None, tracker.Consume(siege, changedEncounter, mainParty));
    }

    [Fact]
    public void Consume_OtherMapEvent_KeepsDeferral()
    {
        Assert.True(joinRequests.TryStart(mainParty, siege, "siege-1", "req-1"));
        var encounter = CreateEncounter(siege);
        Assert.True(tracker.TryDefer(encounter, mainParty));

        Assert.Equal(SiegeJoinMenuDeferralResult.None,
            tracker.Consume(CreateMapEvent(MapEvent.BattleTypes.Siege), encounter, mainParty));

        AttachToMapEvent(mainParty, siege);
        Assert.Equal(SiegeJoinMenuDeferralResult.Open, tracker.Consume(siege, encounter, mainParty));
    }

    [Fact]
    public void Clear_OtherRequestId_KeepsDeferral()
    {
        Assert.True(joinRequests.TryStart(mainParty, siege, "siege-1", "req-1"));
        var encounter = CreateEncounter(siege);
        Assert.True(tracker.TryDefer(encounter, mainParty));

        tracker.Clear("other-req");
        AttachToMapEvent(mainParty, siege);

        Assert.Equal(SiegeJoinMenuDeferralResult.Open, tracker.Consume(siege, encounter, mainParty));
    }

    [Fact]
    public void Clear_MatchingRequestId_DropsDeferral()
    {
        Assert.True(joinRequests.TryStart(mainParty, siege, "siege-1", "req-1"));
        var encounter = CreateEncounter(siege);
        Assert.True(tracker.TryDefer(encounter, mainParty));

        tracker.Clear("req-1");
        AttachToMapEvent(mainParty, siege);

        Assert.Equal(SiegeJoinMenuDeferralResult.None, tracker.Consume(siege, encounter, mainParty));
    }

    /// <summary>Creates a bare map event of the given battle type.</summary>
    private static MapEvent CreateMapEvent(MapEvent.BattleTypes battleType)
    {
        var mapEvent = ObjectHelper.SkipConstructor<MapEvent>();
        mapEvent.SetBattleType(battleType);
        return mapEvent;
    }

    /// <summary>Creates a player encounter on the given map event.</summary>
    private static PlayerEncounter CreateEncounter(MapEvent mapEvent)
    {
        var encounter = ObjectHelper.SkipConstructor<PlayerEncounter>();
        encounter._mapEvent = mapEvent;
        return encounter;
    }

    /// <summary>Puts the party on a side of the map event, as the applied join does.</summary>
    private static void AttachToMapEvent(PartyBase party, MapEvent mapEvent)
    {
        party._mapEventSide = new MapEventSide(mapEvent, BattleSideEnum.Attacker, party);
    }
}
