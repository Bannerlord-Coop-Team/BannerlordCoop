using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using Missions.Messages;
using GameInterface.Services.Entity;
using GameInterface.Services.Locations;
using GameInterface.Services.Locations.Conversations;
using GameInterface.Services.Locations.Hosting;
using GameInterface.Services.Locations.Messages;
using GameInterface.Services.MapEvents;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Time.UI;
using GameInterface.Services.UI.PlayerNameplates;
using LiteNetLib;
using Missions.Data;
using Missions.Agents.Packets;
using Missions.Locations;
using Missions.Services.Network;
using SandBox;
using SandBox.Missions.MissionLogics;
using Serilog;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.AgentOrigins;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace Missions.Taverns;

public class CoopLocationsController : CoopMissionController, ILocationMissionBehavior, ILocationFightSource
{
    private static readonly ILogger Logger = LogManager.GetLogger<CoopLocationsController>();
    private readonly INetwork relayNetwork;
    private readonly IControllerIdProvider controllerIdProvider;
    private readonly ILocationSession session;
    private readonly LocationFight fight;
    public ILocationFight Fight => fight;
    private readonly ILocationHostRegistry hostRegistry;
    private readonly ILocationOwnedAgentReplicator npcReplicator;
    private readonly ILocationPuppetSpawner npcPuppetSpawner;
    private readonly ILocationControllerWithdrawalState withdrawalState;
    private readonly ILocationPopulationDirector populationDirector;
    private readonly ILocationAuthorityMigrator authorityMigrator;
    private readonly ILocationPartyAgentMap partyAgentMap;
    private readonly IMissionWeaponDataMapper missionWeaponDataMapper;
    private readonly ILocationConversationAgentGuard conversationAgentGuard;
    private readonly ILocationPartyPuppetRegistrar partyPuppetRegistrar;
    private readonly ILocationMissionCharacters missionCharacters;
    private readonly HashSet<Agent> visitors = new();
    private bool announceVisitors;
    private readonly ILocationNpcAuthorityState authorityState;
    internal MissionMapTimeView MapTimeView { get; }
    internal PlayerNameplateMissionView PlayerNameplateView { get; }

    private string instanceId;
    public string VoiceInstanceId => instanceId;
    public CoopLocationsController(
        IBattleNetwork network,
        INetwork relayNetwork,
        IMessageBroker messageBroker,
        IControllerIdProvider controllerIdProvider,
        ILocationHostRegistry hostRegistry,
        ILocationPuppetRosterBinder rosterBinder,
        ILocationNpcRoster roster,
        ILocationNpcHoldRegistry npcHoldRegistry,
        ILocationConversationAgentGuard conversationAgentGuard,
        IBattleAgentBudget agentBudget,
        ILocationAgentSpawnBatchCodec spawnBatchCodec,
        ILocationPartyPuppetRegistrar partyPuppetRegistrar,
        ILocationMissionCharacters missionCharacters,
        ILocationControllerWithdrawalState withdrawalState,
        IMissionContext missionContext,
        IMissionWeaponDataMapper missionWeaponDataMapper,
        ILocationNpcAuthorityState authorityState,
        IObjectManager objectManager,
        ICoopMissionComponent coopMissionComponent,
        MissionMapTimeView mapTimeView,
        PlayerNameplateMissionView playerNameplateView)
        : base(
            network,
            messageBroker,
            objectManager,
            coopMissionComponent,
            missionContext,
            Missions.Agents.Handlers.MovementCadenceProfile.Location)
    {
        MapTimeView = mapTimeView;
        PlayerNameplateView = playerNameplateView;

        this.relayNetwork = relayNetwork;
        this.controllerIdProvider = controllerIdProvider;
        this.hostRegistry = hostRegistry;
        this.missionWeaponDataMapper = missionWeaponDataMapper;
        this.conversationAgentGuard = conversationAgentGuard;
        this.partyPuppetRegistrar = partyPuppetRegistrar;
        this.missionCharacters = missionCharacters;
        this.authorityState = authorityState;
        this.withdrawalState = withdrawalState;
        withdrawalState.Withdrawn += DiscardPendingJoins;

        // Composition-root style (mirrors CoopBattleController): the per-mission session and NPC
        // binding map are SHARED state, so the components are constructed here around single
        // instances instead of DI-resolving them (transient injection would give each its own).
        session = new LocationSession(controllerIdProvider, hostRegistry);
        coopMissionComponent.WeaponDropHandler.ConfigureLocalHostProvider(
            () => session.IsLocalHost);
        var bindingMap = new LocationAgentBindingMap();
        partyAgentMap = new LocationPartyAgentMap();

        npcReplicator = new LocationOwnedAgentReplicator(
            network, messageBroker, objectManager, coopMissionComponent, session, bindingMap, rosterBinder, spawnBatchCodec);
        authorityMigrator = new LocationAuthorityMigrator(
            messageBroker, coopMissionComponent, session, bindingMap, partyAgentMap, missionContext,
            npcHoldRegistry, conversationAgentGuard);
        npcPuppetSpawner = new LocationPuppetSpawner(
            messageBroker, objectManager, coopMissionComponent, session, conversationAgentGuard,
            bindingMap, partyAgentMap, rosterBinder, roster, agentBudget, spawnBatchCodec, authorityMigrator,
            withdrawalState, authorityState);
        fight = new LocationFight(session, relayNetwork, messageBroker, coopMissionComponent.AgentRegistry,
            partyAgentMap, authorityMigrator, npcPuppetSpawner, bindingMap, conversationAgentGuard);
        populationDirector = new LocationPopulationDirector(
            messageBroker, session, bindingMap, npcPuppetSpawner, authorityState, fight.PopulationReady);

        messageBroker.Subscribe<PlayerEnteredLocation>(Handle_PlayerEnteredLocation);
    }

