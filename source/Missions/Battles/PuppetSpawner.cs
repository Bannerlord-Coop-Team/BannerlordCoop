using Common;
using Common.Logging;
using Coop.Api.Messaging;
using GameInterface.Registry.Auto;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.ObjectManager;
using Missions.Data;
using GameInterface.Services.Players;
using Missions.Messages;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

/// <summary>
/// Peer-side spawn application for a coop battle: spawns the agents other owners replicate over the mesh
/// (<see cref="NetworkSpawnBattleAgents"/>) as local puppets driven by their owner's movement. Spawns that
/// arrive before their team or explicit party identity exists are buffered and drained on tick. During local
/// deployment setup, remote records wait until native team setup completes; this client's own withheld records
/// wait for commit.
/// </summary>
public interface IPuppetSpawner : IDisposable
{
    /// <summary>
    /// [Game thread] Drain puppets whose teams and party identities now exist, retaining local records until commit.
    /// </summary>
    void DrainPendingPuppets();
    bool HasRetainedPlayerAgent(Agent agent);
    IEnumerable<Vec2> PendingAttackerPositions();

    /// <summary>
    /// [Game thread] Buffered spawn records not waiting for a render slot; before the local commit this includes deployment setup.
    /// </summary>
    int StalledPuppetCount { get; }

    /// <summary>[Game thread] Replays waiting for registration and any deaths that arrived first.</summary>
    IReadOnlyList<(BattleAgentSpawnData Spawn, bool Dead)> GetPendingPuppets();
}

/// <inheritdoc cref="IPuppetSpawner"/>
public class PuppetSpawner : IPuppetSpawner
{
    private static readonly ILogger Logger = LogManager.GetLogger<PuppetSpawner>();
    private const int MaxBufferedSpawnsPerTick = 64;

    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;
    private readonly IPlayerManager playerManager;
    private readonly ICoopMissionComponent coopMissionComponent;
    private readonly IBattleSession session;
    private readonly ICasualtyAttributionMap casualties;
    private readonly IBattleDeploymentCoordinator deployment;
    private readonly IAgentFormationAssigner formationAssigner;
    private readonly IBattleAgentBudget agentBudget;
    private readonly IBattleReturnTracker returnTracker;
    private readonly IMissionWeaponDataMapper missionWeaponDataMapper;
    private readonly IBattleAgentSpawnBatchCodec spawnBatchCodec;
    private readonly IPuppetRoutApplier puppetRoutApplier;
    private readonly IPuppetDeathApplier puppetDeathApplier;
    private readonly IBattleAuthorityMigrator authorityMigrator;
    private readonly IBattleTeamResolver teamResolver;
    private readonly SiegeDeploymentCoordinator siegeDeployment;
    private BattleAgentSpawnData[] spawningBatch = Array.Empty<BattleAgentSpawnData>();
    private readonly HashSet<Guid> warnedSiegeWait = new();

    // Spawn records can arrive before their mission team or world-stream party. Buffer them until both exist;
    // agents without that identity later break team ownership and scoreboard attribution.
    private readonly object pendingPuppetLock = new object();
    private readonly List<BattleAgentSpawnData> pendingPuppets = new List<BattleAgentSpawnData>();
    private readonly Dictionary<Guid, PendingAuthority> pendingAuthorities = new Dictionary<Guid, PendingAuthority>();
    private readonly Dictionary<Guid, NetworkRetainedPlayerHero> playerHandoffs = new();
    private readonly HashSet<Guid> appliedPlayerHandoffs = new();
    private readonly object withdrawnControllerLock = new object();
    private readonly HashSet<string> withdrawnControllers = new HashSet<string>();
    private readonly HashSet<string> disconnectedControllers = new HashSet<string>();
    private readonly HashSet<string> withdrawnHostControllers = new HashSet<string>();
    private readonly HashSet<Guid> retainedFormerHostAgentIds = new HashSet<Guid>();
    // [Game thread] Buffered records last held back for want of a free render slot (BR-110), an expected wait.
    private readonly HashSet<Guid> waitingForRenderSlot = new HashSet<Guid>();
    // [Game thread] Agents already warned as waiting for a fallback party; dedupes the warning only.
    private readonly HashSet<Guid> warnedNoFallbackParty = new();
    private readonly Dictionary<Guid, (string Controller, BattleAgentFormationData Data)> pendingFormations = new();
    private readonly HashSet<Guid> discardedFormationAgentIds = new();
    private bool disposed;

    public PuppetSpawner(
        IMessageBroker messageBroker,
        IObjectManager objectManager,
        IPlayerManager playerManager,
        ICoopMissionComponent coopMissionComponent,
        IBattleSession session,
        ICasualtyAttributionMap casualties,
        IBattleDeploymentCoordinator deployment,
        IAgentFormationAssigner formationAssigner,
        IBattleAgentBudget agentBudget,
        IMissionWeaponDataMapper missionWeaponDataMapper,
        IBattleReturnTracker returnTracker,
        IPuppetRoutApplier puppetRoutApplier = null,
        IBattleAgentSpawnBatchCodec spawnBatchCodec = null,
        IBattleAuthorityMigrator authorityMigrator = null,
        IBattleTeamResolver teamResolver = null,
        IPuppetDeathApplier puppetDeathApplier = null,
        SiegeDeploymentCoordinator siegeDeployment = null)
    {
        this.siegeDeployment = siegeDeployment;
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;
        this.playerManager = playerManager;
        this.coopMissionComponent = coopMissionComponent;
        this.session = session;
        this.casualties = casualties;
        this.deployment = deployment;
        this.formationAssigner = formationAssigner;
        this.agentBudget = agentBudget;
        this.returnTracker = returnTracker;
        this.missionWeaponDataMapper = missionWeaponDataMapper;
        this.spawnBatchCodec = spawnBatchCodec ?? new BattleAgentSpawnBatchCodec();
        this.puppetRoutApplier = puppetRoutApplier;
        this.puppetDeathApplier = puppetDeathApplier;
        this.authorityMigrator = authorityMigrator;
        this.teamResolver = teamResolver ?? new BattleTeamResolver();

        messageBroker.Subscribe<NetworkSpawnBattleAgents>(Handle_NetworkSpawnBattleAgents);
        messageBroker.Subscribe<NetworkBattleAgentFormations>(Handle_Formations);
        messageBroker.Subscribe<NetworkRetainedPlayerHero>(Handle_RetainedPlayerHero);
        messageBroker.Subscribe<NetworkMissionPeerEntered>(Handle_PeerEntered);
        messageBroker.Subscribe<MissionPeerLeft>(Handle_PeerLeft);
        messageBroker.Subscribe<MissionPeerDisconnected>(Handle_PeerDisconnected);
        messageBroker.Subscribe<BattleHostMigrated>(Handle_BattleHostMigrated);
    }

