using Common.Logging;
using GameInterface.Services;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using GameInterface.Configuration;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.Hideouts;
using GameInterface.Services.SiegeEvents;
using Helpers;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;

namespace GameInterface.Services.MapEvents.TroopSupply;

/// <summary>The reserves a controller owns on one battle side (one entry per owned party; empty if none).</summary>
public readonly struct SideReserve
{
    public readonly BattleSideEnum Side;
    public readonly PartyReserve[] Parties;

    /// <summary>
    /// Every troop on this side across ALL owners, not just <see cref="Parties"/>. The spawn logic splits a
    /// fixed battle size in proportion to the totals each client gives it, so sizing from owned troops alone
    /// makes a side that is divided between players measure smaller than it is.
    /// </summary>
    public readonly int TotalTroops;

    /// <summary>
    /// How many parties on this side belong to a player, counting every owner and not just this receiver.
    /// One troop of the allocation is reserved for each, so that no player can be rounded down to nothing
    /// while the total still adds up exactly. See <see cref="PartyReserve.PlayerOwnedRank"/>.
    /// </summary>
    public readonly int PlayerOwnedPartyCount;

    public SideReserve(BattleSideEnum side, PartyReserve[] parties, int totalTroops = 0,
        int playerOwnedPartyCount = 0)
    {
        Side = side;
        Parties = parties;
        TotalTroops = totalTroops;
        PlayerOwnedPartyCount = playerOwnedPartyCount;
    }
}

/// <summary>
/// [Server] Builds the authoritative <see cref="IBattleTroopLedger"/> for a battle by flattening every
/// party's roster once (the server owns the resulting descriptor seeds), and resolves which reserves a given
/// controller owns: its own party always, plus — when it is the host — every AI/enemy party that no present
/// player owns. The host handler sends those reserves to the entering client to feed its troop supplier.
/// </summary>
public interface IBattleTroopReserveBuilder : IGameAbstraction
{
    /// <summary>Prepare the native mission queues and snapshot any mission-specific authoritative supply order.</summary>
    void PrepareMissionReserves(MapEvent mapEvent, MobileParty initiatingParty, bool isLateJoin = false);

    /// <summary>
    /// The reserves <paramref name="controllerId"/> currently owns. A party whose resolved owning controller
    /// is in <paramref name="absentControllers"/> (a member explicitly marked absent without withdrawing) is
    /// treated as unowned, so it falls to the host. <paramref name="presentControllers"/> limits player
    /// ownership to connected or entered battle participants, preventing a stale registration from claiming
    /// a reserve.
    /// </summary>
    IReadOnlyList<SideReserve> GetOwnedReserves(MapEvent mapEvent, string controllerId, bool isHost,
        IReadOnlyCollection<string> absentControllers = null,
        IReadOnlyCollection<string> presentControllers = null);

    /// <summary>Whether either side has no troops in the authoritative reserve.</summary>
    bool HasEmptySide(MapEvent mapEvent);

    /// <summary>Forget a controller's withdrawn parties: drop them from the ledger and the built-set so that,
    /// if it rejoins, its party is re-flattened fresh (supplied pointer reset) and re-spawns.</summary>
    void ForgetController(MapEvent mapEvent, string controllerId);
    void ForgetParty(MapEvent mapEvent, MapEventParty party);

    /// <summary>Forget EVERY reserve of a battle (its whole ledger entry + flatten cache). Called when a battle
    /// ENDS — concluded (victory) or fully ABANDONED (host left with no successors) — so the server stops
    /// holding the battle's reserves and a later battle on the SAME map event re-flattens all parties fresh
    /// (otherwise the AI/enemy parties the host had been fielding keep their advanced supplied pointers and
    /// never re-spawn on a restart). Preserve deployment only when replacing the host of a still-live mission.</summary>
    void ForgetMapEvent(MapEvent mapEvent, bool preserveHealth = false, bool preserveDeployment = false);

    /// <summary>Keep surviving and unspawned troop health for this party's next reserve.</summary>
    void RecordHealth(MapEvent mapEvent, MapEventParty party, IReadOnlyDictionary<int, float> survivors, int suppliedCount,
        IReadOnlyDictionary<int, float> routedSurvivors = null);
}

/// <inheritdoc cref="IBattleTroopReserveBuilder"/>
public class BattleTroopReserveBuilder : IBattleTroopReserveBuilder
{
    private static readonly ILogger Logger = LogManager.GetLogger<BattleTroopReserveBuilder>();

