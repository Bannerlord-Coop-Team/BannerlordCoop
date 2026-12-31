using Common;
using Common.Logging;
using Coop.Api.Messaging;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.MapEvents.TroopSupply.Messages;
using GameInterface.Services.ObjectManager;
using Missions.Messages;
using Serilog;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

/// <summary>
/// Fields missing troops from newly-owned reserve parties after a server refresh, then registers,
/// broadcasts and attributes them, and orders the formations they join.
/// </summary>
public interface IReinforcementFielder : IDisposable
{
    /// <summary>Queue a snapshot before this host receives newly-owned parties.</summary>
    void PrepareForReserveOwnershipExpansion();

    /// <summary>Record the end of this peer's initial agent replay.</summary>
    void OnAgentReplayReceived(string controllerId);

    bool HasAgentReplay(string controllerId);

    /// <summary>[Game thread] Field queued reserves as battle capacity becomes available.</summary>
    void Tick();

    /// <summary>[Game thread] Exclude late replays and snapshot the remaining troops for hull selection.</summary>
    List<CoopAgentOrigin> GetRecoveryReserve(BattleSideEnum side);

    /// <summary>[Game thread] Number of troops still waiting for recovery on this side.</summary>
    int RecoveryReserveCount(BattleSideEnum side);

    /// <summary>[Game thread] Commit a recovered troop once its hull accepts it or a replay accounts for it.</summary>
    void CompleteRecovery(CoopAgentOrigin origin);
}

/// <inheritdoc cref="IReinforcementFielder"/>
public class ReinforcementFielder : IReinforcementFielder
{
    private static readonly ILogger Logger = LogManager.GetLogger<ReinforcementFielder>();

    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;
    private readonly ICoopMissionComponent coopMissionComponent;
    private readonly IBattleSession session;
    private readonly IBattleDeploymentCoordinator deployment;
    private readonly IAgentFormationAssigner formationAssigner;
    private readonly ICasualtyAttributionMap casualties;
    private readonly IBattleAgentBudget agentBudget;
    private readonly IBattleTeamResolver teamResolver;
    private readonly Func<IEnumerable<(BattleAgentSpawnData Spawn, bool Dead)>> pendingPuppets;

    /// <summary>Reserve state captured before the promoted host requests its expanded ownership.</summary>
    private sealed class MigrationReserveSnapshot
    {
        public readonly int DefenderRevision;
        public readonly int AttackerRevision;
        public readonly HashSet<string> KnownPartyIds;

        public MigrationReserveSnapshot(int defenderRevision, int attackerRevision, HashSet<string> knownPartyIds)
        {
            DefenderRevision = defenderRevision;
            AttackerRevision = attackerRevision;
            KnownPartyIds = knownPartyIds;
        }
    }

    private MigrationReserveSnapshot pendingMigration;
    private readonly HashSet<string> replayedControllers = new();
    private long? checkedReturningRevision;
    private readonly (string PartyId, int Index)[] recoveryCursors = new (string, int)[2];

    public ReinforcementFielder(
        IMessageBroker messageBroker,
        IObjectManager objectManager,
        ICoopMissionComponent coopMissionComponent,
        IBattleSession session,
        IBattleDeploymentCoordinator deployment,
        IAgentFormationAssigner formationAssigner,
        ICasualtyAttributionMap casualties,
        IBattleAgentBudget agentBudget,
        IBattleTeamResolver teamResolver,
        Func<IEnumerable<(BattleAgentSpawnData Spawn, bool Dead)>> pendingPuppets)
    {
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;
        this.coopMissionComponent = coopMissionComponent;
        this.session = session;
        this.deployment = deployment;
        this.formationAssigner = formationAssigner;
        this.casualties = casualties;
        this.agentBudget = agentBudget;
        this.teamResolver = teamResolver;
        this.pendingPuppets = pendingPuppets;

        messageBroker.Subscribe<BattleHostMigrated>(Handle_BattleHostMigrated);
        messageBroker.Subscribe<NetworkBattleReserveOwnershipExpanded>(Handle_ReserveOwnershipExpanded);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<BattleHostMigrated>(Handle_BattleHostMigrated);
        messageBroker.Unsubscribe<NetworkBattleReserveOwnershipExpanded>(Handle_ReserveOwnershipExpanded);
    }

    // Run behind the spawn batches even when the host assignment has not arrived yet.
    public void OnAgentReplayReceived(string controllerId)
        => GameThread.RunSafe(() => replayedControllers.Add(controllerId));

