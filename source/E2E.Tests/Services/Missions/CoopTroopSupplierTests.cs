using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.MapEvents.TroopSupply.Messages;
using ProtoBuf;
using System.IO;
using System.Linq;
using TaleWorlds.Core;

namespace E2E.Tests.Services.Missions;

/// <summary>
/// Unit tests for <see cref="CoopTroopSupplier"/>'s supply/pointer behaviour (independent of the game): the
/// "not populated yet" gate so deployment waits for the server's reserve; an empty (non-owned) side reporting
/// "done" rather than hanging; per-party pointers advancing as the native logic pulls troops; and resuming
/// from the server's pointer on migration. Origin creation needs the object manager, so it is exercised live.
/// </summary>
public class CoopTroopSupplierTests
{
    [ProtoContract]
    private sealed class LegacyPartyReserve
    {
        [ProtoMember(1)] public string PartyId { get; set; }
        [ProtoMember(2)] public int SuppliedCount { get; set; }
        [ProtoMember(3)] public TroopReserveEntry[] Entries { get; set; }
        [ProtoMember(4)] public bool IsReceiverPlayerParty { get; set; }
        [ProtoMember(5)] public int SideOffset { get; set; }
        [ProtoMember(6)] public int PlayerOwnedRank { get; set; }
    }

    private static TroopReserveEntry[] Entries(int count, int seedBase = 500)
    {
        var entries = new TroopReserveEntry[count];
        for (int i = 0; i < count; i++)
            entries[i] = new TroopReserveEntry(seedBase + i, $"Char_{i}", formationClass: 0);
        return entries;
    }

    private static PartyReserve Party(string id, int count, int supplied = 0, int seedBase = 500,
        bool isReceiverPlayerParty = false, int sideOffset = 0, int playerOwnedRank = -1,
        int playerOwnedPartiesBefore = 0)
        => new PartyReserve(id, supplied, Entries(count, seedBase), isReceiverPlayerParty, sideOffset,
            playerOwnedRank, playerOwnedPartiesBefore);

    private static PartyReserve RankedParty(string id, int seedBase, params int[] supplyOrders)
    {
        var entries = supplyOrders
            .Select((order, index) => new TroopReserveEntry(
                seedBase + index,
                $"Char_{seedBase + index}",
                formationClass: 0,
                supplyOrder: order))
            .ToArray();
        return new PartyReserve(id, suppliedCount: 0, entries);
    }

    private static int CommittedFor(CoopTroopSupplier supplier, string partyId)
        => supplier.GetCommittedSupplyByParty().First(p => p.partyId == partyId).committed;

    [Fact]
    public void BeforePopulated_ReportsTroopsStillComing_AndSuppliesNone()
    {
        var supplier = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());

