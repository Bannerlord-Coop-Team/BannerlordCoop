using Common.Logging;
using GameInterface.Services.MapEvents.TroopSupply.Messages;
using GameInterface.Services.ObjectManager;
using Serilog;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.MapEvents.TroopSupply;

/// <summary>
/// A coop battle's troop supplier for one side: instead of pulling from the local <c>MapEventSide</c> pool
/// (as the native <c>PartyGroupTroopSupplier</c> does), it serves troops the SERVER committed — fed in over
/// the network as <see cref="PartyReserve"/>s. The native deployment/reinforcement/formation logic drives it
/// exactly as it drives the native supplier, so we only change where troops come from. Because the server
/// owns the descriptor seeds, every client agrees on troop identity, and on disconnect/migration a fresh
/// owner resumes from the server's supplied pointer.
/// <para>
/// State is per party (the side aggregates one or more), so the supplied pointer maps cleanly to the server's
/// per-party ledger and to migration. Substituted into the mission by <c>BattleTroopSupplierInjectionPatch</c>
/// and fed via <c>CoopTroopSupplierRegistry</c>. Early grants wait for registration. All grants apply
/// on the game thread with the native spawn queue.
/// </para>
/// </summary>
public class CoopTroopSupplier : IMissionTroopSupplier
{
    private static readonly ILogger Logger = LogManager.GetLogger<CoopTroopSupplier>();

    public readonly struct AllocationSnapshot
    {
        private readonly int[] partyOffsets;
        private readonly int[] partyCounts;
        private readonly bool ownsReceiverPlayerParty;
        private readonly int receiverPlayerRank;
        private readonly bool hasPlayerOwnedPartiesBefore;
        private readonly int[] supplyOrders;

        public bool IsPopulated { get; }
        public int PlayerOwnedPartyCount { get; }
        public long Revision { get; }
        public int BattleSize { get; }
        public int SideTotalTroops { get; }
        public int TotalTroops { get; }
        public int SuppliedTroops { get; }

        internal AllocationSnapshot(bool isPopulated, long revision, int battleSize, int sideTotalTroops, int totalTroops,
            int suppliedTroops,
            int playerOwnedPartyCount, bool ownsReceiverPlayerParty, int receiverPlayerRank,
            bool hasPlayerOwnedPartiesBefore,
            int[] partyOffsets, int[] partyCounts, int[] supplyOrders)
        {
            IsPopulated = isPopulated;
            Revision = revision;
            BattleSize = battleSize;
            SideTotalTroops = sideTotalTroops;
            TotalTroops = totalTroops;
            SuppliedTroops = suppliedTroops;
            PlayerOwnedPartyCount = playerOwnedPartyCount;
            this.ownsReceiverPlayerParty = ownsReceiverPlayerParty;
            this.receiverPlayerRank = receiverPlayerRank;
            this.hasPlayerOwnedPartiesBefore = hasPlayerOwnedPartiesBefore;
            this.partyOffsets = partyOffsets;
            this.partyCounts = partyCounts;
            this.supplyOrders = supplyOrders;
        }

        public int OwnedShareOf(int sideAllocation)
        {
            if (sideAllocation <= 0 || TotalTroops <= 0) return 0;

            int total = SideTotalTroops;
            if (total <= 0) return 0;
            sideAllocation = Math.Min(sideAllocation, total);
            if (supplyOrders != null)
            {
                int rankedShare = 0;
                foreach (int supplyOrder in supplyOrders)
                    if (supplyOrder > 0 && supplyOrder <= sideAllocation)
                        rankedShare++;
                return rankedShare;
            }
            if (TotalTroops >= total) return sideAllocation;

            if (PlayerOwnedPartyCount > 0)
            {
                if (sideAllocation < PlayerOwnedPartyCount)
                    return receiverPlayerRank >= 0 && receiverPlayerRank < sideAllocation ? 1 : 0;

                int apportionmentTotal = hasPlayerOwnedPartiesBefore
                    ? Math.Max(0, total - PlayerOwnedPartyCount)
                    : total;
                int share = ApportionByInterval(sideAllocation - PlayerOwnedPartyCount, apportionmentTotal);
                if (ownsReceiverPlayerParty) share += 1;
                return hasPlayerOwnedPartiesBefore
                    ? Math.Min(share, Math.Min(sideAllocation, TotalTroops))
                    : Math.Min(share, sideAllocation);
            }

            return Math.Min(ApportionByInterval(sideAllocation, total), sideAllocation);
        }

        private int ApportionByInterval(int allocation, int total)
        {
            if (allocation <= 0 || partyOffsets == null || partyCounts == null) return 0;

            int share = 0;
            for (int i = 0; i < partyCounts.Length; i++)
            {
                int count = partyCounts[i];
                if (count <= 0) continue;

                int start = ScaleToAllocation(partyOffsets[i], total, allocation);
                int end = ScaleToAllocation(partyOffsets[i] + count, total, allocation);
                share += end - start;
            }
            return share;
        }

        private static int ScaleToAllocation(int position, int total, int allocation)
            => (int)((long)position * allocation / total);
    }