    private readonly IBattleTroopLedger ledger;
    private readonly IObjectManager objectManager;
    private readonly IPlayerManager playerManager;
    private readonly IHideoutTroopSelection hideoutSelection;
    private readonly ISiegeKeepRoster keepRoster;

    // Parties already flattened into the ledger (by object-manager id). Per-PARTY, not per-map-event, so a
    // party that joins AFTER the battle started (a mid-battle joiner) gets flattened on demand the next time
    // reserves are built — otherwise it would never be in the ledger and that player would own nothing.
    private readonly Dictionary<string, Dictionary<PartyBase, Dictionary<int, float>>> routedHealth = new();
    private readonly HashSet<string> builtParties = new HashSet<string>();
    private readonly Dictionary<string, Dictionary<int, int>> ambushSupplyOrders =
        new Dictionary<string, Dictionary<int, int>>();
    private readonly Dictionary<string, Dictionary<string, string>> hideoutPartyReserves = new();
    private readonly Dictionary<string, Dictionary<PartyBase, Dictionary<string, Queue<float>>>> retainedHealth = new();
    private readonly Dictionary<string, HashSet<PartyBase>> initialSiegeParties = new();
    private readonly object gate = new object();

    public BattleTroopReserveBuilder(IBattleTroopLedger ledger, IObjectManager objectManager, IPlayerManager playerManager,
        ISiegeKeepRoster keepRoster, IHideoutTroopSelection hideoutSelection = null)
    {
        this.ledger = ledger;
        this.objectManager = objectManager;
        this.playerManager = playerManager;
        this.hideoutSelection = hideoutSelection;
        this.keepRoster = keepRoster;
    }

    public void PrepareMissionReserves(MapEvent mapEvent, MobileParty initiatingParty, bool isLateJoin = false)
    {
        if (mapEvent == null) return;

        // A party added between a mission start and a host change can be supplied before its
        // own start request. Only the original parties can use native deployment.
        if (mapEvent.IsSiegeAssault && objectManager.TryGetId(mapEvent, out var siegeId))
        {
            lock (gate)
            {
                if (!isLateJoin || !initialSiegeParties.TryGetValue(siegeId, out var initial))
                {
                    initial = new HashSet<PartyBase>(mapEvent.AttackerSide.Parties.Select(entry => entry.Party));
                    foreach (var defender in mapEvent.DefenderSide.Parties)
                    {
                        var mobile = defender.Party.MobileParty;
                        if (mobile == null || mobile.IsGarrison || mobile.IsMilitia || mobile.CurrentSettlement != null)
                            initial.Add(defender.Party);
                    }
                    initialSiegeParties[siegeId] = initial;
                }

                // A returning player can still be registered inside the town.
                if (isLateJoin) initial.Remove(initiatingParty.Party);
            }
        }

        FlattenedTroopRoster defenderPriority = null;
        if (mapEvent.IsSiegeAmbush)
            defenderPriority = BuildSiegeAmbushPriorityRoster(mapEvent, initiatingParty);
        else if (mapEvent.IsHideoutBattle)
            defenderPriority = MapEventHelper.GetPriorityListForHideoutMission(
                mapEvent.DefenderSide.Parties.Where(party => party.Party.MobileParty != null)
                    .Select(party => party.Party.MobileParty).ToList(), out _);

        mapEvent.AttackerSide.MakeReadyForMission(null);
        mapEvent.DefenderSide.MakeReadyForMission(defenderPriority);

        if ((!mapEvent.IsSiegeAmbush && !mapEvent.IsHideoutBattle) ||
            !objectManager.TryGetId(mapEvent, out var mapEventId))
            return;

        lock (gate)
            ambushSupplyOrders[mapEventId] = BuildAmbushSupplyOrders(mapEvent.DefenderSide);
    }