        Assert.True(supplier.AnyTroopRemainsToBeSupplied); // not populated -> deployment must wait
        Assert.Empty(supplier.SupplyTroops(5));
    }

    [Fact]
    public void EmptyReserve_MarksPopulated_AndReportsDone()
    {
        // A side this client owns nothing on still gets an (empty) reserve, so deployment completes.
        var supplier = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        supplier.SetReserve(Array.Empty<PartyReserve>(), sideTotal: 0, playerOwnedParties: 0, authoritativeBattleSize: 1000);

        Assert.False(supplier.AnyTroopRemainsToBeSupplied);
        Assert.Equal(0, supplier.NumTroopsNotSupplied);
    }

    [Fact]
    public void SetReserve_ThenSupply_AdvancesPerPartyPointer()
    {
        var supplier = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        supplier.SetReserve(new[] { Party("A", 10) }, sideTotal: 10, playerOwnedParties: 0, authoritativeBattleSize: 1000);

        Assert.Equal(10, supplier.NumTroopsNotSupplied);

        supplier.SupplyTroops(4);
        Assert.Equal(6, supplier.NumTroopsNotSupplied);
        Assert.Equal(4, CommittedFor(supplier, "A"));

        supplier.SupplyOneTroop();
        Assert.Equal(5, CommittedFor(supplier, "A"));
    }

    [Fact]
    public void SupplyingPastEnd_StopsAndReportsExhausted()
    {
        var supplier = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        supplier.SetReserve(new[] { Party("A", 3) }, sideTotal: 3, playerOwnedParties: 0, authoritativeBattleSize: 1000);

        supplier.SupplyTroops(99);

        Assert.Equal(0, supplier.NumTroopsNotSupplied);
        Assert.False(supplier.AnyTroopRemainsToBeSupplied);
        Assert.Null(supplier.SupplyOneTroop());
        Assert.Equal(3, CommittedFor(supplier, "A"));
    }

    [Fact]
    public void Supply_SpansMultipleParties_InOrder()
    {
        var supplier = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        supplier.SetReserve(new[] { Party("A", 2, seedBase: 100), Party("B", 3, seedBase: 200) },
            sideTotal: 5, playerOwnedParties: 0, authoritativeBattleSize: 1000);

        Assert.Equal(5, supplier.NumTroopsNotSupplied);

        supplier.SupplyTroops(4); // 2 from A, then 2 from B
        Assert.Equal(2, CommittedFor(supplier, "A"));
        Assert.Equal(2, CommittedFor(supplier, "B"));
    }

    [Fact]
    public void Supply_PrioritizesLocalPartyBeforeOtherOwnedParties()
    {
        var supplier = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        supplier.SetReserve(new[]
        {
            Party("army-member", 3, seedBase: 100),
            Party("player", 2, seedBase: 200, isReceiverPlayerParty: true, playerOwnedRank: 0),
        }, sideTotal: 5, playerOwnedParties: 1, authoritativeBattleSize: 1000);

        supplier.SupplyTroops(1);

        Assert.Equal(0, CommittedFor(supplier, "army-member"));
        Assert.Equal(1, CommittedFor(supplier, "player"));
    }

    [Fact]
    public void RankedReserve_SuppliesTheSideWideOrderAcrossOwnedParties()
    {
        var supplier = new CoopTroopSupplier("M1", BattleSideEnum.Defender, null, new BattleAgentBudget());
        supplier.SetReserve(new[]
        {
            RankedParty("A", 100, 1, 3),
            RankedParty("B", 200, 2, 4),
        }, sideTotal: 4, playerOwnedParties: 0, authoritativeBattleSize: 1000);

        supplier.SupplyTroops(3);

        Assert.Equal(2, CommittedFor(supplier, "A"));
        Assert.Equal(1, CommittedFor(supplier, "B"));
    }

    [Fact]
    public void RankedOwnersShareTheExactSidePrefix()
    {
        var first = new CoopTroopSupplier("M1", BattleSideEnum.Defender, null, new BattleAgentBudget());
        first.SetReserve(new[] { RankedParty("A", 100, 1, 4) },
            sideTotal: 4, playerOwnedParties: 0, authoritativeBattleSize: 1000);
        var second = new CoopTroopSupplier("M1", BattleSideEnum.Defender, null, new BattleAgentBudget());
        second.SetReserve(new[] { RankedParty("B", 200, 2, 3) },
            sideTotal: 4, playerOwnedParties: 0, authoritativeBattleSize: 1000);

        Assert.Equal(1, first.OwnedShareOf(3));
        Assert.Equal(2, second.OwnedShareOf(3));
        Assert.Equal(3, first.OwnedShareOf(3) + second.OwnedShareOf(3));
    }

    [Fact]
    public void StaleResend_DoesNotRewind_FurtherAlongPointer()
    {
        // Migration/race: we've already supplied 5, but a resend carries a STALE pointer (3) because our last
        // progress report hasn't reached the server's ledger yet. Re-applying it must NOT rewind to 3 (which
        // would re-spawn troops 4 and 5, already on the field, with duplicate seeds) — the pointer is monotonic.
        var supplier = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        supplier.SetReserve(new[] { Party("A", 10) }, sideTotal: 10, playerOwnedParties: 0, authoritativeBattleSize: 1000);
        supplier.SupplyTroops(5);
        Assert.Equal(5, CommittedFor(supplier, "A"));

        supplier.SetReserve(new[] { new PartyReserve("A", 3, Entries(10)) },
            sideTotal: 10, playerOwnedParties: 0, authoritativeBattleSize: 1000);

        Assert.Equal(5, CommittedFor(supplier, "A"));
        Assert.Equal(5, supplier.NumTroopsNotSupplied);
    }

    [Fact]
    public void Resend_WithHigherPointer_AdvancesToServer()
    {
        // The normal migration resume: a party the server is further along on (or one we hadn't supplied
        // locally) takes the server's higher pointer.
        var supplier = new CoopTroopSupplier("M1", BattleSideEnum.Defender, null, new BattleAgentBudget());
        supplier.SetReserve(new[] { Party("A", 10) }, sideTotal: 10, playerOwnedParties: 0, authoritativeBattleSize: 1000);
        supplier.SupplyTroops(2);

        supplier.SetReserve(new[] { new PartyReserve("A", 6, Entries(10)) },
            sideTotal: 10, playerOwnedParties: 0, authoritativeBattleSize: 1000);

        Assert.Equal(6, CommittedFor(supplier, "A"));
    }

    [Fact]
    [Trait("Requirement", "BR-033")]
    public void Refeed_WithoutAParty_DropsItsReserve()
    {
        // The reconnect shrink-refresh relies on SetReserve's REPLACE semantics: when a dropped owner
        // returns, the server re-feeds the holder its CURRENT owned set WITHOUT the returned party, and the
        // supplier must stop holding that party's reserve entirely (otherwise two suppliers would field the
        // same troops). Parties that remain keep their monotonic pointer.
        var supplier = new CoopTroopSupplier("M1", BattleSideEnum.Defender, null, new BattleAgentBudget());
        supplier.SetReserve(new[] { Party("returned", 4, seedBase: 100), Party("kept", 3, seedBase: 200) },
            sideTotal: 7, playerOwnedParties: 0, authoritativeBattleSize: 1000);
        supplier.SupplyTroops(1); // pointer advanced on "returned" before the shrink lands

        supplier.SetReserve(new[] { Party("kept", 3, seedBase: 200) },
            sideTotal: 3, playerOwnedParties: 0, authoritativeBattleSize: 1000);

        var held = supplier.GetCommittedSupplyByParty();
        var only = Assert.Single(held);
        Assert.Equal("kept", only.partyId);
        Assert.Equal(3, supplier.TotalTroops);
        Assert.Equal(3, supplier.NumTroopsNotSupplied); // nothing of "returned" remains to be supplied here
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OneRefreshDropsTwoOwners_RequesterLeavingOrFieldingDoesNotReleaseTheOtherOwnersTroops(bool leaves)
    {
        var supplier = new CoopTroopSupplier("battle", BattleSideEnum.Defender, null, new BattleAgentBudget());
        var tracker = new BattleReturnTracker();
        supplier.SetReserve(new[] { Party("first", 1), Party("second", 2, seedBase: 600) }, 3, 0, 1000);
        var refresh = new NetworkBattleTroopReserve("battle", (int)BattleSideEnum.Defender,
            Array.Empty<PartyReserve>(), 3, 2, 2, 1000, flushRequested: true,
            remoteOwners: new Dictionary<string, string> { ["first"] = "requester", ["second"] = "peer" });
        tracker.ApplyReserve(refresh, supplier.SetReserve(refresh.Parties, 3, 2, 1000));

        if (leaves)
            tracker.EndReturn("battle", "requester");
        else
            tracker.ResolveReturningTroop("battle", BattleSideEnum.Defender, "first", 500, fielded: true);
        Assert.True(tracker.HasPendingReturn("battle", BattleSideEnum.Defender));
        tracker.ResolveReturningTroop("battle", BattleSideEnum.Defender, "second", 600, fielded: true);
        Assert.False(tracker.HasPendingReturn("battle", BattleSideEnum.Defender));
    }

    [Fact]
    public void SilentReturn_WaitsThroughJoinAndDeployment()
    {
        var now = DateTime.UnixEpoch;
        var tracker = new BattleReturnTracker(() => now);
        var supplier = new CoopTroopSupplier("battle", BattleSideEnum.Defender, null, new BattleAgentBudget());
        supplier.SetReserve(new[] { Party("offline-member", 1) }, 1, 0, 1000);
        ApplyReturn(tracker, supplier, 1);

        now = now.AddMinutes(3);
        Assert.True(tracker.HasPendingReturn("battle", BattleSideEnum.Defender));
        now = now.AddMinutes(1).AddTicks(-1);
        Assert.True(tracker.HasPendingReturn("battle", BattleSideEnum.Defender));
        now = now.AddTicks(1);
        Assert.False(tracker.HasPendingReturn("battle", BattleSideEnum.Defender));
    }

    [Fact]
    public void ReturningPlayerDisconnects_HostReclaimsThenExhaustsTheReserve()
    {
        var supplier = new CoopTroopSupplier("battle", BattleSideEnum.Defender, null, new BattleAgentBudget());
        var tracker = new BattleReturnTracker();
        var adopted = new[] { Party("offline-member", 1) };
        supplier.SetReserve(adopted, 1, 0, 1000);
        ApplyReturn(tracker, supplier, 1);
        Assert.True(tracker.HasPendingReturn("battle", BattleSideEnum.Defender));

        var grant = new NetworkBattleTroopReserve("battle", (int)BattleSideEnum.Defender, adopted, 1, 0, 3, 1000);
        tracker.ApplyReserve(grant, supplier.SetReserve(adopted, 1, 0, 1000));
        Assert.False(tracker.HasPendingReturn("battle", BattleSideEnum.Defender));
        supplier.SupplyTroops(1);
        ApplyReturn(tracker, supplier, 1);
        Assert.False(tracker.HasPendingReturn("battle", BattleSideEnum.Defender));
    }

    [Fact]
    public void ReturningLeader_FirstFieldedTroopOrLastCasualtyReleasesTheWait()
    {
        var supplier = new CoopTroopSupplier("battle", BattleSideEnum.Defender, null, new BattleAgentBudget());
        var tracker = new BattleReturnTracker();
        var adopted = new[] { Party("offline-member", 2) };
        supplier.SetReserve(adopted, 2, 0, 1000);
        ApplyReturn(tracker, supplier, 2);
        tracker.ResolveReturningTroop("battle", BattleSideEnum.Defender, "other-party", 500, fielded: true);
        Assert.True(tracker.HasPendingReturn("battle", BattleSideEnum.Defender));
        tracker.ResolveReturningTroop("battle", BattleSideEnum.Defender, "offline-member", 500, fielded: true);
        Assert.False(tracker.HasPendingReturn("battle", BattleSideEnum.Defender));

        tracker.EndReturn("battle", "leader");
        supplier.SetReserve(adopted, 2, 0, 1000);
        ApplyReturn(tracker, supplier, 2);
        tracker.ResolveReturningTroop("battle", BattleSideEnum.Defender, "offline-member", 500, fielded: false);
        Assert.True(tracker.HasPendingReturn("battle", BattleSideEnum.Defender));
        tracker.BufferReturningTroop("battle", BattleSideEnum.Defender, "offline-member", 501);
        Assert.True(tracker.HasPendingReturn("battle", BattleSideEnum.Defender));
        tracker.ResolveReturningTroop("battle", BattleSideEnum.Defender, "offline-member", 501, fielded: false);
        Assert.False(tracker.HasPendingReturn("battle", BattleSideEnum.Defender));
    }

    private static void ApplyReturn(BattleReturnTracker tracker, CoopTroopSupplier supplier, int troops)
    {
        var refresh = new NetworkBattleTroopReserve(supplier.MapEventId, (int)supplier.Side,
            Array.Empty<PartyReserve>(), troops, 1, 2, 1000, flushRequested: true,
            remoteOwners: new Dictionary<string, string> { ["offline-member"] = "leader" });
        tracker.ApplyReserve(refresh, supplier.SetReserve(refresh.Parties, troops, 1, 1000));
    }

    [Fact]
    public void SetReserve_WithSuppliedPointer_ResumesMidway()
    {
        // Migration: a new owner is handed the full list at the server's pointer and continues from there.
        var supplier = new CoopTroopSupplier("M1", BattleSideEnum.Defender, null, new BattleAgentBudget());
        supplier.SetReserve(new[] { new PartyReserve("A", 7, Entries(10)) },
            sideTotal: 10, playerOwnedParties: 0, authoritativeBattleSize: 1000);

        Assert.Equal(3, supplier.NumTroopsNotSupplied);
        Assert.Equal(7, CommittedFor(supplier, "A"));

        supplier.SupplyTroops(2);
        Assert.Equal(9, CommittedFor(supplier, "A"));
    }

    [Fact]
    public void SetReserve_IncrementsRevision_ForEachAuthoritativeSnapshot()
    {
        var supplier = new CoopTroopSupplier("M1", BattleSideEnum.Defender, null, new BattleAgentBudget());

        Assert.Equal(0, supplier.ReserveRevision);

        supplier.SetReserve(new[] { Party("A", 2) }, sideTotal: 2, playerOwnedParties: 0, authoritativeBattleSize: 1000);
        supplier.SetReserve(new[] { Party("A", 2) }, sideTotal: 2, playerOwnedParties: 0, authoritativeBattleSize: 1000);

        Assert.Equal(2, supplier.ReserveRevision);
    }

    [Fact]
    public void SupplyOneTroopFromParty_AdvancesOnlyTheSelectedParty()
    {
        var supplier = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        supplier.SetReserve(new[] { Party("A", 3, supplied: 1), Party("B", 4) },
            sideTotal: 7, playerOwnedParties: 0, authoritativeBattleSize: 1000);

        supplier.SupplyOneTroopFromParty("B");
        supplier.SupplyOneTroopFromParty("B");

        Assert.Equal(1, CommittedFor(supplier, "A"));
        Assert.Equal(2, CommittedFor(supplier, "B"));
        Assert.Equal(2, supplier.GetRemainingForParty("A"));
        Assert.Equal(2, supplier.GetRemainingForParty("B"));
    }

    [Fact]
    public void SupplyOneTroopFromParty_MissingParty_DoesNotConsumeAnotherParty()
    {
        var supplier = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        supplier.SetReserve(new[] { Party("A", 3) }, sideTotal: 3, playerOwnedParties: 0, authoritativeBattleSize: 1000);

        Assert.Null(supplier.SupplyOneTroopFromParty("missing"));

        Assert.Equal(0, CommittedFor(supplier, "A"));
        Assert.Equal(3, supplier.GetRemainingForParty("A"));
    }

    // --- side totals and per-owner shares -------------------------------------------------------------
    // The engine splits a fixed battle size in proportion to the totals it is handed, and it asks EVERY
    // client for the whole side's allocation. Sizing from what a client happens to own made a side divided
    // between two players measure smaller than it is: its opponent was capped against that fraction while
    // the divided side kept filling from each owner. Live case that produced it: attacker 955 across two
    // clients (382 here), defender 1400 held by the host -> the split came out 1400:382 instead of 1400:955,
    // capping the defenders at 300 while the attackers fielded 673.

    [Fact]
    public void SideTotal_UsesServerValue_AndSharesAllocationByOwnership()
    {
        var supplier = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        supplier.SetReserve(new[] { Party("P1", 382) }, sideTotal: 955, playerOwnedParties: 0, authoritativeBattleSize: 1000);

        Assert.Equal(955, supplier.SideTotalTroops);
        Assert.Equal(160, supplier.OwnedShareOf(400)); // 400 * 382/955 = 160.0
    }

    [Fact]
    public void OwnersShares_SumToTheAllocation_WithoutOverSpawning()
    {
        var mine = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        mine.SetReserve(new[] { Party("P1", 382) }, sideTotal: 955, playerOwnedParties: 0, authoritativeBattleSize: 1000);

        var theirs = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        theirs.SetReserve(new[] { Party("P2", 573, seedBase: 9000, sideOffset: 382) },
            sideTotal: 955, playerOwnedParties: 0, authoritativeBattleSize: 1000);

        const int allocation = 400;
        var combined = mine.OwnedShareOf(allocation) + theirs.OwnedShareOf(allocation);

        // EXACTLY the allocation. The offsets partition the side, so cumulative flooring apportions it
        // with nothing lost and nothing duplicated - no owner needs to know what the other holds.
        Assert.Equal(allocation, combined);
    }

    [Fact]
    public void ThreePlayers_ReceiveTroopsProportionalToEligibleCounts()
    {
        const int total = 1000;
        const int allocation = 600;
        const int playerParties = 3;

        var largest = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        largest.SetReserve(new[] { Party("L", 600, isReceiverPlayerParty: true, playerOwnedRank: 0) },
            sideTotal: total, playerOwnedParties: playerParties, authoritativeBattleSize: 1000);
        var middle = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        middle.SetReserve(new[] { Party("M", 300, seedBase: 4000, isReceiverPlayerParty: true,
            sideOffset: 600, playerOwnedRank: 1, playerOwnedPartiesBefore: 1) }, sideTotal: total,
            playerOwnedParties: playerParties, authoritativeBattleSize: 1000);
        var smallest = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        smallest.SetReserve(new[] { Party("S", 100, seedBase: 8000, isReceiverPlayerParty: true,
            sideOffset: 900, playerOwnedRank: 2, playerOwnedPartiesBefore: 2) }, sideTotal: total,
            playerOwnedParties: playerParties, authoritativeBattleSize: 1000);

        var shares = new[]
        {
            largest.OwnedShareOf(allocation),
            middle.OwnedShareOf(allocation),
            smallest.OwnedShareOf(allocation),
        };

        Assert.Equal(new[] { 359, 180, 61 }, shares);
        Assert.Equal(allocation, shares.Sum());
        Assert.InRange(shares[0], 359, 361);
        Assert.InRange(shares[1], 179, 181);
        Assert.InRange(shares[2], 59, 61);
    }

    [Fact]
    public void PlayerReservations_NeverAllocateMoreThanAnOwnersReserve()
    {
        const int total = 128;
        const int playerParties = 3;

        var first = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        first.SetReserve(new[] { Party("P1", 30, isReceiverPlayerParty: true, playerOwnedRank: 0,
            playerOwnedPartiesBefore: 0) }, total, playerParties, authoritativeBattleSize: 1000);
        var middle = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        middle.SetReserve(new[] { Party("P2", 63, isReceiverPlayerParty: true, sideOffset: 30,
            playerOwnedRank: 1, playerOwnedPartiesBefore: 1) }, total, playerParties,
            authoritativeBattleSize: 1000);
        var last = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        last.SetReserve(new[] { Party("P3", 35, isReceiverPlayerParty: true, sideOffset: 93,
            playerOwnedRank: 2, playerOwnedPartiesBefore: 2) }, total, playerParties,
            authoritativeBattleSize: 1000);

        var shares = new[]
        {
            first.OwnedShareOf(total),
            middle.OwnedShareOf(total),
            last.OwnedShareOf(total),
        };

        Assert.Equal(new[] { 30, 63, 35 }, shares);
        Assert.Equal(total, shares.Sum());
        Assert.True(shares[0] <= first.TotalTroops);
        Assert.True(shares[1] <= middle.TotalTroops);
        Assert.True(shares[2] <= last.TotalTroops);
    }

    [Fact]
    public void ExactApportionment_HoldsForAwkwardSplits()
    {
        // Deliberately indivisible: three owners, a total and an allocation that share no clean factor.
        const int total = 1000;
        const int allocation = 7;

        var a = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        a.SetReserve(new[] { Party("A", 333, sideOffset: 0) }, sideTotal: total, playerOwnedParties: 0, authoritativeBattleSize: 1000);
        var b = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        b.SetReserve(new[] { Party("B", 333, seedBase: 4000, sideOffset: 333) },
            sideTotal: total, playerOwnedParties: 0, authoritativeBattleSize: 1000);
        var c = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        c.SetReserve(new[] { Party("C", 334, seedBase: 8000, sideOffset: 666) },
            sideTotal: total, playerOwnedParties: 0, authoritativeBattleSize: 1000);

        Assert.Equal(allocation,
            a.OwnedShareOf(allocation) + b.OwnedShareOf(allocation) + c.OwnedShareOf(allocation));
    }

    // --- exact apportionment with a guaranteed troop per player ---------------------------------------
    // Reserving one troop per player-owned party BEFORE the proportional split is what lets both invariants
    // hold at once. The older top-up added its troop AFTER, so each owner that floored to zero raised itself
    // to one with no idea the others were doing the same, and the side fielded more men than the engine
    // asked for. The reviewer's case: an owner holding 1 troop of a 1000-strong side floors to zero for an
    // allocation of 100 and tops up, while the other owners already supply all 100.

    [Fact]
    public void GuaranteedTroopPerPlayer_KeepsTheAllocationExact_OnLopsidedOwnership()
    {
        const int total = 1000;
        const int allocation = 100;
        const int playerParties = 2;

        // One troop of 1000 - the share that used to round to zero and then top itself up.
        var tiny = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        tiny.SetReserve(new[] { Party("TINY", 1, isReceiverPlayerParty: true, sideOffset: 0, playerOwnedRank: 0) },
            sideTotal: total, playerOwnedParties: playerParties, authoritativeBattleSize: 1000);

        var big = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        big.SetReserve(new[] { Party("BIG", 999, seedBase: 4000, isReceiverPlayerParty: true, sideOffset: 1,
            playerOwnedRank: 1, playerOwnedPartiesBefore: 1) }, sideTotal: total, playerOwnedParties: playerParties, authoritativeBattleSize: 1000);

        Assert.Equal(allocation, tiny.OwnedShareOf(allocation) + big.OwnedShareOf(allocation));
        Assert.True(tiny.OwnedShareOf(allocation) >= 1, "the small owner still fields its player");
    }

    [Fact]
    public void FullSideAllocation_DoesNotRequestMoreTroopsThanTheReceiverOwns()
    {
        var first = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        first.SetReserve(new[] { Party("P1", 102, isReceiverPlayerParty: true, playerOwnedRank: 0) },
            sideTotal: 133, playerOwnedParties: 2, authoritativeBattleSize: 1000);
        var tail = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        tail.SetReserve(new[] { Party("P2", 31, seedBase: 3000, isReceiverPlayerParty: true,
            sideOffset: 102, playerOwnedRank: 1, playerOwnedPartiesBefore: 1) },
            sideTotal: 133, playerOwnedParties: 2, authoritativeBattleSize: 1000);

        Assert.Equal(102, first.OwnedShareOf(133));
        Assert.Equal(31, tail.OwnedShareOf(133));
        Assert.Equal(133, first.OwnedShareOf(133) + tail.OwnedShareOf(133));
    }

    [Theory]
    [InlineData(22, 19)]
    [InlineData(19, 22)]
    public void FullSideAllocation_WithReportedLateJoinReserves_IsExactInEitherOrder(
        int firstTroops,
        int joiningTroops)
    {
        int total = firstTroops + joiningTroops;

        var first = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        first.SetReserve(new[] { Party("FIRST", firstTroops, isReceiverPlayerParty: true,
            playerOwnedRank: 0) }, sideTotal: total, playerOwnedParties: 2,
            authoritativeBattleSize: 1000);

        var joining = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        joining.SetReserve(new[] { Party("JOINING", joiningTroops, seedBase: 4000,
            isReceiverPlayerParty: true, sideOffset: firstTroops, playerOwnedRank: 1,
            playerOwnedPartiesBefore: 1) }, sideTotal: total, playerOwnedParties: 2,
            authoritativeBattleSize: 1000);

        int firstShare = first.OwnedShareOf(total);
        int joiningShare = joining.OwnedShareOf(total);

        Assert.Equal(firstTroops, firstShare);
        Assert.Equal(joiningTroops, joiningShare);
        Assert.Equal(total, firstShare + joiningShare);
    }

    [Fact]
    public void LegacyReservePayload_UsesTheLegacyIntervalCalculation()
    {
        var legacy = new LegacyPartyReserve
        {
            PartyId = "P2",
            Entries = Entries(31, 3000),
            IsReceiverPlayerParty = true,
            SideOffset = 102,
            PlayerOwnedRank = 1,
        };
        using var stream = new MemoryStream();
        Serializer.Serialize(stream, legacy);
        stream.Position = 0;
        var reserve = Serializer.Deserialize<PartyReserve>(stream);

        Assert.False(reserve.HasPlayerOwnedPartiesBefore);

        var supplier = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        supplier.SetReserve(new[] { reserve }, sideTotal: 133, playerOwnedParties: 2,
            authoritativeBattleSize: 1000);

        Assert.Equal(32, supplier.OwnedShareOf(133));
    }

    [Fact]
    public void GuaranteedTroopPerPlayer_ExactAcrossThreeOwners_IncludingAnAiOwner()
    {
        const int total = 1000;
        const int playerParties = 2;

        var p1 = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        p1.SetReserve(new[] { Party("P1", 1, isReceiverPlayerParty: true, sideOffset: 0, playerOwnedRank: 0) },
            sideTotal: total, playerOwnedParties: playerParties, authoritativeBattleSize: 1000);
        var p2 = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        p2.SetReserve(new[] { Party("P2", 2, seedBase: 3000, isReceiverPlayerParty: true, sideOffset: 1,
            playerOwnedRank: 1, playerOwnedPartiesBefore: 1) }, sideTotal: total, playerOwnedParties: playerParties, authoritativeBattleSize: 1000);
        var ai = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        ai.SetReserve(new[] { Party("AI", 997, seedBase: 7000, sideOffset: 3,
            playerOwnedPartiesBefore: 2) },
            sideTotal: total, playerOwnedParties: playerParties, authoritativeBattleSize: 1000);

        foreach (var allocation in new[] { 2, 3, 7, 50, 100, 337, 999 })
        {
            var shares = new[]
            {
                p1.OwnedShareOf(allocation),
                p2.OwnedShareOf(allocation),
                ai.OwnedShareOf(allocation),
            };
            Assert.Equal(allocation, shares.Sum());
            Assert.True(shares[0] <= p1.TotalTroops);
            Assert.True(shares[1] <= p2.TotalTroops);
            Assert.True(shares[2] <= ai.TotalTroops);
        }
    }

    [Fact]
    public void WaveTooSmallForEveryPlayer_GivesItToTheLowestRanks_AndStaysExact()
    {
        const int total = 1000;
        const int playerParties = 3;

        var r0 = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        r0.SetReserve(new[] { Party("R0", 10, isReceiverPlayerParty: true, sideOffset: 0, playerOwnedRank: 0) },
            sideTotal: total, playerOwnedParties: playerParties, authoritativeBattleSize: 1000);
        var r1 = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        r1.SetReserve(new[] { Party("R1", 10, seedBase: 3000, isReceiverPlayerParty: true, sideOffset: 10,
            playerOwnedRank: 1, playerOwnedPartiesBefore: 1) }, sideTotal: total, playerOwnedParties: playerParties, authoritativeBattleSize: 1000);
        var r2 = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        r2.SetReserve(new[] { Party("R2", 10, seedBase: 6000, isReceiverPlayerParty: true, sideOffset: 20,
            playerOwnedRank: 2, playerOwnedPartiesBefore: 2) }, sideTotal: total, playerOwnedParties: playerParties, authoritativeBattleSize: 1000);

        // Two troops, three players: ranks 0 and 1 get them, rank 2 waits for the next wave. Every client
        // reaches the same answer because the ranks come from the server.
        Assert.Equal(1, r0.OwnedShareOf(2));
        Assert.Equal(1, r1.OwnedShareOf(2));
        Assert.Equal(0, r2.OwnedShareOf(2));
        Assert.Equal(2, r0.OwnedShareOf(2) + r1.OwnedShareOf(2) + r2.OwnedShareOf(2));
    }

    [Fact]
    public void SoleOwnerOfASide_StillGetsTheWholeAllocation()
    {
        var host = new CoopTroopSupplier("M1", BattleSideEnum.Defender, null, new BattleAgentBudget());
        host.SetReserve(new[] { Party("AI", 1400) }, sideTotal: 1400, playerOwnedParties: 0, authoritativeBattleSize: 1000);

        Assert.Equal(600, host.OwnedShareOf(600));
    }

    [Fact]
    public void SmallAllocation_StillFieldsTheReceiversOwnParty()
    {
        // A zero share on the side holding the local player's party reads as "origin missing" to the spawn
        // handler, which aborts the battle - the failure this must not reintroduce.
        var supplier = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        supplier.SetReserve(new[] { Party("P1", 10, isReceiverPlayerParty: true, playerOwnedRank: 0) },
            sideTotal: 1000, playerOwnedParties: 1, authoritativeBattleSize: 1000);

        Assert.Equal(1, supplier.OwnedShareOf(1));
        Assert.True(supplier.OwnedShareOf(5) >= 1);
    }

    [Fact]
    public void SmallAllocation_DoesNotFieldOneTroopPerOwner()
    {
        // The counterpart to the test above, and the reason the floor is no longer applied to everyone:
        // an owner without the receiver's party takes its apportioned share even when that is nothing.
        // Topping every owner up to one turned a one-troop wave into one troop PER OWNER.
        var supplier = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        supplier.SetReserve(new[] { Party("AI", 10, sideOffset: 500) },
            sideTotal: 1000, playerOwnedParties: 0, authoritativeBattleSize: 1000);

        Assert.Equal(0, supplier.OwnedShareOf(1));
    }

    [Fact]
    public void NextSnapshot_CanClearThePlayerPartyCount()
    {
        var supplier = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        supplier.SetReserve(new[] { Party("P1", 10, isReceiverPlayerParty: true, playerOwnedRank: 0) },
            sideTotal: 100, playerOwnedParties: 1, authoritativeBattleSize: 1000);

        supplier.SetReserve(new[] { Party("AI", 100) }, sideTotal: 100, playerOwnedParties: 0, authoritativeBattleSize: 1000);

        Assert.Equal(0, supplier.CaptureAllocationSnapshot().PlayerOwnedPartyCount);
    }

    [Fact]
    public void EmptySnapshot_ClearsAuthoritativeTotals()
    {
        var supplier = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        supplier.SetReserve(new[] { Party("P1", 10, isReceiverPlayerParty: true, playerOwnedRank: 0) },
            sideTotal: 10, playerOwnedParties: 1, authoritativeBattleSize: 1000);

        supplier.SetReserve(Array.Empty<PartyReserve>(), sideTotal: 0, playerOwnedParties: 0, authoritativeBattleSize: 1000);

        Assert.Equal(0, supplier.SideTotalTroops);
        Assert.Equal(0, supplier.CaptureAllocationSnapshot().PlayerOwnedPartyCount);
        Assert.Equal(0, supplier.OwnedShareOf(10));
    }

    [Fact]
    public void AllocationSnapshot_RemainsInternallyStable_AfterTheNextGenerationArrives()
    {
        var supplier = new CoopTroopSupplier("M1", BattleSideEnum.Attacker, null, new BattleAgentBudget());
        supplier.SetReserve(new[]
        {
            Party("P1", 40, supplied: 3, isReceiverPlayerParty: true, sideOffset: 0, playerOwnedRank: 0),
        }, sideTotal: 100, playerOwnedParties: 2, snapshotRevision: 2, authoritativeBattleSize: 600);
        var generationTwo = supplier.CaptureAllocationSnapshot();

        supplier.SetReserve(new[]
        {
            Party("P1", 50, supplied: 7, isReceiverPlayerParty: true, sideOffset: 150, playerOwnedRank: 1,
                playerOwnedPartiesBefore: 1),
        }, sideTotal: 200, playerOwnedParties: 2, snapshotRevision: 3, authoritativeBattleSize: 1000);
        var generationThree = supplier.CaptureAllocationSnapshot();

        Assert.Equal(2, generationTwo.Revision);
        Assert.Equal(600, generationTwo.BattleSize);
        Assert.Equal(100, generationTwo.SideTotalTroops);
        Assert.Equal(40, generationTwo.TotalTroops);
        Assert.Equal(3, generationTwo.SuppliedTroops);
        Assert.Equal(20, generationTwo.OwnedShareOf(50));

        Assert.Equal(3, generationThree.Revision);
        Assert.Equal(1000, generationThree.BattleSize);
        Assert.Equal(200, generationThree.SideTotalTroops);
        Assert.Equal(50, generationThree.TotalTroops);
        Assert.Equal(7, generationThree.SuppliedTroops);
        Assert.Equal(13, generationThree.OwnedShareOf(50));
    }

    // A mission that spawns its first wave once (a hideout ambush, the siege keep) waits for both reserves, and the host
    // also for the expanded defender reserve a promoted host receives after its assignment.
    [Fact]
    public void ReservesReady_WaitsForThePromotedHostsExpandedDefenderReserve()
    {
        var attacker = new CoopTroopSupplier("raid", BattleSideEnum.Attacker, null, null);
        var defender = new CoopTroopSupplier("raid", BattleSideEnum.Defender, null, null);
        attacker.SetReserve(System.Array.Empty<PartyReserve>(), 1, 1, 1000);
        Assert.False(CoopTroopSupplier.ReservesReady(true, attacker, defender));
        defender.SetReserve(System.Array.Empty<PartyReserve>(), 25, 0, 1000);
        Assert.True(CoopTroopSupplier.ReservesReady(false, attacker, defender));
        Assert.False(CoopTroopSupplier.ReservesReady(true, attacker, defender));
        defender.SetReserve(new[] { new PartyReserve("defenders", 0,
            Enumerable.Range(1, 25).Select(seed => new TroopReserveEntry(seed, "guard", 0)).ToArray()) }, 25, 0, 1000);
        Assert.True(CoopTroopSupplier.ReservesReady(true, attacker, defender));
    }
}