    private sealed class PartyState
    {
        public string PartyId;
        public TroopReserveEntry[] Entries = Array.Empty<TroopReserveEntry>();
        // The next entry to hand out. Entries before it can still be queued, so ledger reports use GetCommittedSupply.
        public int Supplied;
        // The highest pointer the server confirmed. Recovered troops can sit before it, so reports never go below it.
        public int ServerSupplied;
        // Troops claimed for recovery but not yet fielded, in ledger order.
        public LinkedList<CoopAgentOrigin> PendingRecovery;
        /// <summary>Where this party starts within its side; see <see cref="PartyReserve.SideOffset"/>.</summary>
        public int SideOffset;
        /// <summary>Its position among the side's player-owned parties, or -1; see <see cref="PartyReserve.PlayerOwnedRank"/>.</summary>
        public int PlayerOwnedRank;
        /// <summary>Player-owned parties before this party in the complete side order.</summary>
        public int PlayerOwnedPartiesBefore;
        /// <summary>Whether the sender supplied the guaranteed-slot offset metadata.</summary>
        public bool HasPlayerOwnedPartiesBefore;
    }

    /// <summary>Troops handed back in one refresh. More than one player can reclaim parties in it.</summary>
    private sealed class ReturningReserve
    {
        public DateTime Deadline;
        public bool OwnReturn;
        public bool CompletionReported;
        public readonly HashSet<(string PartyId, int Seed)> Waiting = new();
        public readonly HashSet<(string PartyId, int Seed)> Buffered = new();
        public bool HasFielded;
        public bool IsWaiting => Buffered.Count != 0 || (!HasFielded && Waiting.Count != 0);
    }

    // A failed load may send no leave. Allow the server's two-minute join window plus deployment.
    internal static DateTime ReturnDeadlineUtc() => DateTime.UtcNow.AddMinutes(2)
        .AddSeconds(Math.Max(0f, BattleDeploymentConfig.DeploymentTimeLimitSeconds));

    private readonly object gate = new object();
    private readonly List<PartyState> parties = new List<PartyState>();
    private readonly Dictionary<string, ReturningReserve> returns = new();
    // seed -> partyId, rebuilt alongside `parties` in SetReserve, so GetParty/FindPartyId is O(1) instead of
    // scanning every party's entries per agent. Entry seeds are server-unique, so one seed maps to one party.
    private readonly Dictionary<int, string> seedToPartyId = new Dictionary<int, string>();
    // A native origin still counts toward the wave's active troops after its party changes owners.
    private readonly HashSet<int> nativeSeeds = new HashSet<int>();
    private string playerPartyId;
    private bool populated;
    private int sideTotalTroops;
    private int playerOwnedPartyCount;
    private long allocationRevision;
    private int battleSize;
    private int reserveRevision;
    private bool usesSupplyOrder;
    private int numWounded, numKilled, numRouted;
    // Injected at construction (a stable per-session singleton) so the per-agent supply path resolves troop/party
    // objects without hitting the service locator each call. Null only in tests that don't exercise that path.
    private readonly IObjectManager objectManager;
    // BR-110: the engine agent budget clamps wave/initial allocation to the mission's render capacity.
    private readonly IBattleAgentBudget agentBudget;
    public string MapEventId { get; }
    public BattleSideEnum Side { get; }

    /// <summary>
    /// Set by CoopBattleMissionSpawnHandler before Init reserves troops.
    /// Null in missions without that handler, such as hideouts and naval battles.
    /// </summary>
    internal NativeTroopReservations NativeReservations { private get; set; }

    public CoopTroopSupplier(string mapEventId, BattleSideEnum side, IObjectManager objectManager,
        IBattleAgentBudget agentBudget)
    {
        MapEventId = mapEventId;
        Side = side;
        this.objectManager = objectManager;
        this.agentBudget = agentBudget;
    }