    public void Dispose()
    {
        disposed = true;
        messageBroker.Unsubscribe<NetworkBattleAgentFormations>(Handle_Formations);
        pendingFormations.Clear();
        discardedFormationAgentIds.Clear();
        waitingForRenderSlot.Clear();
        warnedNoFallbackParty.Clear();
        warnedSiegeWait.Clear();
        messageBroker.Unsubscribe<NetworkSpawnBattleAgents>(Handle_NetworkSpawnBattleAgents);
        messageBroker.Unsubscribe<NetworkRetainedPlayerHero>(Handle_RetainedPlayerHero);
        playerHandoffs.Clear();
        appliedPlayerHandoffs.Clear();
        messageBroker.Unsubscribe<NetworkMissionPeerEntered>(Handle_PeerEntered);
        messageBroker.Unsubscribe<MissionPeerLeft>(Handle_PeerLeft);
        messageBroker.Unsubscribe<MissionPeerDisconnected>(Handle_PeerDisconnected);
        messageBroker.Unsubscribe<BattleHostMigrated>(Handle_BattleHostMigrated);
    }

    private void Handle_Formations(MessagePayload<NetworkBattleAgentFormations> payload)
    {
        GameThread.RunSafe(() =>
        {
            var message = payload.What;
            if (disposed || message.BattleInstanceId != session.InstanceId
                || string.IsNullOrEmpty(message.ControllerId) || session.IsOwn(message.ControllerId)
                || message.Agents == null || message.Agents.Length > NetworkBattleAgentFormations.MaxUpdates) return;

            foreach (var data in message.Agents)
            {
                if (data == null || data.AgentId == Guid.Empty || discardedFormationAgentIds.Contains(data.AgentId)
                    || data.AuthorityRevision < 0
                    || data.FormationIndex < -1 || data.FormationIndex >= (int)FormationClass.NumberOfAllFormations) continue;
                if (pendingFormations.TryGetValue(data.AgentId, out var pending)
                    && pending.Data.AuthorityRevision > data.AuthorityRevision) continue;
                pendingFormations[data.AgentId] = (message.ControllerId, data);
                if (pendingAuthorities.TryGetValue(data.AgentId, out var authority))
                    RetainPendingFormation(data.AgentId, authority);
            }
            ApplyPendingFormations();
        }, context: nameof(Handle_Formations));
    }

    private void ApplyPendingFormations()
    {
        if (disposed || Mission.Current == null || pendingFormations.Count == 0) return;
        foreach (var id in new List<Guid>(pendingFormations.Keys))
        {
            if (!coopMissionComponent.AgentRegistry.TryGetAgentInfo(id, out var info)) continue;
            var pending = pendingFormations[id];
            // A new owner's update can arrive before the authority handoff on the other connection.
            if (info.AuthorityRevision < pending.Data.AuthorityRevision) continue;
            // Crew joining a hull whose copy has not spawned here yet waits for it, like its spawn record does.
            bool resolved = TryResolveCrewFormation(pending.Data.ShipId, pending.Data.FormationIndex, out int formationIndex);
            if (!resolved && !coopMissionComponent.ShipRegistry.IsGone(pending.Data.ShipId)) continue;
            pendingFormations.Remove(id);
            if (!resolved || info.CurrentAuthority != pending.Controller || info.AuthorityRevision != pending.Data.AuthorityRevision
                || session.IsOwn(info.CurrentAuthority) || info.Agent == null || !info.Agent.IsActive()) continue;

            if (formationIndex == -1)
                info.Agent.Formation = null;
            else
                formationAssigner.Assign(info.Agent, formationIndex);
        }
    }

    /// <summary>
    /// The local formation for an owner's crew update. Each client fields a hull into its first free formation, so a crew
    /// member follows its hull's ship id; false while that hull is not registered here.
    /// </summary>
    private bool TryResolveCrewFormation(Guid shipId, int ownerFormationIndex, out int formationIndex)
    {
        formationIndex = ownerFormationIndex;
        if (shipId == Guid.Empty || coopMissionComponent.ShipRegistry == null) return true;
        if (!coopMissionComponent.ShipRegistry.TryGet(shipId, out var ship) || ship.Formation == null) return false;

        formationIndex = (int)ship.Formation.FormationIndex;
        return true;
    }

    // Refresh an existing remote puppet from a snapshot without changing local or newer-authority membership.
    // Applies what the current owner's snapshot says about a registered puppet. An adopter's authority refresh lands here,
    // so its retreat flag, including false, reaches peers whose copy still holds what the previous owner last sent.
    private void RefreshExistingPuppet(BattleAgentSpawnData data, CoopAgentInfo info)
    {
        if (session.IsOwn(info.CurrentAuthority) || info.CurrentAuthority != data.OwnerControllerId
            || info.AuthorityRevision != data.AuthorityRevision || info.Agent == null || !info.Agent.IsActive()) return;

        puppetRoutApplier?.ApplyRetreatSnapshot(data.AgentId, data.IsRunningAway, data.AuthorityRevision);

        if (data.FormationIndex < -1 || data.FormationIndex >= (int)FormationClass.NumberOfAllFormations) return;
        if (!TryResolveCrewFormation(data.ShipId, data.FormationIndex, out int formationIndex)) return;

        if (formationIndex == -1)
            info.Agent.Formation = null;
        else
            formationAssigner.Assign(info.Agent, formationIndex);
    }

    private void RetainPendingFormation(Guid agentId, PendingAuthority authority)
    {
        if (!TryGetPendingFormation(agentId, authority.ControllerId, authority.Revision, out var pending)) return;
        authority.FormationIndex = pending.FormationIndex;
        authority.FormationShipId = pending.ShipId;
    }

    private bool TryGetPendingFormation(Guid agentId, string controllerId, long revision, out BattleAgentFormationData data)
    {
        if (pendingFormations.TryGetValue(agentId, out var pending)
            && pending.Controller == controllerId && pending.Data.AuthorityRevision == revision)
        {
            data = pending.Data;
            return true;
        }

        data = null;
        return false;
    }

    /// <summary>Drops an older regroup when a catch-up sent after panic already carries the clear.</summary>
    private void DropRegroupSupersededByCatchUp(BattleAgentSpawnData data)
    {
        if (!data.IsRunningAway || data.FormationIndex != -1) return;
        if (TryGetPendingFormation(data.AgentId, data.OwnerControllerId, data.AuthorityRevision, out _))
            pendingFormations.Remove(data.AgentId);
    }

    private void DiscardPendingFormations(Guid agentId)
    {
        if (coopMissionComponent.AgentRegistry.TryGetAgentInfo(agentId, out _)) return;
        pendingFormations.Remove(agentId);
        // Keep the identity so late updates cannot recreate work for a discarded spawn.
        discardedFormationAgentIds.Add(agentId);
    }