    protected override void DisposeMission()
    {
        Cleanup(
            () => messageBroker.Unsubscribe<PlayerEnteredLocation>(Handle_PlayerEnteredLocation),
            () => withdrawalState.Withdrawn -= DiscardPendingJoins,
            fight.Dispose,
            npcReplicator.Dispose,
            npcPuppetSpawner.Dispose,
            populationDirector.Dispose,
            authorityMigrator.Dispose,
            base.DisposeMission);
    }

    public override void OnMissionTick(float dt)
    {
        // Host: flush captured spawns as batches BEFORE polling movement, so a puppet exists on the
        // receiver before its first movement packet; point-use transitions go out after the spawns
        // on the same reliable stream; then drain any buffered puppets.
        npcReplicator.FlushPendingSpawns();
        npcReplicator.PollPointUsage();
        base.OnMissionTick(dt);

        if (_localAgentRegistered && session.HostControllerId != null)
        {
            missionCharacters.Tick(RequestVisitors, RegisterVisitor, RemoveVisitor);
            if (announceVisitors)
            {
                announceVisitors = false;
                network.SendAll(BuildJoinInfo());
            }
        }

        // Mission.OnAgentCreated fires before the engine assigns Agent.Origin. Re-scan after the native tick so
        // companions spawned dynamically (for example by a passage transition) are registered once their
        // PartyAgentOrigin is available.
        if (_localAgentRegistered)
            TryRegisterLocalPartyAgents();

        npcPuppetSpawner.DrainPendingPuppets();
        fight.Tick();
    }

    // SR-026/SR-041 (V8): the engine's removal virtuals are the host-side despawn capture — no
    // Harmony needed. OnAgentRemoved fires for deaths/knock-outs, OnAgentDeleted when a faded-out
    // agent is deleted (passage exits, churn). NotifyAgentRemoved ignores anything that is not a
    // replicated NPC we own, and the teardown guard keeps a local mission end from broadcasting the
    // whole crowd as despawns (peers handle our departure via mission membership instead).
    public override void OnAgentRemoved(Agent affectedAgent, Agent affectorAgent, AgentState agentState, KillingBlow blow)
    {
        base.OnAgentRemoved(affectedAgent, affectorAgent, agentState, blow);
        if (IsMissionEnding() || BattleSpawnGate.IsReplicatedDeath(affectedAgent)) return;

        var reason = agentState switch
        {
            AgentState.Killed => LocationDespawnReason.Died,
            AgentState.Unconscious => LocationDespawnReason.Unconscious,
            _ => LocationDespawnReason.Removed
        };
        if (reason != LocationDespawnReason.Removed) fight.RecordCasualty(affectedAgent, reason);
        if (TryDespawnOwnedCompanion(affectedAgent, reason)) return;

        npcReplicator.NotifyAgentRemoved(affectedAgent, reason);
    }