    /// <summary>
    /// Replace this side's reserve with the server's authoritative set (each party with its
    /// current supplied pointer — 0 at battle start, the server's pointer on migration). Marks us populated,
    /// so a side this client owns nothing on (empty set) reports "done" instead of blocking deployment.
    /// A party's pointer never rewinds: if we have already supplied further than a (possibly stale) resend
    /// carries, we keep our local pointer — see the monotonic resume below.
    /// <para>
    /// Returns the committed supply for each dropped party. Capturing it under the same lock as the
    /// replacement keeps the flush in sync with the last troop committed before the party changed hands.
    /// </para>
    /// </summary>
    public IReadOnlyList<(string PartyId, int Committed)> SetReserve(IReadOnlyList<PartyReserve> reserve,
        int sideTotal, int playerOwnedParties, int authoritativeBattleSize, long snapshotRevision = 0,
        string returnerControllerId = null)
    {
        var dropped = new List<(string PartyId, int Committed)>();
        lock (gate)
        {
            sideTotalTroops = Math.Max(0, sideTotal);
            playerOwnedPartyCount = Math.Max(0, playerOwnedParties);
            allocationRevision = snapshotRevision;
            battleSize = Math.Max(0, authoritativeBattleSize);

            // Capture the current per-party pointers before rebuilding. A resend can carry a STALE pointer: the
            // server's ledger lags our local supply by up to one report interval, and on migration it re-sends
            // our OWN party at that lagging value. Resuming from the server value alone would rewind a party we
            // have already supplied further and re-spawn troops already on the field (with duplicate seeds). So
            // resume from max(local, server), mirroring the server ledger's own monotonic ReportSupplied.
            var priorParties = new Dictionary<string, PartyState>(parties.Count);
            foreach (var existing in parties)
                priorParties[existing.PartyId] = existing;

            parties.Clear();
            seedToPartyId.Clear();
            playerPartyId = null;
            if (reserve != null)
            {
                foreach (var party in reserve)
                {
                    var entries = party.Entries ?? Array.Empty<TroopReserveEntry>();
                    int supplied = Math.Min(Math.Max(0, party.SuppliedCount), entries.Length);
                    if (priorParties.TryGetValue(party.PartyId, out var local) && local.Supplied > supplied)
                        supplied = Math.Min(local.Supplied, entries.Length);
                    priorParties.Remove(party.PartyId); // kept — not part of the dropped set
                    var state = new PartyState
                    {
                        PartyId = party.PartyId,
                        Entries = entries,
                        Supplied = supplied,
                        ServerSupplied = Math.Min(supplied, Math.Max(party.SuppliedCount, local?.ServerSupplied ?? 0)),
                        PendingRecovery = local?.PendingRecovery,
                        SideOffset = party.SideOffset,
                        PlayerOwnedRank = party.PlayerOwnedRank,
                        PlayerOwnedPartiesBefore = party.PlayerOwnedPartiesBefore,
                        HasPlayerOwnedPartiesBefore = party.HasPlayerOwnedPartiesBefore,
                    };
                    // Allocate this client's own party first. Otherwise an army's AI parties can fill the
                    // render cap before the local hero is reserved, leaving deployment without a player agent.
                    if (party.IsReceiverPlayerParty)
                        parties.Insert(0, state);
                    else
                        parties.Add(state);
                    if (party.IsReceiverPlayerParty)
                        playerPartyId = party.PartyId;
                    foreach (var entry in entries)
                        seedToPartyId[entry.Seed] = party.PartyId;
                }
            }
            usesSupplyOrder = false;
            bool foundEntry = false;
            bool allEntriesRanked = true;
            foreach (var party in parties)
            {
                foreach (var entry in party.Entries)
                {
                    foundEntry = true;
                    if (entry.SupplyOrder <= 0)
                        allEntriesRanked = false;
                }
            }
            usesSupplyOrder = foundEntry && allEntriesRanked;
            populated = true;
            reserveRevision++;

            // A second disconnect while loading can hand the party back before we get a mission departure.
            foreach (var pending in returns.Values)
            {
                if (pending.OwnReturn) continue;
                pending.Waiting.RemoveWhere(troop => seedToPartyId.ContainsKey(troop.Seed));
                pending.Buffered.RemoveWhere(troop => seedToPartyId.ContainsKey(troop.Seed));
            }

            // The returner resumes at its first unspawned troop. Read that position before pruning the queue.
            ReturningReserve returning = null;
            foreach (var prior in priorParties.Values)
            {
                int committed = GetCommittedSupply(prior);
                dropped.Add((prior.PartyId, committed));
                if (returnerControllerId == null || committed == prior.Entries.Length) continue;
                returning ??= new ReturningReserve();
                for (int i = committed; i < prior.Entries.Length; i++)
                    returning.Waiting.Add((prior.PartyId, prior.Entries[i].Seed));
            }
            if (returning != null)
            {
                returns.TryGetValue(returnerControllerId, out var announced);
                returning.Deadline = announced?.Deadline ?? ReturnDeadlineUtc();
                returning.CompletionReported = announced == null;
                returns[returnerControllerId] = returning;
            }
            if (priorParties.Count > 0 && NativeReservations != null)
                nativeSeeds.ExceptWith(NativeReservations.RemoveDroppedParties(priorParties.ContainsKey));
        }

        Logger.Information("[TroopSupply] Supplier {MapEvent} side {Side}: SetReserve {Parties} parties / {Entries} troops ({Dropped} parties dropped), receiver party {PlayerParty}",
            MapEventId, Side, parties.Count, NumTroopsNotSupplied, dropped.Count, PlayerPartyId);
        return dropped;
    }

    internal void ApplyReturn(NetworkBattleReturn message, bool ownReturn)
    {
        lock (gate)
        {
            var controllerId = message.ControllerId;
            if (message.DeadlineUtcTicks == 0)
            {
                returns.Remove(controllerId);
                return;
            }

            if (message.Parties == null || message.Parties.Length == 0)
            {
                // A puppet can still be waiting on this client's render cap after the host fields it.
                if (returns.TryGetValue(controllerId, out var completed))
                {
                    completed.HasFielded = true;
                    completed.CompletionReported = true;
                }
                return;
            }

            var pending = new ReturningReserve
            {
                Deadline = new DateTime(message.DeadlineUtcTicks, DateTimeKind.Utc),
                OwnReturn = ownReturn,
            };
            foreach (var party in message.Parties)
                foreach (var seed in party.Seeds ?? Array.Empty<int>())
                    pending.Waiting.Add((party.PartyId, seed));
            returns[controllerId] = pending;
        }
    }