    private void Handle_RetainedPlayerHero(MessagePayload<NetworkRetainedPlayerHero> payload)
    {
        var handoff = payload.What;
        GameThread.RunSafe(() =>
        {
            if (Mission.Current?.GetMissionBehavior<CoopBattleController>()?.Session != session
                || handoff == null || !handoff.HasValidAuthorityTransition
                || handoff.BattleInstanceId != session.InstanceId
                || authorityMigrator?.IsCurrentPlayerHandoff(handoff) != true) return;
            if (playerHandoffs.TryGetValue(handoff.Previous.AgentId, out var previous)
                && previous.Previous.AuthorityRevision >= handoff.Previous.AuthorityRevision) return;
            playerHandoffs[handoff.Previous.AgentId] = handoff;
            appliedPlayerHandoffs.Remove(handoff.Previous.AgentId);
            ApplyPendingPlayerHandoffs();
        }, context: nameof(Handle_RetainedPlayerHero));
    }

    private void ApplyPendingPlayerHandoffs()
    {
        foreach (var pair in playerHandoffs)
        {
            if (appliedPlayerHandoffs.Contains(pair.Key) || authorityMigrator == null
                || !authorityMigrator.IsPlayerHandoffIdentityValid(pair.Value)) continue;
            var registry = coopMissionComponent.AgentRegistry;
            if (registry.TryGetAgentInfo(pair.Key, out _))
            {
                if (authorityMigrator.ApplyGrantedPlayerHandoff(pair.Value))
                    appliedPlayerHandoffs.Add(pair.Key);
                continue;
            }
            var returned = pair.Value.CreateReturnedRecord();
            lock (pendingPuppetLock)
            {
                pendingPuppets.RemoveAll(data => data.AgentId == pair.Key);
                waitingForRenderSlot.Remove(pair.Key);
                pendingAuthorities.Remove(returned.AgentId);
                pendingAuthorities.Remove(returned.MountAgentId);
                pendingPuppets.Insert(0, returned);
            }
        }
    }

    public IReadOnlyList<(BattleAgentSpawnData Spawn, bool Dead)> GetPendingPuppets()
    {
        lock (pendingPuppetLock)
        {
            if (pendingPuppets.Count == 0) return Array.Empty<(BattleAgentSpawnData, bool)>();
            return pendingPuppets.Select(data => (data, puppetDeathApplier?.HasDeath(data.AgentId) == true)).ToList();
        }
    }

    // The current batch is already off the queue, but its attackers may not have spawned yet.
    public IEnumerable<Vec2> PendingAttackerPositions() => GetPendingPuppets()
        .Where(entry => !entry.Dead && entry.Spawn.Side == BattleSideEnum.Attacker)
        .Select(entry => entry.Spawn.Position.AsVec2)
        .Concat(spawningBatch.Where(entry => entry?.Side == BattleSideEnum.Attacker &&
            puppetDeathApplier?.HasDeath(entry.AgentId) != true).Select(entry => entry.Position.AsVec2));

    public int StalledPuppetCount
    {
        get { lock (pendingPuppetLock) return pendingPuppets.Count(data => !waitingForRenderSlot.Contains(data.AgentId)); }
    }

    public bool HasRetainedPlayerAgent(Agent agent)
    {
        if (agent == null || !agent.IsActive() || agent.Mission != Mission.Current
            || agent.Character != Hero.MainHero?.CharacterObject
            || !coopMissionComponent.AgentRegistry.TryGetAgentInfo(agent, out var info)
            || !session.IsOwn(info.CurrentAuthority)
            || !playerHandoffs.TryGetValue(info.AgentId, out var handoff)) return false;
        return session.IsOwn(handoff.ReturningControllerId)
            && authorityMigrator?.IsPlayerHandoffIdentityValid(handoff) == true
            && info.AuthorityRevision == handoff.Previous.AuthorityRevision + 1
            && Mission.Current.GetMissionBehavior<CoopBattleMissionSpawnHandler>()
                ?.HasSuppliedPlayerOrigin(handoff.Previous) == true;
    }

    private bool IsRetainedPlayerBootstrap(BattleAgentSpawnData data)
    {
        if (!session.IsOwn(data.OwnerControllerId)
            || !playerHandoffs.TryGetValue(data.AgentId, out var handoff)
            || handoff.ReturningControllerId != data.OwnerControllerId
            || data.AuthorityRevision != handoff.Previous.AuthorityRevision + 1
            || authorityMigrator?.IsPlayerHandoffIdentityValid(handoff) != true
            || Mission.Current.InitialPlayerAgent != null || Mission.Current.MainAgent != null) return false;
        var spawnHandler = Mission.Current.GetMissionBehavior<CoopBattleMissionSpawnHandler>();
        return spawnHandler?.HasSuppliedPlayerOrigin(data) == true;
    }

    private void Handle_NetworkSpawnBattleAgents(MessagePayload<NetworkSpawnBattleAgents> payload)
    {
        NetworkSpawnBattleAgents message = payload.What;
        if (!spawnBatchCodec.TryDecode(message, out BattleAgentSpawnData[] agents))
        {
            Logger.Error(
                "[BattleTraffic] Rejected malformed spawn batch {TransferId} {BatchIndex}/{BatchCount} " +
                "with {RecordCount} declared record(s)",
                message.TransferId,
                message.BatchIndex + 1,
                message.BatchCount,
                message.RecordCount);
            return;
        }

        Logger.Information(
            "[BattleTraffic] Received {Count} {Purpose} spawn record(s), batch {BatchIndex}/{BatchCount}, " +
            "{WireBytes} wire bytes from {UncompressedBytes} protobuf bytes",
            agents.Length,
            message.Purpose,
            message.BatchIndex + 1,
            Math.Max(1, message.BatchCount),
            message.Payload?.Length ?? 0,
            message.UncompressedLength);

        // One bounded game-thread action per wire batch preserves ReliableOrdered barriers without adding one
        // queue entry per agent. The codec caps production batches at 32 records.
        GameThread.RunSafe(
            () => SpawnPuppetBatch(message, agents),
            context: nameof(Handle_NetworkSpawnBattleAgents));
    }

    private void SpawnPuppetBatch(
        NetworkSpawnBattleAgents message,
        BattleAgentSpawnData[] agents)
    {
        if (Mission.Current == null)
        {
            foreach (var data in agents)
                if (data != null && data.AgentId != Guid.Empty) DiscardPendingFormations(data.AgentId);
            Logger.Warning(
                "[BattleTraffic] Dropping spawn transfer {TransferId} batch {BatchIndex}/{BatchCount}: mission ended",
                message.TransferId,
                message.BatchIndex + 1,
                Math.Max(1, message.BatchCount));
            return;
        }

        SpawnBatch(agents, message.Purpose);
        PrunePendingAuthorities();
        Logger.Information(
            "[BattleTraffic] Applied spawn transfer {TransferId} batch {BatchIndex}/{BatchCount} on the game thread",
            message.TransferId,
            message.BatchIndex + 1,
            Math.Max(1, message.BatchCount));
    }

    private void SpawnBatch(BattleAgentSpawnData[] batch, SpawnBatchPurpose? purpose = null)
    {
        // Count live agents once per drain. Recounting for every buffered puppet stalls large catch-ups.
        int slotsAvailable = agentBudget.RemainingCapacity(agentBudget.CountLiveAgents(Mission.Current));
        spawningBatch = batch;
        try
        {
            foreach (var data in purpose.HasValue ? PlayerHeroesFirst(batch) : batch)
            {
                if (data == null || data.AgentId == Guid.Empty) continue;
                SpawnOrBufferPuppet(data, ref slotsAvailable, purpose);
            }
        }
        finally
        {
            spawningBatch = Array.Empty<BattleAgentSpawnData>();
        }
    }