    public override void OnAgentDeleted(Agent affectedAgent)
    {
        base.OnAgentDeleted(affectedAgent);
        if (IsMissionEnding() || BattleSpawnGate.IsReplicatedDeath(affectedAgent)) return;
        if (TryDespawnOwnedCompanion(affectedAgent, LocationDespawnReason.Removed)) return;

        npcReplicator.NotifyAgentRemoved(affectedAgent, LocationDespawnReason.Removed);
    }

    private bool IsMissionEnding()
    {
        var mission = Mission.Current;
        return mission == null
            || mission.CurrentState == Mission.State.EndingNextFrame
            || mission.CurrentState == Mission.State.Over;
    }

    // Network callers use this to avoid blocking during loading. The game thread decides when to spawn.
    private volatile bool _localAgentRegistered;
    private bool _instanceRequested;
    private bool _spawningOwnedCompanions;
    // AgentDeathHandler may remove a killed agent from the shared registry before Mission.OnAgentRemoved.
    // Retain companion ids here so passage exits and deaths can still be announced exactly once.
    private readonly Dictionary<Agent, Guid> _ownedCompanionIds = new Dictionary<Agent, Guid>();

    // Join info can arrive before the local interior mission has finished setting up (teams/player
    // agent) — notably on a rejoin, where the kept-alive socket reconnects and delivers the peer's
    // join info almost immediately. Spawning a remote agent into a not-yet-initialized mission corrupts
    // team setup, so buffer early join info and drain it once we are ready (see TryRegisterLocalPartyAgents).
    private readonly List<NetworkMissionJoinInfo> pendingJoinInfos = new();

    public override void OnRenderingStarted()
    {
        // The elected NPC host owns the ambient population, but each player always owns their party companions.
        // Recover any companion roster entry that vanilla's initial accompanying-character pass did not materialize;
        // agents it already spawned are deduped by their shared PartyAgentOrigin.
        SpawnOwnedCompanionRosterAgents();
        TryRegisterLocalPartyAgents();
    }

    public override void OnAgentCreated(Agent agent)
    {
        base.OnAgentCreated(agent);

        // The explicit owner-side roster pass finishes the agent's native location behaviors before registering
        // and announcing it. Avoid re-entering registration from Mission.SpawnAgent midway through that pass.
        if (_spawningOwnedCompanions) return;

        // Some spawn paths already expose the PartyAgentOrigin here; register those immediately. The post-native
        // tick scan is the backstop for the usual engine order where Origin is assigned after this callback.
        if (IsOwnPartyAgent(agent))
        {
            TryRegisterLocalPartyAgents(agent);
        }
    }

    private void SpawnOwnedCompanionRosterAgents()
    {
        Mission mission = Mission.Current;
        Location location = CampaignMission.Current?.Location;
        MissionAgentHandler agentHandler = mission?.GetMissionBehavior<MissionAgentHandler>();
        if (mission == null || location == null || agentHandler == null) return;

        _spawningOwnedCompanions = true;
        int ownedRosterEntries = 0;
        int recoverySpawns = 0;
        using var captureScope = authorityState.SuppressCapture();
        try
        {
            foreach (LocationCharacter locationCharacter in location.GetCharacterList())
            {
                if (!IsOwnPartyCompanion(locationCharacter)) continue;
                ownedRosterEntries++;

                bool alreadySpawned = false;
                foreach (Agent agent in mission.Agents)
                {
                    if (ReferenceEquals(agent.Origin, locationCharacter.AgentOrigin))
                    {
                        alreadySpawned = true;
                        break;
                    }
                }

                if (alreadySpawned)
                {
                    Logger.Information("[LocationCompanion] Roster entry {Character} already has a native mission agent",
                        locationCharacter.Character?.StringId ?? "<null>");
                    continue;
                }

                Logger.Warning("[LocationCompanion] Vanilla did not materialize roster entry {Character}; attempting owner-side recovery spawn in {Location}",
                    locationCharacter.Character?.StringId ?? "<null>", location.StringId);
                Agent companion = agentHandler.SpawnDefaultLocationCharacter(locationCharacter);
                if (companion == null)
                {
                    Logger.Warning("[LocationCompanion] Recovery spawn failed for local companion {Character} in {Location}",
                        locationCharacter.Character?.StringId ?? "<null>", location.StringId);
                }
                else
                {
                    recoverySpawns++;
                    Logger.Information("[LocationCompanion] Recovery spawn created {Character} at {Position}",
                        locationCharacter.Character?.StringId ?? "<null>", companion.Position);
                }
            }
        }
        finally
        {
            _spawningOwnedCompanions = false;
            Logger.Information("[LocationCompanion] Owner roster reconciliation complete for {Location}: ownedRosterEntries={RosterCount}, recoverySpawns={RecoveryCount}",
                location.StringId, ownedRosterEntries, recoverySpawns);
        }
    }