    public IReadOnlyList<SideReserve> GetOwnedReserves(MapEvent mapEvent, string controllerId, bool isHost,
        IReadOnlyCollection<string> absentControllers = null,
        IReadOnlyCollection<string> presentControllers = null)
    {
        if (mapEvent == null || !objectManager.TryGetId(mapEvent, out var mapEventId))
            return Array.Empty<SideReserve>();

        EnsureBuilt(mapEvent, mapEventId);

        var attacker = new List<PartyReserve>();
        var defender = new List<PartyReserve>();
        int attackerTotal = 0;
        int defenderTotal = 0;
        int attackerPlayerParties = 0;
        int defenderPlayerParties = 0;

        foreach (var (party, partySide, partyId, entries, supplied) in EnumeratePartyReserves(mapEvent, mapEventId))
        {
            // Counted before ownership is considered: the totals describe the SIDE, and every client must
            // receive the same pair or their battle-size splits disagree.
            //
            // The running total before this party is added is also its OFFSET within the side. Because this
            // loop runs over every party in a fixed order on the server, those offsets partition the side
            // exactly once, which is what lets each owner take a slice that adds up (see PartyReserve).
            var partyOffset = partySide == BattleSideEnum.Attacker ? attackerTotal : defenderTotal;
            if (partySide == BattleSideEnum.Attacker) attackerTotal += entries.Count;
            else defenderTotal += entries.Count;

            // Who fields this party: its own player; or — for an AI party in a player-led army on land — that army
            // leader (#3 "army leader deploys the army"); or, when no player does (including a player that
            // DROPPED from this battle and hasn't returned), the host.
            TryGetOwningPlayer(party, absentControllers, presentControllers, out var partyOwnerController);
            TryGetArmyLeaderPlayer(party, absentControllers, presentControllers, out var armyLeaderController);
            var owningController = ResolveOwningController(partyOwnerController, armyLeaderController, absentControllers,
                atSea: mapEvent.IsNavalMapEvent);

            // Only a present player's own party reserves a player slot. Offline or absent registrations fall
            // to the host and must not reduce the allocation available to the players who entered this battle.
            int playerOwnedPartiesBefore = partySide == BattleSideEnum.Attacker
                ? attackerPlayerParties
                : defenderPlayerParties;
            var playerOwnedRank = -1;
            if (entries.Count > 0
                && ResolveOwningController(partyOwnerController, null, absentControllers) != null)
            {
                playerOwnedRank = partySide == BattleSideEnum.Attacker
                    ? attackerPlayerParties++
                    : defenderPlayerParties++;
            }

            if (!IsOwnedByRequester(owningController, controllerId, isHost))
                continue;

            var entriesArray = new TroopReserveEntry[entries.Count];
            for (int i = 0; i < entries.Count; i++) entriesArray[i] = entries[i];

            bool outside;
            lock (gate)
                outside = initialSiegeParties.TryGetValue(mapEventId, out var initial) &&
                    (!initial.Contains(party.Party) ||
                        (party.Party.MobileParty?.AttachedTo is { } leader && !initial.Contains(leader.Party)));

            var reserve = new PartyReserve(
                partyId,
                supplied,
                entriesArray,
                isReceiverPlayerParty: IsPartyRegisteredToController(party, controllerId),
                sideOffset: partyOffset,
                playerOwnedRank: playerOwnedRank,
                playerOwnedPartiesBefore: playerOwnedPartiesBefore,
                deployOutside: outside);
            if (partySide == BattleSideEnum.Attacker)
                attacker.Add(reserve);
            else
                defender.Add(reserve);
        }

        Logger.Information("[TroopSupply] Owned reserves for {Controller} (isHost={IsHost}): Attacker={AtkParties}p/{AtkEntries}e, Defender={DefParties}p/{DefEntries}e",
            controllerId, isHost, attacker.Count, CountEntries(attacker), defender.Count, CountEntries(defender));

        // Return both sides (empty parties = "owns nothing here") so every supplier becomes populated.
        return new[]
        {
            new SideReserve(BattleSideEnum.Attacker, attacker.ToArray(), attackerTotal, attackerPlayerParties),
            new SideReserve(BattleSideEnum.Defender, defender.ToArray(), defenderTotal, defenderPlayerParties),
        };
    }

    public bool HasEmptySide(MapEvent mapEvent)
    {
        if (mapEvent == null || !objectManager.TryGetId(mapEvent, out var mapEventId))
            return false;

        EnsureBuilt(mapEvent, mapEventId);
        int attackerTotal = 0;
        int defenderTotal = 0;
        foreach (var partyReserve in EnumeratePartyReserves(mapEvent, mapEventId))
        {
            if (partyReserve.Side == BattleSideEnum.Attacker)
                attackerTotal += partyReserve.Entries.Count;
            else
                defenderTotal += partyReserve.Entries.Count;
        }

        return attackerTotal == 0 || defenderTotal == 0;
    }