    // [Game thread] Spawn one puppet, consuming <paramref name="slotsAvailable"/> render slots on success.
    // Returns false while a handoff identity, deployment state, render slot, team, party identity, hull or
    // siege reserve, replay or exterior position is pending. Only the render slot marks waitingForRenderSlot.
    // Every other false counts as stalled. A newly received catch-up drops an older
    // queued regroup when its snapshot already carries the panic clear.
    private bool TrySpawnPuppetNow(BattleAgentSpawnData data, ref int slotsAvailable,
        bool refreshFormation, bool isFreshCatchUp)
    {
        var registry = coopMissionComponent.AgentRegistry;
        waitingForRenderSlot.Remove(data.AgentId);

        // A death already received for this agent drops its record here, before it can wait on a render slot.
        if (puppetDeathApplier?.TryConsumeUnregisteredDeath(data.AgentId) == true)
        {
            casualties.RecordRemoval(data.MapEventPartyId, data.TroopSeed);
            DiscardPendingFormations(data.AgentId);
            return true;
        }

        if (Mission.Current == null)
        {
            DiscardPendingFormations(data.AgentId);
            return true;
        }
        if (playerHandoffs.TryGetValue(data.AgentId, out var handoff))
        {
            if (authorityMigrator?.IsPlayerHandoffIdentityValid(handoff) != true) return false;
            if (!appliedPlayerHandoffs.Contains(data.AgentId)
                || data.AuthorityRevision <= handoff.Previous.AuthorityRevision)
                data = handoff.CreateReturnedRecord();
        }
        if (!MergeSpawnAuthority(data)) return true;
        if (IsWithdrawnPlayerParty(data))
        {
            DiscardPendingFormations(data.AgentId);
            return true;
        }

        if (isFreshCatchUp) DropRegroupSupersededByCatchUp(data);

        if (registry.TryGetAgentInfo(data.AgentId, out var existing))
        {
            // Only newly received snapshots refresh membership; buffered records may predate live transfers.
            if (refreshFormation) RefreshExistingPuppet(data, existing);
            return true;
        }
        PendingAuthority pendingAuthority;
        PendingAuthority pendingMountAuthority;
        lock (pendingPuppetLock)
        {
            pendingAuthority = GetPendingAuthority(data.AgentId, data.AuthorityRevision);
            pendingMountAuthority = GetPendingAuthority(data.MountAgentId, data.MountAuthorityRevision);
        }
        string riderControllerId = pendingAuthority?.ControllerId ?? data.OwnerControllerId;
        bool isRetainedFormerHostRecord = IsRetainedFormerHostRecord(data)
            || (riderControllerId != data.OwnerControllerId && session.IsHostController(riderControllerId));
        string mountControllerId = pendingMountAuthority?.ControllerId ?? data.MountOwnerControllerId ?? data.OwnerControllerId;

        bool isOwnAgent = session.IsOwn(riderControllerId);
        // A handoff arriving after leaderless deployment has no FinishDeployment left to release the hero.
        bool retainedPlayerBootstrap = !deployment.IsCommitted && IsRetainedPlayerBootstrap(data);
        if (LocalDeploymentBlocksSpawn(isOwnAgent) && !retainedPlayerBootstrap) return false;

        // BR-110: the engine renders at most a fixed number of agents. At capacity the puppet is deferred, not
        // dropped — buffered and retried by DrainPendingPuppets as removals free slots. A mounted record spawns
        // rider AND horse in one SpawnAgent call, so it needs two slots; whether it mounts is read from the
        // SPAWN EQUIPMENT (the horse the engine mints), not MountAgentId — a catch-up record can carry an empty
        // MountAgentId (the original horse already died) while its equipment still spawns a fresh mount. The
        // caller owns the running slot budget so a drain counts capacity once instead of per buffered puppet.
        int slotsNeeded = agentBudget.SlotsForEquipment(data.SpawnEquipment);
        if (slotsNeeded > slotsAvailable) // at capacity — buffer
        {
            waitingForRenderSlot.Add(data.AgentId);
            return false;
        }

        var team = teamResolver.ResolveReplicatedTeam(data.Side, session.IsOwn(data.OwnerControllerId));
        if (team == null) return false;                                 // teams not created yet — buffer

        // Crew of a hull waits for that hull and joins its local formation, which is the hull's ship assignment.
        NetworkShipInfo crewShip = null;
        if (data.ShipId != Guid.Empty && !coopMissionComponent.ShipRegistry.TryGet(data.ShipId, out crewShip))
        {
            if (!coopMissionComponent.ShipRegistry.IsGone(data.ShipId)) return false; // hull not spawned yet — buffer

            // The ship replicator gave up on this hull or it left the mission, so its crew is dropped with it.
            DiscardPendingFormations(data.AgentId);
            return true;
        }

        if (!objectManager.TryGetObjectWithLogging(data.CharacterId, out CharacterObject character))
        {
            DiscardPendingFormations(data.AgentId);
            Logger.Warning("[BattleSync] Puppet skipped: unresolved character {Char} for agent {AgentId}", data.CharacterId, data.AgentId);
            return true;
        }

        // We own the agent when the record's assignment owner is us. This can be our initial spawn record or a
        // fresh record after re-entry. Our hero becomes the local main agent; our troops become locally driven
        // AI combatants. Everything else is an inert puppet driven by its owner over the mesh.
        bool isOwnHero = isOwnAgent && character.IsHero && character.HeroObject == Hero.MainHero;

        // Carry the troop's party so the agent has a real BattleCombatant — the battle observer/scoreboard
        // reads origin.BattleCombatant, and SimpleAgentOrigin leaves it null for non-hero troops.
        var party = ResolvePuppetParty(data.MapEventPartyId);

        if (party == null)
        {
            // World-state registration and mission-mesh spawns use different channels. An explicit party id
            // can therefore arrive first; retain it until the game-thread registry apply catches up.
            if (!string.IsNullOrEmpty(data.MapEventPartyId)) return false;

            // No party id: spawn with any party on the same side so the enemy stays visible; only scoreboard attribution degrades.
            party = ResolveFallbackParty(data.Side);
            if (party == null)
            {
                if (warnedNoFallbackParty.Add(data.AgentId))
                    Logger.Warning("[BattleSync] Puppet {AgentId} pending: no fallback party on side {Side}", data.AgentId, data.Side);
                return false;
            }

            Logger.Warning("[BattleSync] Puppet {AgentId} spawned with a fallback {Side} party; {Party} unresolved", data.AgentId, data.Side, data.MapEventPartyId);
        }

        warnedNoFallbackParty.Remove(data.AgentId);
        var origin = new CoopAgentOrigin(character, party, -1, null, new UniqueTroopDescriptor(data.TroopSeed), data.MapEventPartyId);

        var missionEquipment = ResolveMissionEquipment(data.MissionEquipmentData);

        var buildData = new AgentBuildData(character);
        buildData.InitialPosition(data.Position);
        buildData.Team(team);
        buildData.InitialDirection(Vec2.Forward);
        buildData.Equipment(data.SpawnEquipment); // Use calculated equipment from spawning client instead of character equipment (random per troop per client)
        buildData.BodyProperties(data.BodyProperties);
        buildData.Banner(origin.Banner);
        buildData.TroopOrigin(origin);
        buildData.MissionEquipment(missionEquipment);
        // BuildAgent needs Player to set InitialPlayerAgent before deployment. Afterward, keep
        // the spectator's soldier as MainAgent until PromoteReturnedPlayer can release it.
        bool returningHero = isOwnHero && handoff != null;
        bool lateHandoff = returningHero && deployment.IsCommitted;
        var controllerType = AgentControllerType.None;
        if (isOwnHero && !lateHandoff) controllerType = AgentControllerType.Player;
        else if (isOwnAgent && !isOwnHero) controllerType = AgentControllerType.AI;
        buildData.Controller(controllerType);
        bool stealth = data.SpawnEquipment?.IsStealth == true;
        buildData.ClothingColor1(stealth ? CampaignData.StealthColor1 : origin.FactionColor);
        buildData.ClothingColor2(stealth ? CampaignData.StealthColor2 : origin.FactionColor2);

        // Reclaiming a retained hero creates a new local player agent even though its puppet
        // already exists on the other peers. Apply the same exterior entry as a fresh reserve.
        var relief = Mission.Current.GetMissionBehavior<SiegeReliefDeployment>();
        if (isOwnHero && relief != null)
        {
            if (!siegeDeployment.TryPlaceReturnedHero(relief, origin, buildData, out var waitingFor))
                return WaitForSiege(data.AgentId, waitingFor);
            warnedSiegeWait.Remove(data.AgentId);
        }

        // Suppress capture for the duration of this spawn: a puppet is another owner's troop replicated to us,
        // not ours, so BattleAgentSpawnedPatch must not re-capture and re-broadcast it.
        Agent agent;
        BattleSpawnGate.SuppressCapture = true;
        try
        {
            using (new TransientEquipmentSyncScope())
            {
                agent = Mission.Current.SpawnAgent(buildData);
            }
        }
        finally
        {
            BattleSpawnGate.SuppressCapture = false;
        }
        agent.FadeIn();
        if (data.Health > 0) agent.Health = data.Health;

        // Retained spawns carry the last accepted formation even after their authority migrates; otherwise crew
        // join their hull's formation.
        int? retainedFormation = null;
        if (pendingAuthority?.FormationIndex is int retained
            && TryResolveCrewFormation(pendingAuthority.FormationShipId, retained, out int retainedIndex))
            retainedFormation = retainedIndex;
        if (retainedFormation == -1)
            agent.Formation = null;
        else
            formationAssigner.Assign(agent, retainedFormation
                ?? (crewShip?.Formation != null ? (int)crewShip.Formation.FormationIndex : data.FormationIndex));

        if (returningHero)
        {
            authorityMigrator.PromoteReturnedPlayer(agent);
        }
        else if (isOwnHero)
        {
            Mission.Current.MainAgent = agent;
        }
        else if (isOwnAgent)
        {
            // One of our own troops arriving as a spawn record. It spawned AI-controlled and locally driven
            // (never an interpolated puppet — we are its authority the moment it registers below), so wake its
            // AI exactly as the adopt/reinforcement paths do or it stands idle. If our
            // hero died while we were gone, the leaderless-control path (ChargeLeaderlessOwnTroops) charges
            // these formations at our deployment finish, exactly as it does for a fresh leaderless spawn.
            AgentAiWaker.Wake(agent);
        }
        else
        {
            // Keep the puppet un-paused so it follows its owner's movement even while THIS client is still in its
            // own deployment freeze (native deployment sets Mission.AllowAiTicking=false and AI-pauses agents). A
            // mid-battle joiner spawns these puppets while deploying into an ALREADY-LIVE battle; left paused, the
            // puppet never walks the small per-tick deltas its owner sends (AgentData.Apply only teleports on >1u
            // jumps), so the whole live battle looks frozen until the joiner clicks Start Battle. Mirrors the
            // adopt and reinforcement paths, which un-pause too.
            agent.SetIsAIPaused(false);
        }

        bool agentRegistered = registry.TryRegisterAgent(
            riderControllerId,
            data.OriginalOwnerControllerId,
            data.MovementScopeId,
            data.AgentId,
            data.MovementId,
            agent,
            pendingAuthority?.Revision ?? data.AuthorityRevision);
        if (agentRegistered) discardedFormationAgentIds.Remove(data.AgentId);
        if (agentRegistered && handoff != null
            && data.OwnerControllerId == handoff.ReturningControllerId
            && data.AuthorityRevision == handoff.Previous.AuthorityRevision + 1)
            appliedPlayerHandoffs.Add(data.AgentId);
        if (!agentRegistered)
        {
            DiscardPendingFormations(data.AgentId);
            Logger.Error(
                "[BattleDesync] Spawned puppet remained unregistered: kind=rider agentId={AgentId} " +
                "owner={Owner} originalOwner={OriginalOwner} movementIdentity={Scope}/{MovementId} " +
                "agentIndex={AgentIndex} character={CharacterId} ownAgent={OwnAgent}",
                data.AgentId,
                data.OwnerControllerId,
                data.OriginalOwnerControllerId,
                data.MovementScopeId,
                data.MovementId,
                agent.Index,
                data.CharacterId,
                isOwnAgent);
        }
        if (data.IsRunningAway)
            puppetRoutApplier?.ApplyFleeing(agent);
        if (data.HasCurrentEquipment)
            data.CurrentEquipment.Apply(agent);
        if (agentRegistered && registry.TryGetAgentInfo(data.AgentId, out var spawnedInfo))
            spawnedInfo.RecordSiegeGrant(data.SiegeEquipmentGrant, data.SiegeEquipmentGrantRevision);

        // The owner registered its cavalry's horse with its own network id; our engine spawned a matching
        // horse implicitly (same equipment) inside SpawnAgent. Register OUR copy under the same id, so mount
        // hits route by the horse's identity and its death broadcast finds it. No casualty record — a horse
        // is not a roster troop. If the puppet unexpectedly spawned on foot, the id just stays unmapped here
        // and hits on the (nonexistent) horse can't occur anyway.
        if (data.MountAgentId != Guid.Empty)
        {
            if (agent.MountAgent is Agent mount)
            {
                bool mountRegistered = registry.TryRegisterAgent(
                    mountControllerId,
                    data.MountOriginalOwnerControllerId,
                    data.MountMovementScopeId,
                    data.MountAgentId,
                    data.MountMovementId,
                    mount,
                    pendingMountAuthority?.Revision ?? data.MountAuthorityRevision);
                if (!mountRegistered)
                {
                    Logger.Error(
                        "[BattleDesync] Spawned puppet remained unregistered: kind=mount agentId={AgentId} " +
                        "riderAgentId={RiderAgentId} owner={Owner} originalOwner={OriginalOwner} " +
                        "movementIdentity={Scope}/{MovementId} agentIndex={AgentIndex} character={CharacterId}",
                        data.MountAgentId,
                        data.AgentId,
                        data.OwnerControllerId,
                        data.MountOriginalOwnerControllerId,
                        data.MountMovementScopeId,
                        data.MountMovementId,
                        mount.Index,
                        data.CharacterId);
                }
            }
            else
                Logger.Warning("[BattleSync] Spawn record for {AgentId} carries mount {MountId} but the puppet spawned unmounted", data.AgentId, data.MountAgentId);
        }

        // Key the casualty on the troop's CHARACTER through the object manager (never a raw StringId).
        objectManager.TryGetId(character, out var troopCharacterId);
        casualties.Record(data.AgentId, data.MapEventPartyId, data.TroopSeed, troopCharacterId);

        // A retained record of a departed host can drain after the migration sweep. Every peer moves
        // the late registry entries to the current host; only that host revives the rider as battle AI.
        if (isRetainedFormerHostRecord && agentRegistered && handoff == null)
        {
            // A retained rider may be using a horse whose separate authority is still present.
            bool adoptMount = mountControllerId == riderControllerId;
            authorityMigrator?.ApplyLateSpawnedPuppet(
                agent,
                data.AgentId,
                adoptMount ? agent.MountAgent : null,
                adoptMount ? data.MountAgentId : Guid.Empty);
        }

        Logger.Debug("[BattleSync] Spawned puppet {Char} (agent {AgentId}, ownAgent={Own})", data.CharacterId, data.AgentId, isOwnAgent);
        slotsAvailable -= slotsNeeded;
        return true;
    }