    private static bool IsOwnPartyCompanion(LocationCharacter locationCharacter)
    {
        if (!(locationCharacter?.AgentOrigin is PartyAgentOrigin origin)) return false;
        return origin.Party == PartyBase.MainParty && locationCharacter.Character != CharacterObject.PlayerCharacter;
    }

    private void TryRegisterLocalPartyAgents(Agent newlyCreatedAgent = null)
    {
        Agent mainAgent = Agent.Main;
        Mission mission = Mission.Current;
        if (mainAgent == null || mission == null) return;

        string controllerId = controllerIdProvider.ControllerId;
        var agentRegistry = coopMissionComponent.AgentRegistry;
        bool registryChanged = TryRegisterOwnedAgent(controllerId, mainAgent, "player");

        // Vanilla's LocationEncounter materializes the local player's accompanying companions only on this
        // client. Their native controllers stay AI; registering them here makes the shared movement/action
        // paths treat this node as authoritative while peers keep controller-less puppets.
        foreach (Agent agent in mission.Agents)
        {
            if (ReferenceEquals(agent, mainAgent) || !IsOwnPartyAgent(agent) ||
                !agent.IsActive() || agent.Health <= 0) continue;
            registryChanged |= TryRegisterOwnedAgent(controllerId, agent, "companion");
        }

        // Mission.OnAgentCreated can run before the new agent appears in Mission.Agents on some engine paths.
        // Include the callback argument explicitly; registry deduplication makes this harmless when it is listed.
        if (newlyCreatedAgent != null &&
            !ReferenceEquals(newlyCreatedAgent, mainAgent) &&
            IsOwnPartyAgent(newlyCreatedAgent) &&
            newlyCreatedAgent.IsActive() && newlyCreatedAgent.Health > 0)
        {
            registryChanged |= TryRegisterOwnedAgent(controllerId, newlyCreatedAgent, "companion");
        }

        if (!agentRegistry.TryGetAgentInfo(mainAgent, out _)) return;

        bool becameReady = !_localAgentRegistered;
        _localAgentRegistered = true;

        if (registryChanged)
        {
            // Announce the complete locally-owned party. The receiver dedupes existing ids, so this also handles
            // companions that spawn after the initial player announcement.
            network.SendAll(BuildJoinInfo());
        }

        if (becameReady)
        {
            // NPC puppet spawns wait until the local player agent and mission teams are ready.
            npcPuppetSpawner.NotifyMissionReady();

            // The mission is now set up (player agent + teams exist). Spawn any join info that arrived early.
            DrainPendingJoinInfos();

            if (instanceId != null)
                messageBroker.Publish(this, new LocationMissionReady(instanceId));
        }
    }

    private bool TryRegisterOwnedAgent(string controllerId, Agent agent, string agentType)
    {
        var agentRegistry = coopMissionComponent.AgentRegistry;
        if (agentRegistry.TryGetAgentInfo(agent, out var existingInfo))
        {
            partyAgentMap.Record(existingInfo.AgentId);
            RememberOwnedCompanion(agent, existingInfo.AgentId);
            return false;
        }

        Guid agentId = Guid.NewGuid();
        if (!agentRegistry.TryRegisterAgent(controllerId, agentId, agent)) return false;

        partyAgentMap.Record(agentId);
        RememberOwnedCompanion(agent, agentId);
        Logger.Information("[LocationSync] Registered local {AgentType} {AgentId} for {ControllerId}",
            agentType, agentId, controllerId);
        return true;
    }