    internal IReadOnlyList<NetworkBattleReturn> TakeCompletedReturns()
    {
        List<NetworkBattleReturn> completed = null;
        lock (gate)
        {
            foreach (var pair in returns)
            {
                var pending = pair.Value;
                if (pending.CompletionReported || pending.IsWaiting) continue;
                pending.CompletionReported = true;
                completed ??= new();
                completed.Add(new NetworkBattleReturn(MapEventId, pair.Key, Side, pending.Deadline.Ticks));
            }
        }
        return completed == null ? Array.Empty<NetworkBattleReturn>() : completed;
    }

    internal bool HasPendingReturn(DateTime now)
    {
        lock (gate)
        {
            foreach (var pending in returns.Values)
                if (now < pending.Deadline && pending.IsWaiting) return true;
            return false;
        }
    }

    internal void ObserveReturningTroop(string partyId, int seed, bool fielded, bool buffered = false)
    {
        // The requester may have triggered another player's handoff too. Match the troop, whoever fields it.
        var troop = (partyId, seed);
        lock (gate)
        {
            foreach (var pending in returns.Values)
            {
                // Keep the unreceived seeds after the first spawn. Later batches can still hit the render cap.
                if (buffered)
                {
                    if (pending.Waiting.Remove(troop)) pending.Buffered.Add(troop);
                }
                else if (pending.Waiting.Remove(troop) || pending.Buffered.Remove(troop))
                    pending.HasFielded |= fielded;
            }
        }
    }

    internal void EndReturn(string controllerId)
    {
        lock (gate) returns.Remove(controllerId);
    }

    private int GetCommittedSupply(PartyState party)
        => CalculateCommittedSupply(party.Entries, party.Supplied, party.ServerSupplied,
            party.PendingRecovery?.First?.Value?.UniqueSeed, NativeReservations?.FirstReserved(party.PartyId)?.UniqueSeed);

    // The server ledger never rewinds. Even periodic reports must stop at the first queued seed.
    internal static int CalculateCommittedSupply(TroopReserveEntry[] entries, int supplied, int serverSupplied,
        int? recoverySeed, int? nativeSeed)
    {
        return Math.Max(serverSupplied, Math.Min(QueuedIndex(recoverySeed), QueuedIndex(nativeSeed)));

        int QueuedIndex(int? seed)
        {
            if (seed == null) return supplied;
            for (int i = supplied - 1; i >= 0; i--)
                if (entries[i].Seed == seed.Value)
                    return i;
            return supplied;
        }
    }

    /// <summary>[Game thread] Each party's progress for the server ledger, excluding queued origins.</summary>
    public IReadOnlyList<(string partyId, int committed)> GetCommittedSupplyByParty()
    {
        lock (gate)
        {
            var result = new List<(string, int)>(parties.Count);
            foreach (var party in parties)
                result.Add((party.PartyId, GetCommittedSupply(party)));
            return result;
        }
    }

    public int NumRemovedTroops { get { lock (gate) { return numWounded + numKilled + numRouted; } } }

    /// <summary>Whether the server's reserve has arrived (counts/identity known and final).</summary>
    public bool IsPopulated { get { lock (gate) { return populated; } } }

    /// <summary>The server-authored reserve id of this client's own party, when it belongs to this side.</summary>
    public string PlayerPartyId { get { lock (gate) { return playerPartyId; } } }

    /// <summary>Monotonic count of authoritative reserve snapshots applied to this supplier.</summary>
    public int ReserveRevision { get { lock (gate) { return reserveRevision; } } }

    /// <summary>The server-authored complete two-side snapshot generation.</summary>
    public long AllocationRevision { get { lock (gate) { return allocationRevision; } } }

    public AllocationSnapshot CaptureAllocationSnapshot()
    {
        lock (gate)
        {
            int total = 0;
            int supplied = 0;
            int receiverPlayerRank = -1;
            var partyOffsets = new int[parties.Count];
            var partyCounts = new int[parties.Count];
            bool hasGuaranteedSlotOffsets = true;
            foreach (var party in parties)
                hasGuaranteedSlotOffsets &= party.HasPlayerOwnedPartiesBefore;
            for (int i = 0; i < parties.Count; i++)
            {
                var party = parties[i];
                int count = party.Entries.Length;
                partyOffsets[i] = hasGuaranteedSlotOffsets
                    ? Math.Max(0, party.SideOffset - party.PlayerOwnedPartiesBefore)
                    : party.SideOffset;
                partyCounts[i] = hasGuaranteedSlotOffsets
                    ? Math.Max(0, count - (party.PlayerOwnedRank >= 0 ? 1 : 0))
                    : count;
                total += count;
                supplied += party.Supplied;
                if (party.PartyId != playerPartyId) continue;

                receiverPlayerRank = party.PlayerOwnedRank;
            }

            int[] ownedSupplyOrders = null;
            if (usesSupplyOrder)
            {
                ownedSupplyOrders = new int[total];
                int supplyOrderIndex = 0;
                foreach (var party in parties)
                    foreach (var entry in party.Entries)
                        ownedSupplyOrders[supplyOrderIndex++] = entry.SupplyOrder;
            }

            return new AllocationSnapshot(
                populated,
                allocationRevision,
                battleSize,
                sideTotalTroops,
                total,
                supplied,
                playerOwnedPartyCount,
                playerPartyId != null,
                receiverPlayerRank,
                hasGuaranteedSlotOffsets,
                partyOffsets,
                partyCounts,
                ownedSupplyOrders);
        }
    }