    private IEnumerable<(MapEventParty Party, BattleSideEnum Side, string PartyId,
        IReadOnlyList<TroopReserveEntry> Entries, int Supplied)> EnumeratePartyReserves(
        MapEvent mapEvent, string mapEventId)
    {
        foreach (var party in EnumerateParties(mapEvent))
        {
            if (!objectManager.TryGetIdWithLogging(party, out var partyId))
                continue;
            if (!ledger.TryGetReserve(mapEventId, partyId, out var entries, out var supplied))
                continue;

            yield return (party, party.Party?.Side ?? BattleSideEnum.None, partyId, entries, supplied);
        }
    }

    public void ForgetController(MapEvent mapEvent, string controllerId)
    {
        if (mapEvent == null || string.IsNullOrEmpty(controllerId)) return;
        // A hideout attempt cannot replenish its spent escort reserve by retreating and rejoining.
        if (mapEvent.IsHideoutBattle) return;
        if (!objectManager.TryGetId(mapEvent, out var mapEventId)) return;

        foreach (var party in EnumerateParties(mapEvent))
            if (IsPartyRegisteredToController(party, controllerId))
                ForgetParty(mapEvent, party);
    }

    public void ForgetParty(MapEvent mapEvent, MapEventParty party)
    {
        if (mapEvent == null || mapEvent.IsHideoutBattle || party == null
            || !objectManager.TryGetId(mapEvent, out var mapEventId)
            || !objectManager.TryGetId(party, out var partyId)) return;
        lock (gate)
        {
            ledger.RemoveParty(mapEventId, partyId);
            builtParties.Remove(partyId);
        }
    }

    public void ForgetMapEvent(MapEvent mapEvent, bool preserveHealth = false, bool preserveDeployment = false)
    {
        if (mapEvent == null) return;
        // A vanished mission host does not end the hideout attempt or restore spent escort slots.
        if (mapEvent.IsHideoutBattle && !mapEvent.IsFinalized && mapEvent.BattleState == BattleState.None)
            return;
        if (!objectManager.TryGetId(mapEvent, out var mapEventId)) return;

        lock (gate)
        {
            if (!preserveHealth) retainedHealth.Remove(mapEventId);
            routedHealth.Remove(mapEventId);
            int forgotten = 0;
            foreach (var partyId in ledger.GetParties(mapEventId))
                if (builtParties.Remove(partyId))
                    forgotten++;

            // Drop the whole battle's reserves in one shot — covers every party (including any no longer
            // enumerable) and leaves no empty per-battle entry behind, so a restart re-flattens fresh.
            ledger.Remove(mapEventId);
            ambushSupplyOrders.Remove(mapEventId);
            if (!preserveDeployment) initialSiegeParties.Remove(mapEventId);
            if (hideoutPartyReserves.TryGetValue(mapEventId, out var hideoutParties))
                foreach (var partyId in hideoutParties.Values)
                    builtParties.Remove(partyId);
            hideoutPartyReserves.Remove(mapEventId);
            Logger.Information("[TroopSupply] Forgot ALL reserves of battle {MapEventId} ({Count} flatten-cache entries cleared)",
                mapEventId, forgotten);
        }
    }