    public bool HasAgentReplay(string controllerId) => replayedControllers.Contains(controllerId);

    public void Tick()
    {
        if (Mission.Current?.GetMissionBehavior<Missions.Hideouts.CoopHideoutMissionLogic>() != null) return;
        if (Mission.Current == null) return;

        try
        {
            if (!deployment.IsCommitted) return;

            if (session.IsLocalHost)
            {
                // Claim newly adopted parties first. A late army party may already be in the promotion snapshot.
                TryQueueMigrationReserves();
                if (pendingMigration == null) QueueReturningReserve();
            }
            else if (checkedReturningRevision.HasValue || replayedControllers.Contains(session.HostControllerId))
            {
                QueueReturningReserve();
            }
            FieldRecoveryReserves();
        }
        catch (Exception e)
        {
            Logger.Error(e, "[BattleSync] Failed to field battle reserves");
        }
    }

    // A retained hero can leave the returner with no local initial spawn. With no native casualties
    // possible, its first wave can never open. Use the same live capacity limits as migration recovery.
    private void QueueReturningReserve()
    {
        // A late army party can join a returning leader. Check again once both side quotas have updated.
        var handler = Mission.Current.GetMissionBehavior<CoopBattleMissionSpawnHandler>();
        if (handler == null || checkedReturningRevision == handler.AppliedAllocationRevision) return;
        checkedReturningRevision = handler.AppliedAllocationRevision;

        var logic = Mission.Current.GetMissionBehavior<DefaultBattleMissionAgentSpawnLogic>();
        if (logic == null || logic.PlayerSide == BattleSideEnum.None) return;
        var side = logic.PlayerSide;
        if (!TryGetSuppliers(out var defenderSupplier, out var attackerSupplier)) return;
        var supplier = side == BattleSideEnum.Attacker ? attackerSupplier : defenderSupplier;
        if (supplier.PlayerPartyId == null) return;
        var phase = logic.GetActivePhaseForSide(side);
        if (!NeedsReturningReserve(logic.SpawnSettings.ReinforcementTroopsSpawnMethod, phase,
            supplier.WasPlayerHeroSupplied())) return;

        handler.PrepareReturningReserve(side);
        // Only the unsupplied tail is claimed, with no per-character limit.
        var noCharacterLimits = new Dictionary<string, int>();
        var noFieldedSeeds = new HashSet<int>();
        foreach (var (partyId, remaining) in supplier.GetRemainingByParty())
        {
            if (remaining == 0 || supplier.TryPeekRecovery(partyId, out _)) continue;
            supplier.ClaimRecoveryTroops(partyId, noCharacterLimits,
                seed => casualties.WasRemoved(partyId, seed), noFieldedSeeds);
        }
        handler.ReconcileReturningReserve(side);
    }

    // The promotion message precedes the request for the successor's expanded reserve. Snapshot the two
    // supplier revisions and known parties so Tick can wait for both replies and identify only newly-owned
    // parties; ordinary reserve resends and initial reserves never enter the recovery path.
    private void Handle_BattleHostMigrated(MessagePayload<BattleHostMigrated> payload)
    {
        if (payload.What.MapEventId != session.InstanceId) return;
        if (!session.IsLocalHost) return;
        PrepareForReserveOwnershipExpansion();
    }

    private void Handle_ReserveOwnershipExpanded(MessagePayload<NetworkBattleReserveOwnershipExpanded> payload)
    {
        if (payload.What.MapEventId != session.InstanceId) return;
        PrepareForReserveOwnershipExpansion();
    }

    public void PrepareForReserveOwnershipExpansion()
    {
        // Keep this snapshot ordered with reserve replacements already queued on the game thread.
        GameThread.RunSafe(CaptureReserveOwnership);
    }

    private void CaptureReserveOwnership()
    {
        if (!TryGetSuppliers(out var defenderSupplier, out var attackerSupplier)) return;

        var knownPartyIds = new HashSet<string>();
        AddPartyIds(defenderSupplier, knownPartyIds);
        AddPartyIds(attackerSupplier, knownPartyIds);

        var snapshot = new MigrationReserveSnapshot(
            defenderSupplier.ReserveRevision,
            attackerSupplier.ReserveRevision,
            knownPartyIds);

        // A promotion and the server's expansion signal can describe the same refresh.
        pendingMigration ??= snapshot;
    }

    private static void AddPartyIds(CoopTroopSupplier supplier, HashSet<string> partyIds)
    {
        foreach (var (partyId, _) in supplier.GetRemainingByParty())
            partyIds.Add(partyId);
    }