    // Reliable refreshes can arrive on either side of the original catch-up or local departure action.
    private bool MergeSpawnAuthority(BattleAgentSpawnData data)
    {
        string originalOwner = data.OriginalOwnerControllerId ?? data.OwnerControllerId;
        string movementScope = data.MovementScopeId ?? originalOwner;
        string mountOwner = data.MountOwnerControllerId ?? data.OwnerControllerId;
        string mountOriginalOwner = data.MountOriginalOwnerControllerId ?? originalOwner;
        string mountScope = data.MountMovementScopeId ?? movementScope;
        if (!CanMergeAgentAuthority(data.AgentId, data.OwnerControllerId, data.AuthorityRevision,
                originalOwner, movementScope, data.MovementId)
            || !CanMergeAgentAuthority(data.MountAgentId, mountOwner, data.MountAuthorityRevision,
                mountOriginalOwner, mountScope, data.MountMovementId)) return false;

        return MergeAgentAuthority(data.AgentId, data.OwnerControllerId, data.AuthorityRevision,
                originalOwner, movementScope, data.MovementId)
            && MergeAgentAuthority(data.MountAgentId, mountOwner, data.MountAuthorityRevision,
                mountOriginalOwner, mountScope, data.MountMovementId);
    }

    private bool CanMergeAgentAuthority(
        Guid agentId, string controllerId, long revision, string originalOwner, string movementScopeId, ushort movementId)
    {
        if (agentId == Guid.Empty) return true;
        if (string.IsNullOrEmpty(controllerId) || revision < 0) return false;
        if (coopMissionComponent.AgentRegistry.TryGetAgentInfo(agentId, out var info))
            return info.OriginalOwner == originalOwner && info.MovementScopeId == movementScopeId
                && info.MovementId == movementId
                && (revision != info.AuthorityRevision || controllerId == info.CurrentAuthority);
        lock (pendingPuppetLock)
            return !pendingAuthorities.TryGetValue(agentId, out var authority)
                || (authority.OriginalOwner == originalOwner && authority.MovementScopeId == movementScopeId
                    && authority.MovementId == movementId
                    && (revision != authority.Revision || controllerId == authority.ControllerId));
    }