    /// <summary>Remaining troop count for each party in the current authoritative reserve.</summary>
    public IReadOnlyList<(string partyId, int remaining)> GetRemainingByParty()
    {
        lock (gate)
        {
            var result = new List<(string, int)>(parties.Count);
            foreach (var party in parties)
                result.Add((party.PartyId, party.Entries.Length - party.Supplied));
            return result;
        }
    }

    /// <summary>Whether deployment must recover the local hero instead of obtaining a fresh origin.</summary>
    public bool WasPlayerHeroSupplied()
    {
        var character = Hero.MainHero?.CharacterObject;
        return character != null && objectManager != null
            && objectManager.TryGetId(character, out var characterId)
            && IsTroopAlreadySupplied(PlayerPartyId, characterId);
    }

    /// <summary>Whether this exact troop was already supplied, without advancing its reserve.</summary>
    public bool IsTroopAlreadySupplied(string partyId, string characterId, int? seed = null)
    {
        if (string.IsNullOrEmpty(partyId) || string.IsNullOrEmpty(characterId)) return false;
        lock (gate)
        {
            foreach (var party in parties)
            {
                if (party.PartyId != partyId) continue;
                for (int i = 0; i < party.Supplied; i++)
                    if (party.Entries[i].CharacterId == characterId && (!seed.HasValue || party.Entries[i].Seed == seed.Value))
                        return true;
            }
            return false;
        }
    }

    /// <summary>Remaining troop count for one party, or zero when it is absent or exhausted.</summary>
    public int GetRemainingForParty(string partyId)
    {
        lock (gate)
        {
            foreach (var party in parties)
                if (party.PartyId == partyId)
                    return party.Entries.Length - party.Supplied;
            return 0;
        }
    }

#if DEBUG
    /// <summary>Runs a debug allocation decision while reserve refreshes are blocked.</summary>
    internal TResult WithSupplyPreview<TResult>(
        int numberToAllocate,
        Func<List<IAgentOriginBase>, TResult> action)
    {
        if (action == null) throw new ArgumentNullException(nameof(action));

        var origins = new List<IAgentOriginBase>();
        lock (gate)
        {
            if (numberToAllocate > 0)
            {
                int slotBudget = agentBudget != null
                    ? agentBudget.RemainingCapacity(agentBudget.CountLiveAgents(Mission.Current))
                    : int.MaxValue;
                int allocated = 0;
                var previewPointers = new int[parties.Count];
                for (int i = 0; i < parties.Count; i++)
                    previewPointers[i] = parties[i].Supplied;

                while (allocated < numberToAllocate)
                {
                    int partyIndex = GetNextPartyIndex(previewPointers);
                    if (partyIndex < 0) break;

                    var party = parties[partyIndex];
                    var origin = CreateOrigin(party.Entries[previewPointers[partyIndex]], party.PartyId);
                    int slots = SlotsForOrigin(origin);
                    if (slots > slotBudget) return action(origins);

                    previewPointers[partyIndex]++;
                    allocated++;
                    slotBudget -= slots;
                    if (origin != null) origins.Add(origin);
                }
            }
            return action(origins);
        }
    }
#endif

    /// <summary>Whether this authoritative reserve snapshot still contains a party.</summary>
    public bool ContainsParty(string partyId)
    {
        lock (gate)
        {
            foreach (var party in parties)
                if (party.PartyId == partyId)
                    return true;
            return false;
        }
    }

    /// <summary>
    /// Marks which entries recovery may field. A character absent from <paramref name="neededByCharacter"/>
    /// has no limit, while zero excludes it. Only active roster seeds can be recovered before the waiting
    /// tail. Prefer the tail when the roster was rebuilt with new seeds.
    /// </summary>
    internal static bool[] SelectRecoverable(TroopReserveEntry[] entries, int supplied,
        IReadOnlyDictionary<string, int> neededByCharacter, Func<int, bool> isUnavailable,
        ISet<int> activeRosterSeeds, ISet<int> nativeSeeds)
    {
        var remainingNeeded = new Dictionary<string, int>();
        foreach (var pair in neededByCharacter)
            remainingNeeded[pair.Key] = pair.Value;

        var selected = new bool[entries.Length];
        for (int i = entries.Length - 1; i >= 0; i--)
        {
            var entry = entries[i];
            if (i < supplied && !activeRosterSeeds.Contains(entry.Seed)) continue;
            if (isUnavailable(entry.Seed)) continue;
            if (remainingNeeded.TryGetValue(entry.CharacterId, out int needed))
            {
                if (needed <= 0) continue;
                remainingNeeded[entry.CharacterId] = needed - 1;
            }

            // A troop native spawning already took still uses up a needed slot, but recovery must not field it again.
            selected[i] = !nativeSeeds.Contains(entry.Seed);
        }
        return selected;
    }

