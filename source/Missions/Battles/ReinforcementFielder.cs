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

    /// <summary>[Game thread] Field queued reserves as battle capacity becomes available.</summary>
    void Tick();

    /// <summary>
    /// [Game thread] Hands over a side's queued migration reserve to a mission that fields it itself, as a naval battle does
    /// on its hulls; troops a late replay already brought in are left out.
    /// </summary>
    IReadOnlyList<CoopAgentOrigin> TakeMigrationReserve(BattleSideEnum side);

    /// <summary>
    /// [Game thread] Whether the side has queued parties for <see cref="TakeMigrationReserve"/> to hand over. Take can still
    /// return no troops when those parties left this host's scope or their troops are already live.
    /// </summary>
    bool HasMigrationReserve(BattleSideEnum side);

    /// <summary>
    /// [Game thread] Removes recovered troops a late replay brought in after they were taken, reading the live agents
    /// once for the whole batch, so a mission still holding them does not field them twice. Returns how many it removed.
    /// </summary>
    int RemoveLateReplayed(List<CoopAgentOrigin> origins);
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
    private readonly Func<IEnumerable<(BattleAgentSpawnData Spawn, bool Dead)>> pendingTroops;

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

    /// <summary>A newly-owned party whose authoritative reserve needs local fielding.</summary>
    private sealed class RecoveryParty
    {
        public readonly CoopTroopSupplier Supplier;
        public readonly string PartyId;
        public readonly Queue<CoopAgentOrigin> Origins;

        public RecoveryParty(CoopTroopSupplier supplier, string partyId, Queue<CoopAgentOrigin> origins)
        {
            Supplier = supplier;
            PartyId = partyId;
            Origins = origins;
        }
    }

    private readonly object migrationGate = new object();
    private MigrationReserveSnapshot pendingMigration;
    private readonly HashSet<string> replayedControllers = new();
    private bool checkedReturningReserve;
    private readonly List<RecoveryParty>[] recoveryParties =
    {
        new List<RecoveryParty>(),
        new List<RecoveryParty>(),
    };
    private readonly int[] recoveryCursors = new int[2];
    private readonly HashSet<string> recoveryPartyIds = new HashSet<string>();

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
        Func<IEnumerable<(BattleAgentSpawnData Spawn, bool Dead)>> pendingTroops = null)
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
        this.pendingTroops = pendingTroops;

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

    public void Tick()
    {
        if (Mission.Current?.GetMissionBehavior<Missions.Hideouts.CoopHideoutMissionLogic>() != null) return;
        if (Mission.Current == null) return;

        try
        {
            if (!deployment.IsCommitted) return;

            // A return clears the shared queue even if the party is granted back before the next tick.
            // Release its id before queuing that grant, including when the side has no free slots.
            foreach (var parties in recoveryParties)
            {
                for (int i = parties.Count - 1; i >= 0; i--)
                {
                    var recovery = parties[i];
                    if (recovery.Origins.Count > 0 && recovery.Supplier.ContainsParty(recovery.PartyId)) continue;
                    recoveryPartyIds.Remove(recovery.PartyId);
                    parties.RemoveAt(i);
                }
            }

            if (!checkedReturningReserve && (session.IsLocalHost || replayedControllers.Contains(session.HostControllerId)))
            {
                QueueReturningReserve();
                checkedReturningReserve = true;
            }
            if (session.IsLocalHost)
                TryQueueMigrationReserves();
            FieldMigrationReserves();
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
        var logic = Mission.Current.GetMissionBehavior<DefaultBattleMissionAgentSpawnLogic>();
        if (logic == null || logic.PlayerSide == BattleSideEnum.None
            || logic.SpawnSettings.ReinforcementTroopsSpawnMethod != MissionSpawnSettings.ReinforcementSpawnMethod.Wave)
            return;
        var side = logic.PlayerSide;
        var context = logic._battleSideSpawnContexts[(int)side];
        if (context._troopSupplier is not CoopTroopSupplier supplier || supplier.PlayerPartyId == null) return;
        var phase = logic.GetActivePhaseForSide(side);
        if (phase.InitialSpawnNumber != 0 || phase.InitialSpawnedNumber != 0 || phase.RemainingSpawnNumber <= 0
            || !supplier.WasPlayerHeroSupplied()) return;

        // CheckDeployment skips plan creation entirely when the side's initial quota is zero.
        var team = BattleTeams.Resolve(side);
        if (logic.DeploymentPlan is DefaultMissionDeploymentPlan plan && !plan.IsReinforcementPlanMade(team))
            logic.MakeTeamPlans(team, Array.Empty<MissionFormationSpawnData>());

        foreach (var (partyId, remaining) in supplier.GetRemainingByParty())
        {
            if (remaining == 0 || !recoveryPartyIds.Add(partyId)) continue;
            var origins = supplier.ClaimRecoveryTroops(partyId, null, seed => casualties.WasRemoved(partyId, seed));
            recoveryParties[(int)side].Add(new RecoveryParty(supplier, partyId, origins));
        }
        phase.RemainingSpawnNumber = supplier.NumTroopsNotSupplied;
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

        lock (migrationGate)
        {
            // A host-migration signal and the server's ownership-expansion signal can describe the same
            // refresh. Keep the earlier snapshot until both side replies have arrived.
            if (pendingMigration == null)
                pendingMigration = snapshot;
        }
    }

    private static void AddPartyIds(CoopTroopSupplier supplier, HashSet<string> partyIds)
    {
        foreach (var (partyId, _) in supplier.GetRemainingByParty())
            partyIds.Add(partyId);
    }

    // Wait for both reserve replies. Adoption precedes this scan, but buffered replays may still be draining.
    private void TryQueueMigrationReserves()
    {
        MigrationReserveSnapshot snapshot;
        lock (migrationGate)
            snapshot = pendingMigration;

        if (snapshot == null) return;
        if (!TryGetSuppliers(out var defenderSupplier, out var attackerSupplier)) return;
        if (defenderSupplier.ReserveRevision <= snapshot.DefenderRevision) return;
        if (attackerSupplier.ReserveRevision <= snapshot.AttackerRevision) return;

        lock (migrationGate)
        {
            if (!ReferenceEquals(pendingMigration, snapshot)) return;
            pendingMigration = null;
        }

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
            if (!recoveryPartyIds.Add(partyId)) continue;

            if (!TryBuildRecoveryParty(supplier, partyId, out var recovery, out var activeRoster, out var liveAgents))
            {
                recoveryPartyIds.Remove(partyId);
                continue;
            }

            recoveryParties[(int)supplier.Side].Add(recovery);
            queued++;
            Logger.Information("[BattleSync] Migration reserve party {Party}: roster active={Roster}, locally present={Live}, queued={Queued}, server remaining={Remaining}",
                partyId, activeRoster, liveAgents, recovery.Origins.Count, serverRemaining);
        }
        return queued;
    }

    private bool TryBuildRecoveryParty(
        CoopTroopSupplier supplier,
        string partyId,
        out RecoveryParty recovery,
        out int activeRoster,
        out int liveAgents)
    {
        recovery = null;
        activeRoster = 0;
        liveAgents = 0;
        if (!objectManager.TryGetObjectWithLogging<MapEventParty>(partyId, out var mapEventParty)) return false;

        var unavailableSeeds = new HashSet<int>();
        var liveByCharacter = new Dictionary<string, int>();
        foreach (var troop in FieldedTroops())
        {
            // A buffered replay and a newer snapshot can both describe the same troop.
            if (troop.MapEventPartyId != partyId || !unavailableSeeds.Add(troop.TroopSeed)) continue;
            if (troop.TroopCharacterId == null) continue;
            Increment(liveByCharacter, troop.TroopCharacterId);
            liveAgents++;
        }

        var activeByCharacter = new Dictionary<string, int>();
        var activeRosterSeeds = new HashSet<int>();
        if (mapEventParty._roster != null)
        {
            foreach (var element in mapEventParty._roster)
            {
                if (element.Troop == null || !objectManager.TryGetId(element.Troop, out var characterId)) continue;
                if (element.IsKilled || element.IsWounded || element.IsRouted)
                {
                    unavailableSeeds.Add(element.Descriptor.UniqueSeed);
                    if (!activeByCharacter.ContainsKey(characterId)) activeByCharacter[characterId] = 0;
                    continue;
                }

                activeRosterSeeds.Add(element.Descriptor.UniqueSeed);
                Increment(activeByCharacter, characterId);
                activeRoster++;
            }
        }

        // Mission setup can replace every roster seed after the reserve was built. Character counts
        // still limit how many waiting troops can join the field.
        var neededByCharacter = CalculateMissingByCharacter(activeByCharacter, liveByCharacter);
        var origins = supplier.ClaimRecoveryTroops(partyId, neededByCharacter,
            seed => unavailableSeeds.Contains(seed) || casualties.WasRemoved(partyId, seed), activeRosterSeeds);
        if (origins.Count == 0) return false;

        recovery = new RecoveryParty(supplier, partyId, origins);
        return true;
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
            // A known zero rules out recovery. An absent character may still be waiting on its roster.
            missing[pair.Key] = Math.Max(0, pair.Value - live);
        }
        return missing;
    }

    private bool TryGetSuppliers(out CoopTroopSupplier defenderSupplier, out CoopTroopSupplier attackerSupplier)
    {
        defenderSupplier = null;
        attackerSupplier = null;
        foreach (var supplier in CoopTroopSupplierRegistry.GetSuppliers(session.InstanceId))
        {
            if (supplier.Side == BattleSideEnum.Defender) defenderSupplier = supplier;
            else if (supplier.Side == BattleSideEnum.Attacker) attackerSupplier = supplier;
        }
        return defenderSupplier != null && attackerSupplier != null;
    }

    private void FieldMigrationReserves()
    {
        if (!HasMigrationReserve(BattleSideEnum.Defender) && !HasMigrationReserve(BattleSideEnum.Attacker)) return;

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
            CountFieldedHumans(defenderSupplier, attackerSupplier);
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
    }

    // The host can still control a returner's earlier troops. They occupy the returner's share even
    // while an ally's deployment is hidden and the side appears to have room.
    private (int Defenders, int Attackers, int OwnedDefenders, int OwnedAttackers, int Buffered) CountFieldedHumans(
        CoopTroopSupplier defenderSupplier, CoopTroopSupplier attackerSupplier)
    {
        int defenders = 0, attackers = 0, ownedDefenders = 0, ownedAttackers = 0;
        foreach (var agent in Mission.Current.Agents)
        {
            if (agent == null || !agent.IsActive() || !agent.IsHuman) continue;
            Count(agent.Team?.Side ?? BattleSideEnum.None, (agent.Origin as CoopAgentOrigin)?.MapEventPartyId);
        }

        // Leave room for the next drain. Retransmits and records already registered need no extra slot.
        HashSet<Guid> buffered = null;
        if (pendingTroops != null)
        {
            foreach (var (spawn, dead) in pendingTroops())
            {
                if (dead || coopMissionComponent.AgentRegistry.TryGetAgentInfo(spawn.AgentId, out _)) continue;
                buffered ??= new HashSet<Guid>();
                if (buffered.Add(spawn.AgentId)) Count(spawn.Side, spawn.MapEventPartyId);
            }
        }
        return (defenders, attackers, ownedDefenders, ownedAttackers, buffered?.Count ?? 0);

        void Count(BattleSideEnum side, string partyId)
        {
            if (side == BattleSideEnum.Defender)
            {
                defenders++;
                if (defenderSupplier.ContainsParty(partyId)) ownedDefenders++;
            }
            else if (side == BattleSideEnum.Attacker)
            {
                attackers++;
                if (attackerSupplier.ContainsParty(partyId)) ownedAttackers++;
            }
        }
    }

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

        var mainTeam = BattleTeams.Resolve(side);
        if (mainTeam == null) return 0;

        int sideIndex = (int)side;
        var parties = recoveryParties[sideIndex];
        int spawned = 0;
        while (available > 0 && parties.Count > 0)
        {
            if (recoveryCursors[sideIndex] >= parties.Count)
                recoveryCursors[sideIndex] = 0;

            int index = recoveryCursors[sideIndex];
            var recovery = parties[index];

            // BR-110: stop at the engine agent limit, sized to the next origin's slots (mounted = 2); the
            // recovery queues persist, so the next Tick resumes fielding as removals free capacity. An empty
            // queue (null next) skips the check so the exhausted party is still cleaned up below.
            var origin = recovery.Origins.Count > 0 ? recovery.Origins.Peek() : null;
            if (origin != null && !agentBudget.HasCapacityFor(Mission.Current, SlotsForOrigin(origin, sideSpawnsHorses))) break;

            if (origin != null && WasAlreadyFielded(recovery.PartyId, origin.UniqueSeed))
            {
                Logger.Information("[BattleSync] Skipped migration recovery seed {Seed} for party {Party}, already fielded",
                    origin.UniqueSeed, recovery.PartyId);
            }
            else if (origin != null)
            {
                var team = teamResolver.ResolveReinforcementTeam(mainTeam, origin);
                var agent = SpawnReinforcementTroop(Mission.Current, mainTeam, team, origin, sideSpawnsHorses);
                var formation = agent?.Formation;
                if (formation != null)
                    RecordJoinedFormation(joinedFormations, formation, formation.CountOfUnits);
                spawned++;
                available--;
            }

            if (origin != null) recovery.Origins.Dequeue();
            if (recovery.Origins.Count == 0)
            {
                parties.RemoveAt(index);
                recoveryPartyIds.Remove(recovery.PartyId);
                if (recoveryCursors[sideIndex] >= parties.Count)
                    recoveryCursors[sideIndex] = 0;
            }
            else
            {
                recoveryCursors[sideIndex]++;
            }
        }
        return spawned;
    }

    public bool HasMigrationReserve(BattleSideEnum side) =>
        (side == BattleSideEnum.Attacker || side == BattleSideEnum.Defender) && recoveryParties[(int)side].Count > 0;

    public IReadOnlyList<CoopAgentOrigin> TakeMigrationReserve(BattleSideEnum side)
    {
        if (!HasMigrationReserve(side)) return Array.Empty<CoopAgentOrigin>();

        var parties = recoveryParties[(int)side];
        var origins = new List<CoopAgentOrigin>();
        foreach (var recovery in parties)
        {
            recoveryPartyIds.Remove(recovery.PartyId);
            // As in FieldRecoverySide: a party that left this host's reserve scope (its owner came back) is not fielded here.
            if (!recovery.Supplier.ContainsParty(recovery.PartyId)) continue;

            foreach (var origin in recovery.Origins)
            {
                if (!WasAlreadyFielded(recovery.PartyId, origin.UniqueSeed)) origins.Add(origin);
            }
            recovery.Origins.Clear();
        }

        parties.Clear();
        recoveryCursors[(int)side] = 0;
        return origins;
    }

    /// <inheritdoc/>
    public int RemoveLateReplayed(List<CoopAgentOrigin> origins)
    {
        if (origins.Count == 0) return 0;

        var fielded = new HashSet<(string PartyId, int TroopSeed)>();
        foreach (var troop in FieldedTroops())
            fielded.Add((troop.MapEventPartyId, troop.TroopSeed));
        return origins.RemoveAll(origin => fielded.Contains((origin.MapEventPartyId, origin.UniqueSeed))
            || casualties.WasRemoved(origin.MapEventPartyId, origin.UniqueSeed));
    }

    // Only the first add records, right after it, so a count of 1 means the formation was empty before the
    // batch. The host's own hero counts as a unit.
    internal static void RecordJoinedFormation(
        Dictionary<Formation, bool> joinedFormations, Formation formation, int countAfterAdd)
    {
        if (!joinedFormations.ContainsKey(formation))
            joinedFormations.Add(formation, countAfterAdd <= 1);
    }

    // A late replay can also have died or routed while the recovery queue waited for space.
    private bool WasAlreadyFielded(string partyId, int troopSeed)
    {
        if (casualties.WasRemoved(partyId, troopSeed)) return true;
        foreach (var troop in FieldedTroops())
        {
            if (troop.MapEventPartyId == partyId && troop.TroopSeed == troopSeed) return true;
        }
        return false;
    }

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

        if (pendingTroops == null) yield break;

        // A pending death still rules out its seed but must not count against the living roster.
        foreach (var (spawn, dead) in pendingTroops())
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