    private void RememberOwnedCompanion(Agent agent, Guid agentId)
    {
        if (!ReferenceEquals(agent, Agent.Main))
            _ownedCompanionIds[agent] = agentId;
    }

    private bool TryDespawnOwnedCompanion(Agent agent, LocationDespawnReason reason)
    {
        if (agent == null || !_ownedCompanionIds.TryGetValue(agent, out Guid agentId)) return false;

        conversationAgentGuard.EndConversationWithAgent(agent);
        _ownedCompanionIds.Remove(agent);
        visitors.Remove(agent);
        coopMissionComponent.AgentRegistry.RemoveAgent(agentId);
        network.SendAll(new NetworkDespawnLocationAgents(
            new[] { agentId },
            new[] { (byte)reason },
            new[] { string.Empty }));
        Logger.Information("[LocationSync] Despawned local companion {AgentId} ({Reason})", agentId, reason);
        return true;
    }

    private bool IsKnownPartyAgent(Agent agent)
    {
        if (IsOwnPartyAgent(agent) || visitors.Contains(agent)) return true;

        return coopMissionComponent.AgentRegistry.TryGetAgentInfo(agent, out var info) &&
               partyAgentMap.Contains(info.AgentId);
    }

    internal static bool IsOwnPartyAgent(Agent agent)
    {
        if (agent == null) return false;
        if (ReferenceEquals(agent, Agent.Main)) return true;

        return agent.Origin is PartyAgentOrigin origin && origin.Party == PartyBase.MainParty;
    }

    private void RequestVisitors(Guid requestId, string[] ids)
        => relayNetwork.SendAll(new NetworkLocationCharacters(instanceId, requestId, ids));

    private void RegisterVisitor(Agent agent)
    {
        if (!TryRegisterOwnedAgent(session.OwnControllerId, agent, "visitor"))
            throw new InvalidOperationException("Failed to register visiting agent");
        visitors.Add(agent);
        announceVisitors = true;
    }

    private void RemoveVisitor(Agent agent)
    {
        visitors.Remove(agent);
        TryDespawnOwnedCompanion(agent, LocationDespawnReason.Removed);
    }

    private void DiscardPendingJoins(string controllerId)
        => pendingJoinInfos.RemoveAll(join => join.ControllerId == controllerId);

    private void DrainPendingJoinInfos()
    {
        foreach (var join in pendingJoinInfos) ProcessJoinInfo(join);
        pendingJoinInfos.Clear();
    }

    // The interior mission was opened locally. This controller is attached to the mission by the
    // OpenIndoorMission postfix BEFORE the event is published, so it is the live, mission-scoped owner
    // of the P2P connection. The instance id is derived locally from (settlement, location): the
    // server creates the instance on the first NAT punch, so no separate assignment round-trip is
    // needed and both co-located clients independently compute the same id.
    private void Handle_PlayerEnteredLocation(MessagePayload<PlayerEnteredLocation> payload)
    {
        // OpenIndoorMission fires several times per entry; connect once per mission.
        if (_instanceRequested) return;

        var data = payload.What;

        if (LocationInstanceId.TryDerive(objectManager, data.Settlement, data.Location, out var derivedInstanceId) == false)
        {
            Logger.Warning("[LocationSync] Could not derive instance id for settlement '{Settlement}' location '{Location}' — skipping instance request",
                data.Settlement?.StringId ?? "<null>", data.Location?.StringId ?? "<null>");
            return;
        }

        _instanceRequested = true;
        Logger.Information("[LocationSync] Requesting P2P instance {InstanceId}", derivedInstanceId);

        network.Start();

        instanceId = derivedInstanceId;
        session.TryBegin(instanceId);

        // A fresh mission has no host yet: drop any assignment left from a PREVIOUS visit to this
        // settlement (the server clears only its own entry when an instance empties), or a stale
        // host would read as "previous host" and fake a migration when the new election lands. It also
        // keeps the authority state from confirming a stale host when BeginMission activates the instance.
        hostRegistry.Remove(instanceId);

        // Native population spawning is suppressed on every client until the server's host assignment
        // confirms who runs it (SR-013).
        authorityState.BeginMission(instanceId, IsKnownPartyAgent);

        network.ConnectToInstance(instanceId);
        coopMissionComponent.AgentRegistry.Clear();

        relayNetwork.SendAll(new NetworkMissionEntered(controllerIdProvider.ControllerId, instanceId, missionContext.Generation));
        Logger.Information("[Relay] Announced MissionEntered for instance {Instance}", instanceId);
    }