    /// <summary>Reserve missing troops for recovery and return the number queued.</summary>
    public int ClaimRecoveryTroops(string partyId, IReadOnlyDictionary<string, int> neededByCharacter,
        Func<int, bool> isUnavailable, ISet<int> activeRosterSeeds)
    {
        lock (gate)
        {
            var party = parties.Find(p => p.PartyId == partyId);
            if (party == null) return 0;

            var selected = SelectRecoverable(party.Entries, party.Supplied, neededByCharacter,
                isUnavailable, activeRosterSeeds, nativeSeeds);
            var origins = new LinkedList<CoopAgentOrigin>();
            // Keep the queue in ledger order. A failed lookup is logged and skipped, as in SupplyTroops.
            for (int i = 0; i < party.Entries.Length; i++)
            {
                if (selected[i])
                {
                    var origin = CreateOrigin(party.Entries[i], partyId);
                    if (origin != null) origins.AddLast(origin);
                }
                party.Supplied = Math.Max(party.Supplied, i + 1);
            }
            party.PendingRecovery = origins;
            return origins.Count;
        }
    }

    internal int RecoveryReserveCount
    {
        get
        {
            lock (gate)
            {
                int count = 0;
                foreach (var party in parties)
                    count += party.PendingRecovery?.Count ?? 0;
                return count;
            }
        }
    }

    /// <summary>Snapshot of the parties still waiting to field troops, in reserve order.</summary>
    internal List<string> GetRecoveryPartyIds()
    {
        lock (gate)
        {
            var ids = new List<string>();
            foreach (var party in parties)
                if (party.PendingRecovery?.First != null)
                    ids.Add(party.PartyId);
            return ids;
        }
    }

    public bool TryPeekRecovery(string partyId, out CoopAgentOrigin origin)
    {
        lock (gate)
        {
            origin = parties.Find(p => p.PartyId == partyId)?.PendingRecovery?.First?.Value;
            return origin != null;
        }
    }

    /// <summary>Snapshot of this side's queued troops in reserve order for hull selection.</summary>
    public List<CoopAgentOrigin> GetPendingRecovery()
    {
        lock (gate)
        {
            var origins = new List<CoopAgentOrigin>();
            foreach (var party in parties)
                if (party.PendingRecovery != null)
                    origins.AddRange(party.PendingRecovery);
            return origins;
        }
    }

    /// <summary>Commit a spawn attempt, accepted crew member or replay. A replay can arrive out of order.</summary>
    public void CompleteRecovery(CoopAgentOrigin origin)
    {
        lock (gate)
        {
            var party = parties.Find(p => p.PartyId == origin.MapEventPartyId);
            party?.PendingRecovery?.Remove(origin);
        }
    }

    /// <summary>Total troops this side's supplier owns (across its parties), regardless of supplied state —
    /// the per-side count the coop spawn handler sizes the engine's deployment to.</summary>
    public int TotalTroops
    {
        get
        {
            lock (gate)
            {
                int total = 0;
                foreach (var party in parties)
                    total += party.Entries.Length;
                return total;
            }
        }
    }

    /// <summary>
    /// Every troop on this side across ALL owners.
    /// The spawn handler sizes the engine from this so each client computes the same split; the supplier then
    /// contributes only its <see cref="OwnedShareOf"/> that allocation.
    /// </summary>
    public int SideTotalTroops { get { lock (gate) { return sideTotalTroops; } } }

    public int BattleSize { get { lock (gate) { return battleSize; } } }

    /// <summary>
    /// This client's slice of a side-wide allocation, in proportion to the troops it owns. Every owner runs
    /// the same sum, so the slices add up to the allocation instead of each owner serving all of it.
    /// </summary>
    public int OwnedShareOf(int sideAllocation)
        => CaptureAllocationSnapshot().OwnedShareOf(sideAllocation);

    /// <summary>
    /// Whether a mission that spawns its first wave once can start: both suppliers got their reserve, and the host also
    /// has every defender it fields, because a promoted host's expanded reserve arrives after its assignment.
    /// </summary>
    public static bool ReservesReady(bool authority, CoopTroopSupplier attacker, CoopTroopSupplier defender)
        => attacker.IsPopulated && defender.IsPopulated &&
            (!authority || defender.TotalTroops == defender.SideTotalTroops);

    public int NumTroopsNotSupplied
    {
        get
        {
            lock (gate)
            {
                int notSupplied = 0;
                foreach (var party in parties)
                    notSupplied += party.Entries.Length - party.Supplied;
                return notSupplied;
            }
        }
    }

    // True while the reserve hasn't arrived (so deployment waits rather than concluding "no troops") and
    // while any party still has troops to supply.
    public bool AnyTroopRemainsToBeSupplied
    {
        get
        {
            lock (gate)
            {
                if (!populated) return true;
                foreach (var party in parties)
                    if (party.Supplied < party.Entries.Length) return true;
                return false;
            }
        }
    }