    private bool MergeAgentAuthority(
        Guid agentId, string controllerId, long revision, string originalOwner, string movementScopeId, ushort movementId)
    {
        if (agentId == Guid.Empty) return true;
        if (string.IsNullOrEmpty(controllerId) || revision < 0) return false;
        var registry = coopMissionComponent.AgentRegistry;
        if (registry.TryGetAgentInfo(agentId, out var info))
        {
            if (info.OriginalOwner != originalOwner || info.MovementScopeId != movementScopeId || info.MovementId != movementId)
                return false;
            if (revision == info.AuthorityRevision) return controllerId == info.CurrentAuthority;
            if (revision < info.AuthorityRevision) return true;
            bool wasOwn = session.IsOwn(info.CurrentAuthority);
            if (!registry.TryTransferAuthority(controllerId, agentId, revision)) return false;

            Agent agent = info.Agent;
            if (agent == null || !agent.IsActive()) return true;
            coopMissionComponent.AgentMovementHandler.Interpolator.Forget(agent);
            if (wasOwn && !session.IsOwn(controllerId) && !agent.IsMount)
            {
                agent.Controller = AgentControllerType.None;
                agent.SetIsAIPaused(false);
            }
            else if (!wasOwn && session.IsOwn(controllerId) && session.IsLocalHost && !agent.IsMount)
            {
                authorityMigrator?.ApplyLateSpawnedPuppet(agent, agentId, null, Guid.Empty);
            }
            return true;
        }

        lock (pendingPuppetLock)
        {
            if (pendingAuthorities.TryGetValue(agentId, out var authority))
            {
                if (authority.OriginalOwner != originalOwner || authority.MovementScopeId != movementScopeId
                    || authority.MovementId != movementId) return false;
                if (revision == authority.Revision && controllerId != authority.ControllerId) return false;
                if (revision > authority.Revision)
                {
                    authority.FormationIndex = null;
                    authority.FormationShipId = Guid.Empty;
                    authority.ControllerId = controllerId;
                    authority.Revision = revision;
                }
            }
            else
            {
                pendingAuthorities.Add(agentId,
                    new PendingAuthority(controllerId, revision, originalOwner, movementScopeId, movementId));
            }
            RetainPendingFormation(agentId, pendingAuthorities[agentId]);
        }
        return true;
    }

    private void Handle_PeerEntered(MessagePayload<NetworkMissionPeerEntered> payload)
    {
        if (payload.What.InstanceId != null && payload.What.InstanceId != session.InstanceId) return;
        GameThread.RunSafe(() =>
        {
            lock (withdrawnControllerLock)
            {
                // Re-entry clears current withdrawal, but former-host lineage stays for retained records
                // that can still drain after the controller returns.
                withdrawnControllers.Remove(payload.What.ControllerId);
                disconnectedControllers.Remove(payload.What.ControllerId);
            }
        });
    }

    private void Handle_PeerLeft(MessagePayload<MissionPeerLeft> payload)
    {
        MarkControllerWithdrawn(payload.What.ControllerId, payload.What.InstanceId, disconnected: false);
    }