    private NetworkMissionJoinInfo BuildJoinInfo()
    {
        Agent mainAgent = Agent.Main;
        bool isPlayerAlive = mainAgent != null && mainAgent.Health > 0;
        var agents = new List<CoopAgentSpawnData>();

        foreach (var agentInfo in coopMissionComponent.AgentRegistry.GetAgents(controllerIdProvider.ControllerId))
        {
            Agent agent = agentInfo.Agent;
            // The local controller may also be the elected ambient-NPC host. Those agents have their own
            // NetworkSpawnLocationAgents catch-up path with roster bindings; never leak them into party join info.
            bool visitor = visitors.Contains(agent);
            if (agent == null || (!visitor && !IsOwnPartyAgent(agent)) || !(agent.Character is CharacterObject character)) continue;
            if (!ReferenceEquals(agent, mainAgent) && (!agent.IsActive() || agent.Health <= 0)) continue;
            if (!objectManager.TryGetIdWithLogging(character, out var characterObjectId)) continue;

            agents.Add(new CoopAgentSpawnData(
                agentInfo.AgentId,
                characterObjectId,
                agent.Position,
                agent.Health,
                isPlayer: ReferenceEquals(agent, mainAgent),
                hasMount: agent.HasMount,
                missionEquipmentData: PackMissionEquipmentData(agent.Equipment),
                currentEquipment: new AgentEquipmentData(agent),
                locationEquipment: visitor ? agent.SpawnEquipment : null));
        }

        return new NetworkMissionJoinInfo(
            controllerIdProvider.ControllerId,
            isPlayerAlive,
            agents.ToArray()
        );
    }

    protected override void SendJoinInfo(string controllerId)
    {
        Logger.Debug("Sending join request");

        if (_localAgentRegistered == false)
        {
            Logger.Information("[LocationSync] Skipping join info to {Controller} — local party not registered yet (will re-announce on render)", controllerId);
            return;
        }

        NetworkMissionJoinInfo request = null;
        GameThread.RunSafe(() => request = BuildJoinInfo(), blocking: true);
        if (request == null) return;

        network.Send(controllerId, request);
        Logger.Information("Sent Join Request for {PlayerID} to {Controller}", request.ControllerId, controllerId);

        // The population host includes NPCs currently fighting under another player's control.
        npcReplicator.ReplicateCurrentAgentsTo(controllerId);
        if (session.IsLocalHost)
            coopMissionComponent.WeaponDropHandler.CatchUpJoiner(controllerId);
    }

    protected override void OnLeaving()
    {
        missionCharacters.Clear();
        authorityState.EndMission();
        relayNetwork.SendAll(new NetworkMissionLeft(controllerIdProvider.ControllerId, instanceId));
        // Stop first: PlayerLeftLocation clears the peer mappings and stream marks the socket still uses.
        network.Stop();
        messageBroker.Publish(this, new PlayerLeftLocation());
    }

    protected override void HandleJoinInfo(NetPeer netPeer, NetworkMissionJoinInfo joinInfo)
    {
        // Queue and discard on the same game-thread FIFO as departure and re-entry. Do not block loading.
        GameThread.RunSafe(() =>
        {
            if (withdrawalState.IsWithdrawn(joinInfo.ControllerId, out _)) return;
            if (_localAgentRegistered) ProcessJoinInfo(joinInfo);
            else pendingJoinInfos.Add(joinInfo);
        }, blocking: _localAgentRegistered, context: nameof(HandleJoinInfo));
    }

    private void ProcessJoinInfo(NetworkMissionJoinInfo joinInfo)
    {
        foreach (var agentData in joinInfo.AiAgentData ?? Array.Empty<CoopAgentSpawnData>())
        {
            ProcessAgent(joinInfo.ControllerId, agentData);
        }
    }