    public IEnumerable<IAgentOriginBase> SupplyTroops(int numberToAllocate)
    {
        // No apportionment here: the number arriving is ALREADY this client's share. Init is given the side
        // totals so every client computes the same battle-size split, and CoopBattleMissionSpawnHandler then
        // rewrites the phase numbers through OwnedShareOf once - so every request the engine derives from a
        // phase is this client's slice, and the other owners' agents arrive replicated as before
        // (OwnedAgentReplicator/PuppetSpawner).
        //
        // Taking the share again here would apply it twice, and the engine cannot tolerate being short-changed:
        // CheckDeployment reserves InitialSpawnNumber - ReservedTroopsCount and SKIPS THE WHOLE SIDE (its
        // plan-making included) while the count falls short. Returning a fraction of each request makes the gap
        // close geometrically and never reach zero - live, a 65-troop target stalled at 64 with the side never
        // planned, so the player's team never spawned and the player had no agent on the field.
        if (numberToAllocate <= 0) return Array.Empty<IAgentOriginBase>();

        // BR-110: allocate no more troops than the engine has RENDER-SLOT capacity for — a mounted troop needs
        // two slots (rider + horse). The unallocated remainder stays UNSUPPLIED (wave-eligible), so the native
        // wave logic re-requests it as casualties free slots; the supplied pointer stays aligned with what can
        // actually field. A null budget (the service-locator fallback path could not resolve one) means no
        // clamp, matching the no-mission behaviour. The native drip is additionally re-checked at spawn time by
        // MissionSpawnCapacityPatch, so this clamp is a pre-filter, not the sole guard.
        int slotBudget = agentBudget != null
            ? agentBudget.RemainingCapacity(agentBudget.CountLiveAgents(Mission.Current))
            : int.MaxValue;

        var origins = new List<IAgentOriginBase>();
        int supplied = 0;
        lock (gate)
        {
            while (supplied < numberToAllocate)
            {
                var party = GetNextPartyWithRemaining();
                if (party == null) break;

                var origin = CreateOrigin(party.Entries[party.Supplied], party.PartyId);
                int slots = SlotsForOrigin(origin);
                // Stop rather than skip: the supplied pointer advances sequentially, so a troop that does
                // not fit now must remain unsupplied (wave-eligible) instead of being jumped over.
                if (slots > slotBudget) break;

                party.Supplied++;
                supplied++;
                slotBudget -= slots;
                if (origin == null) continue;
                nativeSeeds.Add(origin.UniqueSeed);
                origins.Add(origin);
            }
        }
        Logger.Information("[TroopSupply] {MapEvent} side {Side}: SupplyTroops({Req}) -> {Ret} origins ({Withheld} withheld at the engine agent limit), {Remaining} remaining",
            MapEventId, Side, numberToAllocate, origins.Count, numberToAllocate - supplied, NumTroopsNotSupplied);
        return origins;
    }

    // BR-110: render slots one supplied origin will consume when spawned — a mounted troop spawns a rider and a
    // horse (2), an unmounted troop one (1), a null/unresolvable origin none (0, so it advances the supplied
    // pointer without charging the budget). Falls back to 1 when no budget is available (the null-budget path).
    private int SlotsForOrigin(IAgentOriginBase origin)
    {
        if (origin == null) return 0;
        return agentBudget == null ? 1 : agentBudget.SlotsForOrigin(origin);
    }

    public IAgentOriginBase SupplyOneTroop()
    {
        lock (gate)
        {
            var party = GetNextPartyWithRemaining();
            if (party == null) return null;

            var origin = CreateOrigin(party.Entries[party.Supplied], party.PartyId);
            party.Supplied++;
            if (origin != null) nativeSeeds.Add(origin.UniqueSeed);
            return origin;
        }
    }

    private PartyState GetNextPartyWithRemaining()
    {
        PartyState next = null;
        int nextOrder = int.MaxValue;
        foreach (var party in parties)
        {
            if (party.Supplied >= party.Entries.Length) continue;
            if (!usesSupplyOrder) return party;

            int supplyOrder = party.Entries[party.Supplied].SupplyOrder;
            if (supplyOrder >= nextOrder) continue;
            next = party;
            nextOrder = supplyOrder;
        }
        return next;
    }

    private int GetNextPartyIndex(int[] pointers)
    {
        int nextIndex = -1;
        int nextOrder = int.MaxValue;
        for (int i = 0; i < parties.Count; i++)
        {
            var party = parties[i];
            if (pointers[i] >= party.Entries.Length) continue;
            if (!usesSupplyOrder) return i;

            int supplyOrder = party.Entries[pointers[i]].SupplyOrder;
            if (supplyOrder >= nextOrder) continue;
            nextIndex = i;
            nextOrder = supplyOrder;
        }
        return nextIndex;
    }

    /// <summary>Supply the next remaining troop from one party without consuming any other party.</summary>
    public CoopAgentOrigin SupplyOneTroopFromParty(string partyId)
    {
        lock (gate)
        {
            foreach (var party in parties)
            {
                if (party.PartyId != partyId) continue;
                if (party.Supplied >= party.Entries.Length) return null;

                var origin = CreateOrigin(party.Entries[party.Supplied], party.PartyId);
                party.Supplied++;
                return origin;
            }
            return null;
        }
    }