    private void Handle_PeerDisconnected(MessagePayload<MissionPeerDisconnected> payload)
    {
        string controllerId = payload.What.ControllerId;
        MarkControllerWithdrawn(controllerId, payload.What.InstanceId, disconnected: true);
        if (payload.What.InstanceId != null && payload.What.InstanceId != session.InstanceId) return;
        if (!session.IsHostController(controllerId))
            TransferPendingAuthority(controllerId, session.HostControllerId, sweepAbsentControllers: false);
    }

    private void Handle_BattleHostMigrated(MessagePayload<BattleHostMigrated> payload)
    {
        if (payload.What.MapEventId != session.InstanceId) return;
        string newHost = payload.What.NewHostControllerId;
        if (string.IsNullOrEmpty(newHost)) newHost = session.OwnControllerId;
        TransferPendingAuthority(payload.What.PreviousHostControllerId, newHost, sweepAbsentControllers: true);
    }

    private void TransferPendingAuthority(string previousController, string newController, bool sweepAbsentControllers)
    {
        if (string.IsNullOrEmpty(newController)) return;
        GameThread.RunSafe(() =>
        {
            var previousControllers = new HashSet<string> { previousController };
            if (sweepAbsentControllers)
                lock (withdrawnControllerLock) previousControllers.UnionWith(withdrawnControllers);
            lock (pendingPuppetLock)
            {
                foreach (var data in pendingPuppets)
                {
                    TransferPendingAgentAuthority(data.AgentId, data.OwnerControllerId, data.AuthorityRevision,
                        previousControllers, newController);
                    TransferPendingAgentAuthority(data.MountAgentId, data.MountOwnerControllerId ?? data.OwnerControllerId,
                        data.MountAuthorityRevision, previousControllers, newController);
                }
            }
        }, context: nameof(TransferPendingAuthority));
    }

    private void TransferPendingAgentAuthority(
        Guid agentId, string controllerId, long revision, HashSet<string> previousControllers, string newController)
    {
        if (agentId == Guid.Empty) return;
        var authority = GetPendingAuthority(agentId, revision);
        string currentController = authority?.ControllerId ?? controllerId;
        if (currentController == newController || !previousControllers.Contains(currentController)) return;
        if (authority == null) return;
        authority.ControllerId = newController;
        authority.Revision++;
    }

    private PendingAuthority GetPendingAuthority(Guid agentId, long recordRevision)
    {
        return pendingAuthorities.TryGetValue(agentId, out var authority) && authority.Revision >= recordRevision
            ? authority
            : null;
    }

    private void MarkControllerWithdrawn(string controllerId, string instanceId, bool disconnected)
    {
        if (string.IsNullOrEmpty(controllerId)) return;
        if (instanceId != null && instanceId != session.InstanceId) return;
        bool wasHost = session.IsHostController(controllerId);
        // Disconnects retain fielded troops; graceful withdrawals remove the player's own party.
        GameThread.RunSafe(() =>
        {
            lock (withdrawnControllerLock)
            {
                withdrawnControllers.Add(controllerId);
                if (disconnected) disconnectedControllers.Add(controllerId);
                else disconnectedControllers.Remove(controllerId);
                if (wasHost) withdrawnHostControllers.Add(controllerId);
            }
            var withdrawnHandoffs = new List<Guid>();
            foreach (var pair in playerHandoffs)
                if (pair.Value.ReturningControllerId == controllerId)
                    withdrawnHandoffs.Add(pair.Key);
            foreach (var agentId in withdrawnHandoffs)
            {
                playerHandoffs.Remove(agentId);
                appliedPlayerHandoffs.Remove(agentId);
            }
            var retainedAgentIds = new List<Guid>();
            var withdrawnMountOwners = !disconnected && !wasHost
                ? new HashSet<string> { controllerId }
                : null;
            lock (pendingPuppetLock)
            {
                pendingPuppets.RemoveAll(data =>
                {
                    if (withdrawnHandoffs.Contains(data.AgentId))
                    {
                        DiscardPendingFormations(data.AgentId);
                        return true;
                    }
                    if (!disconnected && IsPlayerPartyRecord(data, controllerId))
                    {
                        DiscardPendingFormations(data.AgentId);
                        return true;
                    }
                    var authority = GetPendingAuthority(data.AgentId, data.AuthorityRevision);
                    string riderController = authority?.ControllerId ?? data.OwnerControllerId;
                    if (riderController != controllerId)
                    {
                        // A retreater's horse stays with the foreign rider, matching registered mount cleanup.
                        if (withdrawnMountOwners != null)
                            TransferPendingAgentAuthority(data.MountAgentId,
                                data.MountOwnerControllerId ?? data.OwnerControllerId,
                                data.MountAuthorityRevision, withdrawnMountOwners, riderController);
                        return false;
                    }
                    bool remove = !disconnected && (!wasHost || IsPlayerPartyRecord(data, controllerId));
                    if (remove) DiscardPendingFormations(data.AgentId);
                    else retainedAgentIds.Add(data.AgentId);
                    return remove;
                });
            }

            if (retainedAgentIds.Count > 0)
            {
                lock (withdrawnControllerLock)
                    retainedFormerHostAgentIds.UnionWith(retainedAgentIds);
            }
            PrunePendingAuthorities();
        });
    }

    // [Game thread] A withdrawn player's party stays withdrawn even after its agents changed holder.
    private bool IsWithdrawnPlayerParty(BattleAgentSpawnData data)
    {
        string controllerId;
        lock (pendingPuppetLock)
            controllerId = GetPendingAuthority(data.AgentId, data.AuthorityRevision)?.ControllerId ?? data.OwnerControllerId;
        bool wasHost;
        lock (withdrawnControllerLock)
        {
            foreach (var withdrawn in withdrawnControllers)
                if (!disconnectedControllers.Contains(withdrawn) && IsPlayerPartyRecord(data, withdrawn))
                    return true;
            if (!withdrawnControllers.Contains(controllerId)) return false;
            if (disconnectedControllers.Contains(controllerId)) return false;
            wasHost = withdrawnHostControllers.Contains(controllerId);
        }

        return !wasHost || IsPlayerPartyRecord(data, controllerId);
    }

    private bool IsRetainedFormerHostRecord(BattleAgentSpawnData data)
    {
        bool isDepartedHost;
        lock (withdrawnControllerLock)
        {
            if (retainedFormerHostAgentIds.Contains(data.AgentId)) return true;
            isDepartedHost = withdrawnControllers.Contains(data.OwnerControllerId)
                && (withdrawnHostControllers.Contains(data.OwnerControllerId)
                    || disconnectedControllers.Contains(data.OwnerControllerId));
        }

        bool disconnected;
        lock (withdrawnControllerLock) disconnected = disconnectedControllers.Contains(data.OwnerControllerId);
        if (!isDepartedHost || (!disconnected && IsPlayerPartyRecord(data, data.OwnerControllerId))) return false;

        lock (withdrawnControllerLock)
            retainedFormerHostAgentIds.Add(data.AgentId);
        return true;
    }