    // Wait for both reserve replies. Adoption precedes this scan, but buffered replays may still be draining.
    private void TryQueueMigrationReserves()
    {
        var snapshot = pendingMigration;
        if (snapshot == null) return;
        if (!TryGetSuppliers(out var defenderSupplier, out var attackerSupplier)) return;
        if (defenderSupplier.ReserveRevision <= snapshot.DefenderRevision) return;
        if (attackerSupplier.ReserveRevision <= snapshot.AttackerRevision) return;

        pendingMigration = null;

        int queuedParties = QueueMissingParties(defenderSupplier, snapshot.KnownPartyIds);
        queuedParties += QueueMissingParties(attackerSupplier, snapshot.KnownPartyIds);

        Logger.Information("[BattleSync] Migration reserve refresh queued {Count} party/parties", queuedParties);
    }

    private int QueueMissingParties(CoopTroopSupplier supplier, HashSet<string> knownPartyIds)
    {
        int queued = 0;
        foreach (var (partyId, serverRemaining) in supplier.GetRemainingByParty())
        {
            if (knownPartyIds.Contains(partyId)) continue;
            if (supplier.TryPeekRecovery(partyId, out _)) continue;

            if (ClaimMissingTroops(supplier, partyId, serverRemaining) > 0) queued++;
        }
        return queued;
    }

    private int ClaimMissingTroops(CoopTroopSupplier supplier, string partyId, int serverRemaining)
    {
        if (!objectManager.TryGetObjectWithLogging<MapEventParty>(partyId, out var mapEventParty)) return 0;

        var (neededByCharacter, unavailableSeeds, activeRosterSeeds, liveAgents) =
            CountMissingTroops(partyId, FieldedTroops(), ReadRoster());
        int count = supplier.ClaimRecoveryTroops(partyId, neededByCharacter,
            seed => unavailableSeeds.Contains(seed) || casualties.WasRemoved(partyId, seed), activeRosterSeeds);
        if (count > 0)
            Logger.Information("[BattleSync] Migration reserve party {Party}: roster active={Roster}, locally present={Live}, queued={Queued}, server remaining={Remaining}",
                partyId, activeRosterSeeds.Count, liveAgents, count, serverRemaining);
        return count;

        IEnumerable<(int Seed, string CharacterId, bool Active)> ReadRoster()
        {
            if (mapEventParty._roster == null)
            {
                Logger.Warning("[BattleSync] Migration reserve party {Party} has no flattened roster. Only its waiting troops can be recovered", partyId);
                yield break;
            }

            foreach (var element in mapEventParty._roster)
            {
                if (element.Troop == null || !objectManager.TryGetId(element.Troop, out var characterId)) continue;
                yield return (element.Descriptor.UniqueSeed, characterId,
                    !element.IsKilled && !element.IsWounded && !element.IsRouted);
            }
        }
    }

    internal static (Dictionary<string, int> NeededByCharacter, HashSet<int> UnavailableSeeds,
        HashSet<int> ActiveRosterSeeds, int LiveAgents)
        CountMissingTroops(string partyId, IEnumerable<CasualtyAttribution> fielded,
            IEnumerable<(int Seed, string CharacterId, bool Active)> roster)
    {
        int liveAgents = 0;
        var unavailableSeeds = new HashSet<int>();
        var liveByCharacter = new Dictionary<string, int>();
        foreach (var troop in fielded)
        {
            // A buffered replay and a newer snapshot can both describe the same troop.
            if (troop.MapEventPartyId != partyId || !unavailableSeeds.Add(troop.TroopSeed)) continue;
            // A pending death has no character id. Its seed is taken but it is no longer alive.
            if (troop.TroopCharacterId == null) continue;
            Increment(liveByCharacter, troop.TroopCharacterId);
            liveAgents++;
        }

        var activeByCharacter = new Dictionary<string, int>();
        var activeRosterSeeds = new HashSet<int>();
        foreach (var (seed, characterId, active) in roster)
        {
            if (!active)
            {
                unavailableSeeds.Add(seed);
                // Zero excludes a known character with no survivors. An absent character has no limit.
                if (!activeByCharacter.ContainsKey(characterId)) activeByCharacter[characterId] = 0;
                continue;
            }

            activeRosterSeeds.Add(seed);
            Increment(activeByCharacter, characterId);
        }

        // Mission setup can replace every roster seed after the reserve was built. Character counts
        // still limit how many waiting troops can join the field.
        return (CalculateMissingByCharacter(activeByCharacter, liveByCharacter), unavailableSeeds, activeRosterSeeds, liveAgents);
    }