    private void ProcessAgent(string controllerId, CoopAgentSpawnData agentData)
    {
        if (agentData.AgentId == Guid.Empty)
        {
            Logger.Warning("[LocationSync] Join info from {ControllerId} has no agent id — skipping", controllerId);
            return;
        }

        // Record party identity before dedupe. An ambient spawn batch from the elected host can race this
        // join record; even if that batch won and attached an NPC binding, migration must still despawn this
        // player/companion instead of adopting it as settlement population.
        partyAgentMap.Record(agentData.AgentId);

        // Keep spawn and registration in one queued action. A host-authority population replay can be in
        // the same game-thread drain and must not see the spawned puppet before the registry can identify it.
        GameThread.RunSafe(
            () => ProcessAgentOnGameThread(controllerId, agentData),
            blocking: true,
            context: nameof(ProcessAgent));
    }

    private void ProcessAgentOnGameThread(string controllerId, CoopAgentSpawnData agentData)
    {
        // Only a former host's population survives. Its party and scripted visitors leave together.
        if (withdrawalState.IsWithdrawn(controllerId, out _)) return;
        var agentRegistry = coopMissionComponent.AgentRegistry;

        // Dedupe across all peers: NAT punch can yield more than one connection to the same remote
        // client, delivering its join info multiple times. Only spawn one agent per id.
        if (npcPuppetSpawner.IsTombstoned(agentData.AgentId)) return;
        if (agentRegistry.TryGetAgentInfo(agentData.AgentId, out _))
        {
            // On a clean rejoin this should NOT fire — if it does, the leaver's agent was left in the
            // registry on leave/disconnect (stale collection), which blocks the re-spawn.
            Logger.Information("[LocationSync] Agent {AgentID} already registered — skipping spawn (expected only for duplicate NAT connections, NOT on rejoin)", agentData.AgentId);
            return;
        }

        if (!objectManager.TryGetObjectWithLogging(agentData.CharacterObjectId, out CharacterObject characterObject))
            return;

        Logger.Information("Spawning {AgentType} called {AgentName}({AgentID}) from {Peer}",
            agentData.IsPlayer == true ? "Player" : "Agent",
            characterObject?.Name?.ToString() ?? "<unresolved>", agentData.AgentId, controllerId);

        bool registered = partyPuppetRegistrar.TrySpawnAndRegister(
            () => SpawnAgentOnGameThread(
                agentData.Position,
                characterObject,
                agentData.HasMount,
                agentData.Health,
                agentData.MissionEquipmentData,
                agentData.HasCurrentEquipment ? agentData.CurrentEquipment : (AgentEquipmentData?)null,
                agentData.LocationEquipment),
            agentRegistry,
            controllerId,
            agentData.AgentId,
            out Agent newAgent);

        if (!registered)
        {
            if (newAgent == null)
            {
                Logger.Error("[LocationSync] Failed to spawn remote agent {AgentID}", agentData.AgentId);
            }
            else
            {
                bool hideMount = newAgent.HasMount && newAgent.MountAgent != null && newAgent.MountAgent.IsActive();
                newAgent.FadeOut(true, hideMount);
                Logger.Error("[LocationSync] Failed to register remote agent {AgentID} — removed duplicate spawn", agentData.AgentId);
            }
            return;
        }

        Logger.Information("[LocationSync] Spawned + registered remote agent {AgentID} at {Pos} (mission '{Scene}')",
            agentData.AgentId, newAgent.Position, Mission.Current?.SceneName);
    }