    public void RecordHealth(MapEvent mapEvent, MapEventParty party, IReadOnlyDictionary<int, float> survivors, int suppliedCount,
        IReadOnlyDictionary<int, float> routedSurvivors = null)
    {
        if (mapEvent == null || party?.Party == null || mapEvent.IsFinalized ||
            !objectManager.TryGetId(mapEvent, out var mapEventId) ||
            !objectManager.TryGetId(party, out var partyId)) return;

        lock (gate)
        {
            if (!ledger.TryGetReserve(mapEventId, partyId, out var entries, out var supplied)) return;
            supplied = Math.Min(entries.Count, Math.Max(supplied, suppliedCount));
            if (!routedHealth.TryGetValue(mapEventId, out var routedParties))
                routedHealth[mapEventId] = routedParties = new Dictionary<PartyBase, Dictionary<int, float>>();
            if (!routedParties.TryGetValue(party.Party, out var routed))
                routedParties[party.Party] = routed = new Dictionary<int, float>();
            if (routedSurvivors != null)
                foreach (var survivor in routedSurvivors) routed[survivor.Key] = survivor.Value;
            var healthByCharacter = new Dictionary<string, Queue<float>>();
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                float? health = survivors != null && survivors.TryGetValue(entry.Seed, out var survivorHealth)
                    ? survivorHealth
                    : routed.TryGetValue(entry.Seed, out var routedValue) ? routedValue
                    : i >= supplied ? entry.Health : null;
                if (!health.HasValue || !(health.Value > 0f) || float.IsInfinity(health.Value)) continue;
                if (!healthByCharacter.TryGetValue(entry.CharacterId, out var values))
                    healthByCharacter[entry.CharacterId] = values = new Queue<float>();
                values.Enqueue(health.Value);
            }
            if (!retainedHealth.TryGetValue(mapEventId, out var parties))
                retainedHealth[mapEventId] = parties = new Dictionary<PartyBase, Dictionary<string, Queue<float>>>();
            // MapEventParty wrappers and descriptor seeds can change when a party rejoins.
            parties[party.Party] = healthByCharacter;
        }
    }

    private void RestoreHealth(string mapEventId, PartyBase party, List<TroopReserveEntry> entries)
    {
        if (!retainedHealth.TryGetValue(mapEventId, out var parties) ||
            !parties.TryGetValue(party, out var healthByCharacter)) return;
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (!healthByCharacter.TryGetValue(entry.CharacterId, out var values) || values.Count == 0) continue;
            entries[i] = new TroopReserveEntry(entry.Seed, entry.CharacterId, entry.FormationClass,
                entry.SupplyOrder, values.Dequeue());
        }
        parties.Remove(party);
        if (routedHealth.TryGetValue(mapEventId, out var routedParties))
        {
            routedParties.Remove(party);
            if (routedParties.Count == 0) routedHealth.Remove(mapEventId);
        }
        if (parties.Count == 0) retainedHealth.Remove(mapEventId);
    }

    private static int CountEntries(List<PartyReserve> parties)
    {
        int total = 0;
        foreach (var party in parties) total += party.Entries.Length;
        return total;
    }

    private void EnsureBuilt(MapEvent mapEvent, string mapEventId)
    {
        lock (gate)
        {
            ambushSupplyOrders.TryGetValue(mapEventId, out var defenderSupplyOrders);
            int nextAmbushSupplyOrder = defenderSupplyOrders == null || defenderSupplyOrders.Count == 0
                ? 1
                : defenderSupplyOrders.Values.Max() + 1;

            // Flatten every party not yet in the ledger. Re-scanned on each reserve build so a mid-battle
            // joiner's party (added after the initial build) is picked up rather than left out.
            foreach (var party in EnumerateParties(mapEvent))
            {
                if (!objectManager.TryGetId(party, out var partyId))
                    continue;

                if (builtParties.Contains(partyId))
                    continue; // already flattened

                if (mapEvent.IsHideoutBattle && party.Party?.Side == BattleSideEnum.Attacker)
                {
                    if (hideoutSelection?.HasSelection(mapEvent.MapEventSettlement, party.Party.MobileParty) != true)
                        continue;
                    if (RestoreHideoutReserve(mapEventId, party, partyId))
                        continue;
                }

                bool hadRoster = party._roster != null;
                var supplyOrders = party.Party?.Side == BattleSideEnum.Defender
                    ? defenderSupplyOrders
                    : null;
                var entries = FlattenParty(party, supplyOrders, ref nextAmbushSupplyOrder);
                if (mapEvent.IsHideoutBattle && party.Party?.Side == BattleSideEnum.Attacker)
                    hideoutSelection.FilterReserve(mapEvent, party, entries);
                // The keep fields only the seated players' chosen troops and vanilla's hall defenders.
                keepRoster.FilterReserve(mapEvent, party, entries);
                if (supplyOrders == null)
                    PlacePlayerHeroFirstInReserve(party, entries);
                RestoreHealth(mapEventId, party.Party, entries);
                ledger.SetReserve(mapEventId, partyId, entries);
                builtParties.Add(partyId);
                Logger.Information("[TroopSupply] Built reserve: party {PartyId} side {Side} -> {Count} troops (roster was {Roster})",
                    partyId, party.Party?.Side, entries.Count, hadRoster ? "present" : "null");
            }
        }
    }

    private bool RestoreHideoutReserve(string mapEventId, MapEventParty party, string partyId)
    {
        if (!objectManager.TryGetId(party.Party.MobileParty, out var mobilePartyId)) return false;
        if (!hideoutPartyReserves.TryGetValue(mapEventId, out var parties))
        {
            parties = new Dictionary<string, string>();
            hideoutPartyReserves.Add(mapEventId, parties);
        }

        var hadPrevious = parties.TryGetValue(mobilePartyId, out var previousPartyId);
        parties[mobilePartyId] = partyId;
        if (!hadPrevious || !ledger.TryGetReserve(mapEventId, previousPartyId, out var entries, out var supplied))
            return false;

        // Leaving and rejoining creates a new MapEventParty, but keeps this attempt's spent descriptors.
        ledger.SetReserve(mapEventId, partyId, entries);
        ledger.ReportSupplied(mapEventId, partyId, supplied);
        ledger.RemoveParty(mapEventId, previousPartyId);
        builtParties.Remove(previousPartyId);
        builtParties.Add(partyId);
        return true;
    }

    // Hand out the server's current flattened descriptors so every client spawns the same agent identities.
    // Setup may re-flatten the server roster later, so authoritative applies match by CharacterId instead.
    private List<TroopReserveEntry> FlattenParty(
        MapEventParty party,
        Dictionary<int, int> supplyOrders,
        ref int nextSupplyOrder)
    {
        var entries = new List<TroopReserveEntry>();

        if (party._roster == null)
            party.Update();

        var roster = party._roster;
        if (roster == null)
            return entries;

        foreach (var element in roster)
        {
            if (element.IsRouted || element.IsKilled)
            {
                LogSkippedHero(party, element.Troop, element.IsRouted ? "routed" : "killed");
                continue;
            }

            var character = element.Troop;
            if (character == null)
                continue;

            var isPlayer = character.HeroObject?.IsPlayerHero() == true;

            // Skip if the troop is not a player, or if the config option is disabled and they are a player + wounded.
            if (element.IsWounded && !(isPlayer && ModConfigProvider.ModOptions.PlayerWoundedBattleEntry))
            {
                LogSkippedHero(party, character, isPlayer ? "wounded, PlayerWoundedBattleEntry off" : "wounded, not a player hero");
                continue;
            }

            // Heroes and regular troops alike are keyed by their CharacterObject id (hero CharacterObjects are
            // registered too — CharacterObjectRegistry), so resolve it uniformly.
            if (!objectManager.TryGetId(character, out var characterId))
            {
                Logger.Warning("[TroopSupply] Skipped troop {Char} (CharacterObject unresolvable on server)", character.StringId);
                continue;
            }

            int supplyOrder = 0;
            if (supplyOrders != null &&
                !supplyOrders.TryGetValue(element.Descriptor.UniqueSeed, out supplyOrder))
            {
                supplyOrder = nextSupplyOrder++;
                supplyOrders[element.Descriptor.UniqueSeed] = supplyOrder;
            }

            entries.Add(new TroopReserveEntry(
                element.Descriptor.UniqueSeed,
                characterId,
                (int)character.GetFormationClass(),
                supplyOrder));
        }

        if (supplyOrders != null)
            entries.Sort((left, right) => left.SupplyOrder.CompareTo(right.SupplyOrder));
        return entries;
    }

    // Logs a hero this builder skips (routed, killed or wounded); a hero knocked out earlier isn't in the roster at all.
    private static void LogSkippedHero(MapEventParty party, CharacterObject character, string reason)
    {
        if (character?.IsHero != true) return;

        Logger.Debug("[TroopSupply] Left hero {Char} out of the reserve of {Party}: {Reason}",
            character.StringId, party.Party?.Name?.ToString(), reason);
    }

    private FlattenedTroopRoster BuildSiegeAmbushPriorityRoster(
        MapEvent mapEvent,
        MobileParty initiatingParty)
    {
        var priority = new FlattenedTroopRoster();
        if (initiatingParty == null) return priority;

        AddSiegeAmbushPriorityTroops(initiatingParty.MemberRoster, priority);

        var siegeEvent = mapEvent.MapEventSettlement?.SiegeEvent;
        var garrison = siegeEvent?.BesiegedSettlement?.Town?.GarrisonParty;
        if (garrison != null &&
            ReferenceEquals(siegeEvent.BesiegedSettlement.OwnerClan, initiatingParty.ActualClan))
        {
            AddSiegeAmbushPriorityTroops(garrison.MemberRoster, priority);
        }

        if (siegeEvent != null &&
            initiatingParty.Army != null &&
            ReferenceEquals(initiatingParty.Army.LeaderParty, initiatingParty))
        {
            foreach (var involvedParty in siegeEvent.GetSiegeEventSide(BattleSideEnum.Defender)
                         .GetInvolvedPartiesForEventType())
            {
                if (ReferenceEquals(involvedParty, initiatingParty.Party)) continue;
                AddSiegeAmbushPriorityTroops(involvedParty.MemberRoster, priority);
            }
        }

        return priority;
    }

    private static void AddSiegeAmbushPriorityTroops(
        TroopRoster roster,
        FlattenedTroopRoster priority)
    {
        if (roster == null) return;

        foreach (var element in roster.GetTroopRoster())
        {
            var character = element.Character;
            if (character != null && (character.IsHero || character.HasMount()))
                priority.Add(element);
        }
    }

    private Dictionary<int, int> BuildAmbushSupplyOrders(MapEventSide defenderSide)
    {
        var supplyOrders = new Dictionary<int, int>();
        var readyTroops = defenderSide?._readyTroopsPriorityList;
        if (readyTroops == null || readyTroops.Count == 0)
            return supplyOrders;

        var partyIndices = new Dictionary<MapEventParty, int>();
        for (int i = 0; i < defenderSide.Parties.Count; i++)
            partyIndices[defenderSide.Parties[i]] = i;

        var ordered = readyTroops
            .OrderByDescending(item => item.Item3)
            .ThenBy(item => partyIndices.TryGetValue(item.Item2, out var index) ? index : int.MaxValue)
            .ThenBy(item => item.Item1.Descriptor.UniqueSeed)
            .ToList();

        int nextOrder = 1;
        foreach (var party in defenderSide.Parties)
        {
            if (!TryGetPlayerCharacterId(party, out var characterId)) continue;

            foreach (var item in ordered)
            {
                if (!ReferenceEquals(item.Item2, party) ||
                    !objectManager.TryGetId(item.Item1.Troop, out var troopId) ||
                    !string.Equals(troopId, characterId, StringComparison.Ordinal) ||
                    supplyOrders.ContainsKey(item.Item1.Descriptor.UniqueSeed))
                {
                    continue;
                }

                supplyOrders[item.Item1.Descriptor.UniqueSeed] = nextOrder++;
                break;
            }
        }

        foreach (var item in ordered)
        {
            int seed = item.Item1.Descriptor.UniqueSeed;
            if (!supplyOrders.ContainsKey(seed))
                supplyOrders[seed] = nextOrder++;
        }

        return supplyOrders;
    }

    private bool TryGetPlayerCharacterId(MapEventParty party, out string characterId)
    {
        characterId = null;
        var mobileParty = party.Party?.MobileParty;
        if (mobileParty == null || !objectManager.TryGetId(mobileParty, out var mobilePartyId))
            return false;

        foreach (var player in playerManager.Players)
        {
            if (!string.Equals(player.MobilePartyId, mobilePartyId, StringComparison.Ordinal) ||
                string.IsNullOrEmpty(player.CharacterObjectId))
            {
                continue;
            }

            characterId = player.CharacterObjectId;
            return true;
        }

        return false;
    }

    private void PlacePlayerHeroFirstInReserve(MapEventParty party, List<TroopReserveEntry> entries)
    {
        var mobileParty = party.Party?.MobileParty;
        if (mobileParty == null || !objectManager.TryGetId(mobileParty, out var mobilePartyId)) return;

        string characterId = null;
        foreach (var player in playerManager.Players)
        {
            if (player.MobilePartyId != mobilePartyId) continue;
            characterId = player.CharacterObjectId;
            break;
        }
        if (string.IsNullOrEmpty(characterId)) return;

        int heroIndex = entries.FindIndex(entry => entry.CharacterId == characterId);
        if (heroIndex <= 0) return;

        var hero = entries[heroIndex];
        entries.RemoveAt(heroIndex);
        entries.Insert(0, hero);
    }

    /// <summary>
    /// The controller that owns a party's reserve, or null if no present player does (so the host fields it).
    /// A party's own player wins. An AI party (no own player) in a player-led army falls to that army leader on land; when
    /// <paramref name="atSea"/>, it falls to the host, which fields every AI party of a naval side on the ally team.
    /// An owner in <paramref name="absentControllers"/> (dropped from the battle, not yet returned) resolves
    /// to null: its parties fall to the host until it re-enters, at which point the caller re-issues both
    /// scopes (the returner's grant and the host's shrunk refresh).
    /// </summary>
    internal static string ResolveOwningController(string partyOwnerController, string armyLeaderController,
        IReadOnlyCollection<string> absentControllers = null, bool atSea = false)
    {
        if (atSea) armyLeaderController = null;

        var owner = partyOwnerController ?? armyLeaderController;
        if (owner != null && absentControllers != null && absentControllers.Contains(owner))
            return null;
        return owner;
    }

    /// <summary>
    /// Whether <paramref name="requesterController"/> fields the party: it is the owning controller, or — when
    /// no player owns it — the requester is the host.
    /// </summary>
    internal static bool IsOwnedByRequester(string owningController, string requesterController, bool requesterIsHost)
        => owningController != null ? owningController == requesterController : requesterIsHost;

    private bool TryGetOwningPlayer(MapEventParty party, IReadOnlyCollection<string> absentControllers,
        IReadOnlyCollection<string> presentControllers, out string controllerId)
    {
        controllerId = null;
        var mobileParty = party.Party?.MobileParty;
        return mobileParty != null && TryGetPlayerController(mobileParty, absentControllers,
            presentControllers, out controllerId);
    }

    // The controller of the player who LEADS this party's army, if the army's leader party is a player's. Null
    // when the party is not in an army, or the army is led by an AI lord.
    private bool TryGetArmyLeaderPlayer(MapEventParty party, IReadOnlyCollection<string> absentControllers,
        IReadOnlyCollection<string> presentControllers, out string controllerId)
    {
        controllerId = null;
        var leaderMobileParty = party.Party?.MobileParty?.Army?.LeaderParty;
        return leaderMobileParty != null && TryGetPlayerController(leaderMobileParty, absentControllers,
            presentControllers, out controllerId);
    }

    // Present battle members win. An absent member is retained only so ResolveOwningController can hand its
    // party to the host; unrelated stale/offline registrations do not own reserves.
    private bool TryGetPlayerController(MobileParty mobileParty, IReadOnlyCollection<string> absentControllers,
        IReadOnlyCollection<string> presentControllers, out string controllerId)
    {
        controllerId = null;
        if (!objectManager.TryGetId(mobileParty, out var mobilePartyId))
            return false;

        controllerId = ResolvePlayerController(playerManager.Players, mobilePartyId,
            presentControllers, absentControllers);
        return controllerId != null;
    }

    internal static string ResolvePlayerController(IEnumerable<Player> players, string mobilePartyId,
        IReadOnlyCollection<string> presentControllers = null,
        IReadOnlyCollection<string> absentControllers = null)
    {
        string registeredController = null;
        string absentController = null;
        foreach (var player in players)
        {
            if (player.MobilePartyId != mobilePartyId) continue;
            if (presentControllers?.Contains(player.ControllerId) == true) return player.ControllerId;
            if (registeredController == null) registeredController = player.ControllerId;
            if (absentController == null && absentControllers?.Contains(player.ControllerId) == true)
                absentController = player.ControllerId;
        }

        return absentController ?? (presentControllers == null ? registeredController : null);
    }

    private bool IsPartyRegisteredToController(MapEventParty party, string controllerId)
    {
        var mobileParty = party.Party?.MobileParty;
        if (mobileParty == null || !objectManager.TryGetId(mobileParty, out var mobilePartyId))
            return false;

        return IsPartyRegisteredToController(playerManager.Players, mobilePartyId, controllerId);
    }

    internal static bool IsPartyRegisteredToController(IEnumerable<Player> players, string mobilePartyId,
        string controllerId)
    {
        return players.Any(player => player.ControllerId == controllerId && player.MobilePartyId == mobilePartyId);
    }

    private static IEnumerable<MapEventParty> EnumerateParties(MapEvent mapEvent)
    {
        foreach (var party in mapEvent.AttackerSide.Parties)
            yield return party;
        foreach (var party in mapEvent.DefenderSide.Parties)
            yield return party;
    }
}