    private static void Increment(Dictionary<string, int> counts, string key)
        => counts[key] = counts.TryGetValue(key, out var current) ? current + 1 : 1;

    /// <summary>How many living roster troops are absent locally, grouped by character.</summary>
    public static Dictionary<string, int> CalculateMissingByCharacter(
        IReadOnlyDictionary<string, int> activeRoster,
        IReadOnlyDictionary<string, int> liveAgents)
    {
        var missing = new Dictionary<string, int>();
        foreach (var pair in activeRoster)
        {
            liveAgents.TryGetValue(pair.Key, out var live);
            missing[pair.Key] = Math.Max(0, pair.Value - live);
        }
        return missing;
    }

    private bool TryGetSuppliers(out CoopTroopSupplier defenderSupplier, out CoopTroopSupplier attackerSupplier)
    {
        defenderSupplier = CoopTroopSupplierRegistry.GetSupplier(session.InstanceId, BattleSideEnum.Defender);
        attackerSupplier = CoopTroopSupplierRegistry.GetSupplier(session.InstanceId, BattleSideEnum.Attacker);
        return defenderSupplier != null && attackerSupplier != null;
    }

    private void FieldRecoveryReserves()
    {
        if (RecoveryReserveCount(BattleSideEnum.Defender) == 0 && RecoveryReserveCount(BattleSideEnum.Attacker) == 0) return;

        var mission = Mission.Current;
        var spawnLogic = mission.GetMissionBehavior<DefaultBattleMissionAgentSpawnLogic>();
        if (spawnLogic == null || !TryGetSuppliers(out var defenderSupplier, out var attackerSupplier)) return;
        int battleSize = defenderSupplier.BattleSize;
        if (battleSize <= 0 || battleSize != attackerSupplier.BattleSize) return;

        var settings = spawnLogic.SpawnSettings;
        var targets = RecoveryTargets.Calculate(
            defenderSupplier.SideTotalTroops,
            attackerSupplier.SideTotalTroops,
            battleSize,
            settings.MaximumBattleSideRatio,
            settings.DefenderAdvantageFactor);
        int defenderOwnedTarget = defenderSupplier.OwnedShareOf(targets.Defenders);
        int attackerOwnedTarget = attackerSupplier.OwnedShareOf(targets.Attackers);

        var (activeDefenders, activeAttackers, activeOwnedDefenders, activeOwnedAttackers, buffered) =
            CountFieldedHumans(ActiveHumans(), pendingPuppets(),
                id => coopMissionComponent.AgentRegistry.TryGetAgentInfo(id, out _),
                (side, partyId) => (side == BattleSideEnum.Defender ? defenderSupplier : attackerSupplier).ContainsParty(partyId));
        // One room serves both sides: the side targets sum to at most battleSize, so it only limits a side whose opponent is over target.
        int battleSizeRoom = agentBudget.RemainingBattleSizeSlots(mission, battleSize) - buffered;
        var joinedFormations = new Dictionary<Formation, bool>();
        int defenderAvailable = AvailableRecoverySlots(
            defenderOwnedTarget, activeOwnedDefenders, targets.Defenders, activeDefenders, battleSizeRoom);
        int attackerAvailable = AvailableRecoverySlots(
            attackerOwnedTarget, activeOwnedAttackers, targets.Attackers, activeAttackers, battleSizeRoom);
        int spawned = FieldRecoverySide(BattleSideEnum.Defender, defenderAvailable, joinedFormations,
            spawnLogic.GetSpawnHorses(BattleSideEnum.Defender));
        spawned += FieldRecoverySide(BattleSideEnum.Attacker, attackerAvailable, joinedFormations,
            spawnLogic.GetSpawnHorses(BattleSideEnum.Attacker));

        if (spawned == 0)
            return;

        var actionCounts = ChargeFormations(joinedFormations);
        Logger.Information("[BattleSync] Fielded {Count} reserve troop(s) toward owned targets Defender={Def}, Attacker={Atk}; " +
            "formations delegated={Delegated}, keptPlayerOrders={Kept}, keptAllyOrders={KeptAlly}, chargedNew={ChargedNew}",
            spawned, defenderOwnedTarget, attackerOwnedTarget,
            actionCounts[(int)JoinedFormationAction.DelegateAndCharge],
            actionCounts[(int)JoinedFormationAction.KeepPlayerOrder],
            actionCounts[(int)JoinedFormationAction.KeepAllyOrder],
            actionCounts[(int)JoinedFormationAction.ChargeWithoutDelegating]);

        IEnumerable<(BattleSideEnum Side, string PartyId)> ActiveHumans()
        {
            foreach (var agent in mission.Agents)
            {
                if (agent == null || !agent.IsActive() || !agent.IsHuman) continue;
                yield return (agent.Team?.Side ?? BattleSideEnum.None, (agent.Origin as CoopAgentOrigin)?.MapEventPartyId);
            }
        }
    }