    public IEnumerable<IAgentOriginBase> GetAllTroops()
    {
        var origins = new List<IAgentOriginBase>();
        lock (gate)
        {
            var pointers = new int[parties.Count];
            while (true)
            {
                int partyIndex = GetNextPartyIndex(pointers);
                if (partyIndex < 0) break;

                var party = parties[partyIndex];
                var origin = CreateOrigin(party.Entries[pointers[partyIndex]++], party.PartyId);
                if (origin != null) origins.Add(origin);
            }
        }
        return origins;
    }

    public BasicCharacterObject GetGeneralCharacter()
    {
        lock (gate)
        {
            foreach (var party in parties)
                foreach (var entry in party.Entries)
                    if (TryResolveCharacter(entry, out var character) && character.IsHero)
                        return character;
        }
        return null;
    }

    // The local player commands the troops it owns, so the whole owned reserve is player-controllable.
    public int GetNumberOfPlayerControllableTroops()
    {
        lock (gate)
        {
            int count = 0;
            foreach (var party in parties)
                count += party.Entries.Length;
            return count;
        }
    }

    public PartyBase GetParty(UniqueTroopDescriptor troopDescriptor)
    {
        string partyId;
        lock (gate)
            seedToPartyId.TryGetValue(troopDescriptor.UniqueSeed, out partyId);

        return ResolveParty(partyId);
    }

    // partyId is a MapEventParty object id (what the builder stored), not a MobileParty id. MapEventParty.Party
    // is the PartyBase the engine needs for the agent's team/combatant and player-command checks.
    private PartyBase ResolveParty(string partyId)
    {
        if (partyId != null
            && objectManager != null
            && objectManager.TryGetObject<MapEventParty>(partyId, out var mapEventParty))
            return mapEventParty?.Party;

        return null;
    }

    // [BR-073] Origin→supplier casualty feedback, called by this supplier's own CoopAgentOrigins (one-shot
    // per origin) when the removal prefix reports a wound/kill/rout. NumRemovedTroops is the engine's only
    // casualty input for reinforcements (NumberOfActiveTroops = spawned − removed), so without these the
    // wave gate never opens. ENGINE BOOKKEEPING ONLY — roster casualties remain single-sourced on the
    // network death path (MapEventParty.OnTroop*). Only native supply increases the context's spawn count.
    // Recovery and puppet deaths must not reduce it, even when we own the party.
    public void OnTroopWounded(UniqueTroopDescriptor troopDescriptor)
    {
        lock (gate) { if (nativeSeeds.Remove(troopDescriptor.UniqueSeed)) numWounded++; }
    }

    public void OnTroopKilled(UniqueTroopDescriptor troopDescriptor)
    {
        lock (gate) { if (nativeSeeds.Remove(troopDescriptor.UniqueSeed)) numKilled++; }
    }

    public void OnTroopRouted(UniqueTroopDescriptor troopDescriptor, bool isOrderRetreat)
    {
        lock (gate) { if (nativeSeeds.Remove(troopDescriptor.UniqueSeed)) numRouted++; }
    }

    public void OnTroopScoreHit(UniqueTroopDescriptor descriptor, BasicCharacterObject attackedCharacter, int damage, bool isFatal, bool isTeamKill, WeaponComponentData attackerWeapon) { }

    private CoopAgentOrigin CreateOrigin(TroopReserveEntry entry, string partyId)
    {
        if (!TryResolveCharacter(entry, out var character))
        {
            Logger.Warning("[TroopSupply] {Side} could not resolve character {CharId} (seed={Seed}) — not spawning",
                Side, entry.CharacterId, entry.Seed);
            return null;
        }
        // CoopAgentOrigin carries the troop's party for ALL troops (SimpleAgentOrigin gives non-heroes a null
        // party → no team → no spawn) and the server's descriptor, so every client agrees on troop identity.
        // It also carries this supplier, so removals feed back into NumRemovedTroops (the engine's
        // reinforcement quota) — see OnTroopWounded/Killed/Routed above.
        var party = ResolveParty(partyId);
        var origin = new CoopAgentOrigin(character, party, -1, null, new UniqueTroopDescriptor(entry.Seed), partyId, this, entry.Health);
        if (party == null)
            Logger.Warning("[TroopSupply] {Side} origin char={Char} (isHero={Hero}) got NULL party — partyId {PartyId} unresolvable → no team / not player-commanded",
                Side, entry.CharacterId, character.IsHero, partyId);
        else if (character.IsHero)
            Logger.Information("[TroopSupply] {Side} HERO origin char={Char} party={Party} isMainParty={Main} underPlayersCmd={Cmd}",
                Side, entry.CharacterId, party.Name, party == PartyBase.MainParty, origin.IsUnderPlayersCommand);
        return origin;
    }

    // Heroes and regular troops alike are keyed by their CharacterObject id (hero CharacterObjects are
    // registered — CharacterObjectRegistry), so resolve uniformly; hero-ness is read from character.IsHero.
    private bool TryResolveCharacter(TroopReserveEntry entry, out CharacterObject character)
    {
        character = null;
        return objectManager != null && objectManager.TryGetObject<CharacterObject>(entry.CharacterId, out character);
    }
}