    // [Game thread] Match a spawn record to the controller's player party. The hero check covers a record
    // whose MapEventParty id was unavailable when it was captured.
    private bool IsPlayerPartyRecord(BattleAgentSpawnData data, string controllerId)
    {
        if (!playerManager.TryGetPlayer(controllerId, out var player)) return false;

        if (data.MapEventPartyId != null
            && objectManager.TryGetObject<MapEventParty>(data.MapEventPartyId, out var mapEventParty)
            && objectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var mobileParty)
            && mapEventParty?.Party == mobileParty?.Party)
        {
            return true;
        }

        return objectManager.TryGetObject<Hero>(player.HeroId, out var hero)
            && objectManager.TryGetObject<CharacterObject>(data.CharacterId, out var character)
            && character.IsHero
            && character.HeroObject == hero;
    }

    private sealed class PendingAuthority
    {
        public string ControllerId;
        public long Revision;
        public int? FormationIndex;
        /// <summary>The hull <see cref="FormationIndex"/> was the owner's formation of, or empty.</summary>
        public Guid FormationShipId;
        public readonly string OriginalOwner;
        public readonly string MovementScopeId;
        public readonly ushort MovementId;

        public PendingAuthority(
            string controllerId, long revision, string originalOwner, string movementScopeId, ushort movementId)
        {
            ControllerId = controllerId;
            Revision = revision;
            OriginalOwner = originalOwner;
            MovementScopeId = movementScopeId;
            MovementId = movementId;
        }
    }

    private bool LocalDeploymentBlocksSpawn(bool isOwnAgent)
    {
        if (deployment.IsCommitted)
            return false;

        var controller = Mission.Current?.GetMissionBehavior<DeploymentMissionController>();
        return controller != null && (isOwnAgent || !controller.TeamSetupOver);
    }

    public void DrainPendingPuppets()
    {
        if (Mission.Current == null || Mission.Current.DefenderTeam == null) return;
        ApplyPendingPlayerHandoffs();

        ApplyPendingFormations();

        BattleAgentSpawnData[] pending;
        lock (pendingPuppetLock)
        {
            if (pendingPuppets.Count == 0) return;
            int count = Math.Min(MaxBufferedSpawnsPerTick, pendingPuppets.Count);
            pending = new BattleAgentSpawnData[count];
            for (int i = 0; i < count; i++)
            {
                int heroIndex = pendingPuppets.FindIndex(IsPlayerHeroRecord);
                int index = heroIndex >= 0 ? heroIndex : 0;
                pending[i] = pendingPuppets[index];
                pendingPuppets.RemoveAt(index);
            }
        }

        SpawnBatch(pending);
        ApplyPendingFormations();
        PrunePendingAuthorities();
    }

    private bool WaitForSiege(Guid agentId, string reason)
    {
        if (warnedSiegeWait.Add(agentId))
            Logger.Warning("[BattleSync] Returned hero {AgentId} waiting for {Reason}", agentId, reason);
        return false;
    }

    private void SpawnOrBufferPuppet(BattleAgentSpawnData data, ref int slotsAvailable, SpawnBatchPurpose? purpose)
    {
        bool buffered = false;
        // One bad record must not abort the batch, and buffering it again would throw every tick.
        try
        {
            buffered = !TrySpawnPuppetNow(data, ref slotsAvailable, refreshFormation: purpose.HasValue,
                isFreshCatchUp: purpose == SpawnBatchPurpose.CatchUp);
            if (buffered)
                lock (pendingPuppetLock) pendingPuppets.Add(data);
        }
        catch (Exception e)
        {
            DiscardPendingFormations(data.AgentId);
            Logger.Error(e, "[BattleSync] Failed to spawn puppet {AgentId}; dropping it", data.AgentId);
        }

        if (!session.IsLocalHost) return;
        if (buffered)
        {
            returnTracker.BufferReturningTroop(session.InstanceId, data.Side, data.MapEventPartyId, data.TroopSeed);
            return;
        }

        // A death can finish a retry without fielding the troop.
        bool fielded = coopMissionComponent.AgentRegistry.TryGetAgentInfo(data.AgentId, out _);
        returnTracker.ResolveReturningTroop(session.InstanceId, data.Side, data.MapEventPartyId, data.TroopSeed, fielded);
    }

    private void PrunePendingAuthorities()
    {
        lock (pendingPuppetLock)
        {
            if (pendingAuthorities.Count == 0) return;
            var pendingIds = new HashSet<Guid>();
            foreach (var data in pendingPuppets)
            {
                pendingIds.Add(data.AgentId);
                pendingIds.Add(data.MountAgentId);
            }
            foreach (Guid agentId in new List<Guid>(pendingAuthorities.Keys))
                if (!pendingIds.Contains(agentId)) pendingAuthorities.Remove(agentId);
        }
    }

    private IEnumerable<BattleAgentSpawnData> PlayerHeroesFirst(IEnumerable<BattleAgentSpawnData> agents)
    {
        foreach (var data in agents)
            if (IsPlayerHeroRecord(data)) yield return data;
        foreach (var data in agents)
            if (!IsPlayerHeroRecord(data)) yield return data;
    }

    private bool IsPlayerHeroRecord(BattleAgentSpawnData data)
    {
        if (data == null || string.IsNullOrEmpty(data.OwnerControllerId)) return false;
        return playerManager.TryGetPlayer(data.OwnerControllerId, out var player)
            && player.CharacterObjectId == data.CharacterId;
    }

    // The PartyBase for a battle party id (a MapEventParty object-manager id), used for a puppet's origin.
    private PartyBase ResolvePuppetParty(string mapEventPartyId)
    {
        if (mapEventPartyId != null && objectManager.TryGetObject<MapEventParty>(mapEventPartyId, out var mapEventParty))
            return mapEventParty?.Party;
        return null;
    }

    // Any involved party of the given side, for a spawn record whose own party never resolved here.
    private static PartyBase ResolveFallbackParty(BattleSideEnum side)
    {
        var mapEvent = MobileParty.MainParty?.MapEvent;
        if (mapEvent == null || side == BattleSideEnum.None) return null;

        foreach (var involved in mapEvent.GetMapEventSide(side).Parties)
        {
            if (involved?.Party != null) return involved.Party;
        }

        return null;
    }

    private MissionEquipment ResolveMissionEquipment(MissionEquipmentData data)
    {
        var missionEquipment = new MissionEquipment();
        if (data == null || data.WeaponSlots.Count == 0) return null;

        for (EquipmentIndex equipmentIndex = EquipmentIndex.WeaponItemBeginSlot; equipmentIndex < EquipmentIndex.NumAllWeaponSlots; equipmentIndex++)
        {
            if (!missionWeaponDataMapper.TryResolve(
                    data.WeaponSlots[(int)equipmentIndex],
                    out MissionWeapon weapon))
            {
                return null;
            }

            missionEquipment._weaponSlots[(int)equipmentIndex] = weapon;
        }
        return missionEquipment;
    }
}