    // The host can still control a returner's earlier troops. They occupy the returner's share even
    // while an ally's deployment is hidden and the side appears to have room.
    internal static (int Defenders, int Attackers, int OwnedDefenders, int OwnedAttackers, int Buffered) CountFieldedHumans(
        IEnumerable<(BattleSideEnum Side, string PartyId)> activeHumans,
        IEnumerable<(BattleAgentSpawnData Spawn, bool Dead)> pending, Func<Guid, bool> isRegistered,
        Func<BattleSideEnum, string, bool> ownsParty)
    {
        int defenders = 0, attackers = 0, ownedDefenders = 0, ownedAttackers = 0;
        foreach (var (side, partyId) in activeHumans)
            Count(side, partyId);

        // Leave room for the next drain. Retransmits and records already registered need no extra slot.
        HashSet<Guid> buffered = null;
        foreach (var (spawn, dead) in pending)
        {
            if (dead || isRegistered(spawn.AgentId)) continue;
            buffered ??= new HashSet<Guid>();
            if (buffered.Add(spawn.AgentId)) Count(spawn.Side, spawn.MapEventPartyId);
        }
        return (defenders, attackers, ownedDefenders, ownedAttackers, buffered?.Count ?? 0);

        void Count(BattleSideEnum side, string partyId)
        {
            if (side == BattleSideEnum.Defender)
            {
                defenders++;
                if (ownsParty(side, partyId)) ownedDefenders++;
            }
            else if (side == BattleSideEnum.Attacker)
            {
                attackers++;
                if (ownsParty(side, partyId)) ownedAttackers++;
            }
        }
    }

    internal static bool NeedsReturningReserve(MissionSpawnSettings.ReinforcementSpawnMethod method,
        MissionSpawnPhase phase, bool playerHeroSupplied)
        => method == MissionSpawnSettings.ReinforcementSpawnMethod.Wave
            && playerHeroSupplied
            && phase.InitialSpawnNumber == 0
            && phase.InitialSpawnedNumber == 0
            && phase.RemainingSpawnNumber > 0;

    // Fills up to the tightest of the owner's target, the side's target and the battle size left by active humans.
    internal static int AvailableRecoverySlots(int ownedTarget, int activeOwned, int sideTarget, int activeSide,
        int battleSizeRoom)
        => Math.Max(0, Math.Min(battleSizeRoom, Math.Min(ownedTarget - activeOwned, sideTarget - activeSide)));

    // Round-robin by party so every missing army party gets represented before one large reserve consumes the
    // whole side's active allocation. Exhausted parties leave the queue; the rest refill future casualty slots.
    // joinedFormations maps each formation this batch reached to whether it was empty before the batch.
    // sideSpawnsHorses is the side's native spawn setting: a siege assault spawns everyone on foot (#4650).
    internal int FieldRecoverySide(BattleSideEnum side, int available, Dictionary<Formation, bool> joinedFormations,
        bool sideSpawnsHorses)
    {
        if (available <= 0) return 0;

        var supplier = CoopTroopSupplierRegistry.GetSupplier(session.InstanceId, side);
        if (supplier == null) return 0;
        var mainTeam = BattleTeams.Resolve(side);
        if (mainTeam == null) return 0;

        // Follow the next party across refreshes. Fall back to its slot if that party left.
        var parties = supplier.GetRecoveryPartyIds();
        var cursor = recoveryCursors[(int)side];
        int index = parties.IndexOf(cursor.PartyId);
        if (index < 0) index = cursor.Index;
        int spawned = 0;
        // Scan once on the first recovery. Each seed leaves the queue before spawning, so this batch can't repeat it.
        HashSet<(string PartyId, int TroopSeed)> fielded = null;
        while (TryNextRecovery(supplier, parties, ref index, out var partyId, out var origin))
        {
            // Keep the cursor on the next non-empty party, even after the last slot was filled.
            if (available <= 0 || !agentBudget.HasCapacityFor(Mission.Current, SlotsForOrigin(origin, sideSpawnsHorses)))
            {
                recoveryCursors[(int)side] = (partyId, index);
                return spawned;
            }

            // A failed spawn loses this troop, but cannot block the side on the next tick.
            supplier.CompleteRecovery(origin);
            index++;

            fielded ??= FieldedSeeds();
            if (WasAlreadyFielded(partyId, origin.UniqueSeed, fielded))
            {
                Logger.Information("[BattleSync] Skipped recovery seed {Seed} for party {Party}, already fielded",
                    origin.UniqueSeed, partyId);
                continue;
            }

            try
            {
                var team = teamResolver.ResolveReinforcementTeam(mainTeam, origin);
                var agent = SpawnReinforcementTroop(Mission.Current, mainTeam, team, origin, sideSpawnsHorses);
                var formation = agent?.Formation;
                if (formation != null)
                    RecordJoinedFormation(joinedFormations, formation, formation.CountOfUnits);
                spawned++;
                available--;
            }
            catch (Exception e)
            {
                Logger.Error(e, "[BattleSync] Failed to spawn recovery seed {Seed} for party {Party}",
                    origin.UniqueSeed, partyId);
                // Stop this batch. The next pass saves the cursor and returns.
                available = 0;
            }
        }
        recoveryCursors[(int)side] = default;
        return spawned;
    }

