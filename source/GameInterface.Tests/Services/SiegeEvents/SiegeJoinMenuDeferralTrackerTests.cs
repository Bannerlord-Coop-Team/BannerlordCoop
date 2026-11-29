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
        var encounter = CreateEncounter(siege);
        Assert.True(joinRequests.TryStart(mainParty, siege, "req-1", encounter));

        Assert.True(tracker.TryDefer(encounter, mainParty));
    }

    [Fact]
    public void TryDefer_NonSiegeBattle_DoesNotDefer()
    {
        var fieldBattle = CreateMapEvent(MapEvent.BattleTypes.FieldBattle);
        var encounter = CreateEncounter(fieldBattle);
        Assert.True(joinRequests.TryStart(mainParty, fieldBattle, "req-1", encounter));

        Assert.False(tracker.TryDefer(encounter, mainParty));
    }

    [Fact]
    public void TryDefer_JoinByOtherParty_DoesNotDefer()
    {
        var encounter = CreateEncounter(siege);
        Assert.True(joinRequests.TryStart(ObjectHelper.SkipConstructor<PartyBase>(), siege, "req-1", encounter));

        Assert.False(tracker.TryDefer(encounter, mainParty));
    }

    [Fact]
    public void TryDefer_MainPartyAlreadyJoined_DropsDeferral()
    {
        var encounter = CreateEncounter(siege);
        Assert.True(joinRequests.TryStart(mainParty, siege, "req-1", encounter));
        Assert.True(tracker.TryDefer(encounter, mainParty));
        AttachToMapEvent(mainParty, siege);

        Assert.False(tracker.TryDefer(encounter, mainParty));
        Assert.Equal(SiegeJoinMenuDeferralResult.None, tracker.Consume(siege, encounter, mainParty));
    }

    [Fact]
    public void Consume_SameEncounterAfterJoin_OpensEvenAfterReplyCompletedRequest()
    {
        var encounter = CreateEncounter(siege);
        Assert.True(joinRequests.TryStart(mainParty, siege, "req-1", encounter));
        Assert.True(tracker.TryDefer(encounter, mainParty));
        Assert.True(joinRequests.TryComplete("req-1", out _, out _, out _));
        AttachToMapEvent(mainParty, siege);

        Assert.Equal(SiegeJoinMenuDeferralResult.Open, tracker.Consume(siege, encounter, mainParty));
        Assert.Equal(SiegeJoinMenuDeferralResult.None, tracker.Consume(siege, encounter, mainParty));
    }

    [Fact]
    public void Consume_MainPartyNotJoinedYet_KeepsDeferral()
    {
        var encounter = CreateEncounter(siege);
        Assert.True(joinRequests.TryStart(mainParty, siege, "req-1", encounter));
        Assert.True(tracker.TryDefer(encounter, mainParty));

        Assert.Equal(SiegeJoinMenuDeferralResult.None, tracker.Consume(siege, encounter, mainParty));

        AttachToMapEvent(mainParty, siege);
        Assert.Equal(SiegeJoinMenuDeferralResult.Open, tracker.Consume(siege, encounter, mainParty));
    }

    [Fact]
    public void TryDefer_ReplacementEncounterForSameSiege_CannotTakeOverDeferral()
    {
        var original = CreateEncounter(siege);
        Assert.True(joinRequests.TryStart(mainParty, siege, "req-1", original));
        Assert.True(tracker.TryDefer(original, mainParty));
        var changedEncounter = CreateEncounter(siege);

        Assert.False(tracker.TryDefer(changedEncounter, mainParty));
        AttachToMapEvent(mainParty, siege);

        Assert.Equal(SiegeJoinMenuDeferralResult.DroppedForChangedEncounter, tracker.Consume(siege, changedEncounter, mainParty));
        Assert.Equal(SiegeJoinMenuDeferralResult.None, tracker.Consume(siege, changedEncounter, mainParty));
    }

    [Fact]
    public void Consume_OtherMapEvent_KeepsDeferral()
    {
        var encounter = CreateEncounter(siege);
        Assert.True(joinRequests.TryStart(mainParty, siege, "req-1", encounter));
        Assert.True(tracker.TryDefer(encounter, mainParty));

        Assert.Equal(SiegeJoinMenuDeferralResult.None,
            tracker.Consume(CreateMapEvent(MapEvent.BattleTypes.Siege), encounter, mainParty));

        AttachToMapEvent(mainParty, siege);
        Assert.Equal(SiegeJoinMenuDeferralResult.Open, tracker.Consume(siege, encounter, mainParty));
    }

    [Fact]
    public void Clear_DropsDeferral()
    {
        var encounter = CreateEncounter(siege);
        Assert.True(joinRequests.TryStart(mainParty, siege, "req-1", encounter));
        Assert.True(tracker.TryDefer(encounter, mainParty));

        tracker.Clear();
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