    private Agent SpawnAgentOnGameThread(
        Vec3 startingPos,
        CharacterObject character,
        bool hasMount = false,
        float health = -1f,
        MissionEquipmentData missionEquipmentData = null,
        AgentEquipmentData? currentEquipment = null,
        Equipment locationEquipment = null)
    {
        // Skip this spawn if the remote hero hasn't fully synced. Building the agent
        // requires a usable character for body properties and equipment.
        if (LooksUsable(character) == false)
        {
            Logger.Warning("[LocationSync] Skipping remote agent spawn because CharacterObject '{Name}' is unresolved.",
                character?.StringId ?? "<null>");
            return null;
        }

        try
        {
            // The player may have left between receiving the join info and this running.
            if (Mission.Current == null) return null;

            // The owner sends the live mount state because companions can spawn mounted in village centers.
            var settlement = Settlement.CurrentSettlement;
            bool useBattleEquipment = ShouldUseBattleEquipment(
                settlement?.IsVillage == true,
                settlement?.SettlementComponent is RetirementSettlementComponent);

            AgentBuildData agentBuildData = new AgentBuildData(character);
            agentBuildData.BodyProperties(character.GetBodyPropertiesMax());
            agentBuildData.InitialPosition(startingPos);
            agentBuildData.Team(locationEquipment != null ? Team.Invalid : Mission.Current.PlayerAllyTeam);
            agentBuildData.InitialDirection(Vec2.Forward);
            agentBuildData.NoHorses(ShouldDisableHorses(hasMount));
            agentBuildData.Equipment(locationEquipment ?? (useBattleEquipment
                ? character.FirstBattleEquipment
                : character.FirstCivilianEquipment));
            MissionEquipment missionEquipment = ResolveMissionEquipment(missionEquipmentData);
            if (missionEquipment != null)
                agentBuildData.MissionEquipment(missionEquipment);
            agentBuildData.TroopOrigin(new SimpleAgentOrigin(character, -1, null, default));
            agentBuildData.Controller(AgentControllerType.None);
            if (character.HeroObject?.MapFaction != null)
            {
                agentBuildData.ClothingColor1(character.HeroObject.MapFaction.Color);
                agentBuildData.ClothingColor2(character.HeroObject.MapFaction.Color2);
            }

            Agent agent;
            // Remote party puppets are not host-owned NPCs and must not be captured for replication.
            using (authorityState.SuppressCapture())
            {
                agent = Mission.Current.SpawnAgent(agentBuildData);
            }

            if (locationEquipment != null)
            {
                var component = agent.GetComponent<CampaignAgentComponent>();
                if (component != null && component.AgentNavigator == null) component.CreateAgentNavigator();
            }
            if (health > 0)
                agent.Health = health;
            if (currentEquipment.HasValue)
                currentEquipment.Value.Apply(agent);
            agent.FadeIn();
            return agent;
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "[LocationSync] Build/spawn failed for character '{Name}'", character?.StringId ?? "<null>");
            return null;
        }
    }

    private MissionEquipmentData PackMissionEquipmentData(MissionEquipment equipment)
    {
        if (equipment == null) return null;

        var weaponSlots = new List<MissionWeaponData>();
        for (EquipmentIndex index = EquipmentIndex.WeaponItemBeginSlot;
             index < EquipmentIndex.NumAllWeaponSlots;
             index++)
        {
            if (!missionWeaponDataMapper.TryPack(
                    equipment[index],
                    out MissionWeaponData weapon))
            {
                return null;
            }

            weaponSlots.Add(weapon);
        }
        return new MissionEquipmentData(weaponSlots);
    }

    private MissionEquipment ResolveMissionEquipment(MissionEquipmentData data)
    {
        if (data?.WeaponSlots == null ||
            data.WeaponSlots.Count != (int)EquipmentIndex.NumAllWeaponSlots)
        {
            return null;
        }

        var equipment = new MissionEquipment();
        for (EquipmentIndex index = EquipmentIndex.WeaponItemBeginSlot;
             index < EquipmentIndex.NumAllWeaponSlots;
             index++)
        {
            MissionWeaponData weapon = data.WeaponSlots[(int)index];
            if (weapon == null) continue;
            if (!missionWeaponDataMapper.TryResolve(
                    weapon,
                    out MissionWeapon resolvedWeapon))
            {
                return null;
            }

            equipment._weaponSlots[(int)index] = resolvedWeapon;
        }
        return equipment;
    }

    internal static bool ShouldDisableHorses(bool hasMount) => !hasMount;

    internal static bool ShouldUseBattleEquipment(bool isVillage, bool isRetirementLocation)
        => isVillage || isRetirementLocation;

    // Cheap, non-throwing pre-filter for the common "unresolved remote hero" case, so the normal
    // path does not rely on a thrown exception (which trips first-chance break in the debugger).
    private static bool LooksUsable(CharacterObject character)
    {
        if (character == null) return false;
        try
        {
            return character.Culture != null && character.Race >= 0;
        }
        catch
        {
            return false;
        }
    }
}