    private static bool TryNextRecovery(CoopTroopSupplier supplier, List<string> parties, ref int index,
        out string partyId, out CoopAgentOrigin origin)
    {
        while (parties.Count > 0)
        {
            if (index >= parties.Count) index = 0;
            partyId = parties[index];
            if (supplier.TryPeekRecovery(partyId, out origin)) return true;
            parties.RemoveAt(index);
        }
        partyId = null;
        origin = null;
        return false;
    }

    public int RecoveryReserveCount(BattleSideEnum side)
        => CoopTroopSupplierRegistry.GetSupplier(session.InstanceId, side)?.RecoveryReserveCount ?? 0;

    public List<CoopAgentOrigin> GetRecoveryReserve(BattleSideEnum side)
    {
        var supplier = CoopTroopSupplierRegistry.GetSupplier(session.InstanceId, side);
        var origins = supplier?.GetPendingRecovery() ?? new List<CoopAgentOrigin>();
        RemoveLateReplayed(origins);
        return origins;
    }

    public void CompleteRecovery(CoopAgentOrigin origin) => origin.CompleteRecovery();

    // Check the whole batch in one registry pass and commit late replays before offering the rest to hulls.
    internal void RemoveLateReplayed(List<CoopAgentOrigin> origins)
    {
        if (origins.Count == 0) return;

        var fielded = FieldedSeeds();
        origins.RemoveAll(origin =>
        {
            if (!WasAlreadyFielded(origin.MapEventPartyId, origin.UniqueSeed, fielded)) return false;
            CompleteRecovery(origin);
            return true;
        });
    }

    // Only the first add records, right after it, so a count of 1 means the formation was empty before the
    // batch. The host's own hero counts as a unit.
    internal static void RecordJoinedFormation(
        Dictionary<Formation, bool> joinedFormations, Formation formation, int countAfterAdd)
    {
        if (!joinedFormations.ContainsKey(formation))
            joinedFormations.Add(formation, countAfterAdd <= 1);
    }

    private HashSet<(string PartyId, int TroopSeed)> FieldedSeeds()
    {
        var fielded = new HashSet<(string PartyId, int TroopSeed)>();
        foreach (var troop in FieldedTroops())
            fielded.Add((troop.MapEventPartyId, troop.TroopSeed));
        return fielded;
    }

    // A late replay can also have died or routed while the recovery queue waited for space.
    private bool WasAlreadyFielded(string partyId, int troopSeed, HashSet<(string PartyId, int TroopSeed)> fielded)
        => casualties.WasRemoved(partyId, troopSeed) || fielded.Contains((partyId, troopSeed));

    // A peer already fielded the troop even if our per-tick drain or render limit delayed its puppet.
    private IEnumerable<CasualtyAttribution> FieldedTroops()
    {
        foreach (var controllerId in coopMissionComponent.AgentRegistry.GetControllerIds())
        {
            foreach (var info in coopMissionComponent.AgentRegistry.GetAgents(controllerId))
            {
                if (info.Agent == null || info.Agent.IsMount || !info.Agent.IsActive()) continue;
                yield return casualties.GetOrDefault(info.AgentId);
            }
        }

        // A pending death still rules out its seed but must not count against the living roster.
        foreach (var (spawn, dead) in pendingPuppets())
            yield return new CasualtyAttribution(spawn.MapEventPartyId, spawn.TroopSeed, dead ? null : spawn.CharacterId);
    }

    /// <summary>Joint active troop targets using the same battle-size allocation as native Init.</summary>
    public readonly struct RecoveryTargets
    {
        public readonly int Defenders;
        public readonly int Attackers;

        public RecoveryTargets(int defenders, int attackers)
        {
            Defenders = defenders;
            Attackers = attackers;
        }

        public static RecoveryTargets Calculate(int defenderTotal, int attackerTotal, int battleSize,
            float maximumSideRatio, float defenderAdvantageFactor)
        {
            int combined = defenderTotal + attackerTotal;
            if (combined <= 0 || battleSize <= 0)
                return new RecoveryTargets(0, 0);

            float defenderRatio = (float)defenderTotal / combined;
            float attackerRatio = (float)attackerTotal / combined;
            defenderRatio = Math.Min(maximumSideRatio, defenderRatio * defenderAdvantageFactor);
            attackerRatio = 1f - defenderRatio;

            bool defenderIsLarger = defenderRatio >= attackerRatio;
            if (defenderIsLarger && defenderRatio > maximumSideRatio)
            {
                defenderRatio = maximumSideRatio;
                attackerRatio = 1f - maximumSideRatio;
            }
            else if (!defenderIsLarger && attackerRatio > maximumSideRatio)
            {
                attackerRatio = maximumSideRatio;
                defenderRatio = 1f - maximumSideRatio;
            }

            int defenderTarget;
            int attackerTarget;
            if (defenderRatio < attackerRatio)
            {
                defenderTarget = Math.Min((int)Math.Ceiling(defenderRatio * battleSize), defenderTotal);
                attackerTarget = Math.Min(battleSize - defenderTarget, attackerTotal);
            }
            else
            {
                attackerTarget = Math.Min((int)Math.Ceiling(attackerRatio * battleSize), attackerTotal);
                defenderTarget = Math.Min(battleSize - attackerTarget, defenderTotal);
            }

            return new RecoveryTargets(defenderTarget, attackerTarget);
        }
    }

    // BR-110: render slots a reinforcement origin consumes when spawned — a mounted troop spawns a rider and a
    // horse (2), everyone else 1. The shared budget reads the same equipment SpawnReinforcementTroop spawns
    // from; a null origin keeps its historical rider-only cost (call sites never pass one). A side that spawns
    // no horses spawns the rider alone, as MissionSpawnCapacityPatch charges the native drip.
    private int SlotsForOrigin(CoopAgentOrigin origin, bool sideSpawnsHorses)
    {
        if (origin == null || !sideSpawnsHorses) return 1;

        return agentBudget.SlotsForOrigin(origin);
    }

    /// <summary>What a fielding batch does with a formation its troops joined.</summary>
    internal enum JoinedFormationAction
    {
        DelegateAndCharge,
        ChargeWithoutDelegating,
        KeepPlayerOrder,
        KeepAllyOrder,
    }

    /// <summary>Which team a joined formation is on, seen from the local player.</summary>
    internal enum JoinedTeam
    {
        Player,
        PlayerAlly,
        Other,
    }

    // The host fields its own and its army's troops on its PlayerTeam, where it is usually the general.
    // Delegating those formations turns Delegate Command on for every batch, and native BeforeSetOrder only turns
    // it off again until the next batch, so a formation the player commands keeps its order.
    internal static JoinedFormationAction ClassifyJoinedFormation(
        JoinedTeam team, bool localCommanderActive, bool isAIControlled, bool wasEmptyBeforeBatch)
    {
        // The ally team's AI already orders an occupied formation, so a Charge every batch would override it; an empty
        // one's first troops still need an order.
        if (team == JoinedTeam.PlayerAlly && !wasEmptyBeforeBatch)
            return JoinedFormationAction.KeepAllyOrder;
        if (team != JoinedTeam.Player || !localCommanderActive || isAIControlled)
            return JoinedFormationAction.DelegateAndCharge;

        return wasEmptyBeforeBatch
            ? JoinedFormationAction.ChargeWithoutDelegating
            : JoinedFormationAction.KeepPlayerOrder;
    }

    // SetControlledByAI alone leaves a formation idle without an active behavior, so it always comes with a
    // Charge. A player formation that was empty only gets the Charge so its new troops engage.
    internal static JoinedFormationAction ApplyJoinedFormation(
        Formation formation, JoinedTeam team, bool localCommanderActive, bool wasEmptyBeforeBatch)
    {
        var action = ClassifyJoinedFormation(team, localCommanderActive, formation.IsAIControlled, wasEmptyBeforeBatch);
        if (action == JoinedFormationAction.DelegateAndCharge)
            formation.SetControlledByAI(true);
        if (action is JoinedFormationAction.DelegateAndCharge or JoinedFormationAction.ChargeWithoutDelegating)
            formation.SetMovementOrder(MovementOrder.MovementOrderCharge);
        return action;
    }

    // Both flags are true only when PlayerAllyTeam is stale and equals PlayerTeam: an occupied formation then keeps the
    // ally team's order and an empty one follows the player team's rules.
    internal static JoinedTeam ResolveJoinedTeam(bool onPlayerTeam, bool onPlayerAllyTeam, bool wasEmptyBeforeBatch)
    {
        if (onPlayerTeam && onPlayerAllyTeam)
            return wasEmptyBeforeBatch ? JoinedTeam.Player : JoinedTeam.PlayerAlly;
        if (onPlayerAllyTeam)
            return JoinedTeam.PlayerAlly;
        if (onPlayerTeam)
            return JoinedTeam.Player;
        return JoinedTeam.Other;
    }

    // One count per JoinedFormationAction, indexed by the action.
    private static int[] ChargeFormations(Dictionary<Formation, bool> joinedFormations)
    {
        var counts = new int[Enum.GetValues(typeof(JoinedFormationAction)).Length];
        var playerTeam = Mission.Current.PlayerTeam;
        var allyTeam = Mission.Current.PlayerAllyTeam;
        bool localCommanderActive = Agent.Main != null && Agent.Main.IsActive();
        foreach (var pair in joinedFormations)
        {
            var formation = pair.Key;
            var team = ResolveJoinedTeam(formation.Team == playerTeam, formation.Team == allyTeam,
                wasEmptyBeforeBatch: pair.Value);
            counts[(int)ApplyJoinedFormation(formation, team, localCommanderActive, wasEmptyBeforeBatch: pair.Value)]++;
        }

        return counts;
    }

    // [Game thread] Spawn one reinforcement troop AI-controlled. The engine positions it at its team's
    // reinforcement spawn frame unless the main team's is set below; we then drop it into its troop-class formation.
    private Agent SpawnReinforcementTroop(Mission mission, Team mainTeam, Team team, CoopAgentOrigin origin,
        bool sideSpawnsHorses)
    {
        var character = (CharacterObject)origin.Troop;
        var equipment = character.IsHero ? character.HeroObject.BattleEquipment : character.Equipment;

        var buildData = new AgentBuildData(character);
        buildData.Team(team);
        buildData.TroopOrigin(origin);
        buildData.Banner(origin.Banner);
        buildData.Equipment(equipment);
        buildData.BodyProperties(character.GetBodyPropertiesMax());
        buildData.Controller(AgentControllerType.AI);
        buildData.IsReinforcement(true);
        // As native GetAgentBuildDataToSpawnTroop: the engine then clears the horse slots of the spawn equipment.
        buildData.NoHorses(!sideSpawnsHorses);
        buildData.ClothingColor1(origin.FactionColor);
        buildData.ClothingColor2(origin.FactionColor2);
        // A planned ally team spawns at its own reinforcement frame. One with no reinforcement plan (the spawn path
        // fielded no troops for it) would fall back to the scene origin, so it spawns at the main team's frame instead.
        // CoopEmptyTeamDeploymentPatch forces IsPlanMade true for that team, not IsReinforcementPlanMade.
        if (team != mainTeam && mission.GetDeploymentPlan<DefaultMissionDeploymentPlan>(out var plan)
            && !plan.IsReinforcementPlanMade(team))
        {
            mission.GetFormationSpawnFrame(mainTeam, FormationClass.NumberOfAllFormations, isReinforcement: true,
                out var position, out var direction);
            buildData.InitialPosition(position.GetGroundVec3()).InitialDirection(direction);
        }

        var agent = mission.SpawnAgent(buildData);
        agent.FadeIn();

        formationAssigner.Assign(agent);

        // Wake the AI after assigning it to its formation, otherwise it can retain stale enemy caches and
        // stand idle.
        AgentAiWaker.Wake(agent);

        return agent;
    }
}
