using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using GameInterface.Services.Entity;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Time.UI;
using GameInterface.Services.UI.PlayerNameplates;
using LiteNetLib;
using Missions.Agents;
using Missions.Agents.Handlers;
using Missions.Data;
using Missions.Messages;
using Missions.Hideouts;
using Missions.Services.Network;
using SandBox.Missions.MissionLogics.Hideout;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.Core;
using TaleWorlds.Localization;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

/// <summary>
/// Per-mission P2P controller for a field battle — the battle counterpart to
/// <see cref="Taverns.CoopLocationsController"/>. Attached to a freshly opened battle mission by
/// <see cref="CoopBattleBehaviorAttacher"/> (from the coop launcher, or from <c>BattleMissionEntryPatch</c>
/// on the native OpenBattleMission path).
/// <para>
/// This class is the COMPOSITION ROOT only: it wires the per-battle components (each owning its message
/// subscriptions and one responsibility) around the shared <see cref="BattleSession"/> and
/// <see cref="CasualtyAttributionMap"/>, and fans the native <see cref="TaleWorlds.MountAndBlade.MissionBehavior"/>
/// lifecycle out to them. The behavior itself lives in the parts:
/// <list type="bullet">
/// <item><see cref="BattleInstanceLifecycle"/> — mesh connect + relay announce on entry/leave.</item>
/// <item><see cref="OwnedAgentReplicator"/> — owner-side spawn capture, joiner catch-up, deployment reveal.</item>
/// <item><see cref="OwnedFormationReplicator"/> — queued formation changes and panic clear coverage.</item>
/// <item><see cref="AgentDeathReporter"/> / <see cref="PuppetDeathApplier"/> — owner death broadcast + server
/// casualty; peer-side puppet kill.</item>
/// <item><see cref="PuppetSpawner"/> — peer-side puppet spawn/buffer/drain.</item>
/// <item><see cref="BattleDamageRouter"/> — puppet hits routed to and applied by the owner.</item>
/// <item><see cref="BattlePartyWithdrawal"/> / <see cref="BattleAuthorityMigrator"/> — player-party withdrawal; host migration.</item>
/// <item><see cref="ReinforcementFielder"/> — the host fields new AI parties mid-battle.</item>
/// <item><see cref="SupplyProgressReporter"/> / <see cref="BattleResultCommitter"/> — server ledger + result report.</item>
/// <item><see cref="BattleDeploymentCoordinator"/> — deployment activation ("any client" NPC release) and the
/// own-party reveal gate.</item>
/// </list>
/// </para>
/// </summary>
public class CoopBattleController : CoopMissionController
{
    private static readonly ILogger Logger = LogManager.GetLogger<CoopBattleController>();

    /// <summary>Shared per-battle context: instance id, own controller id, host checks.</summary>
    public IBattleSession Session { get; }

    /// <summary>Deployment activation + reveal state (exposed for the join catch-up and tests).</summary>
    public IBattleDeploymentCoordinator Deployment { get; }
    public IArmyDeploymentControls ArmyDeployment { get; }
    public IArmyPlanCoordinator ArmyPlans { get; }
    public IArmyCombat ArmyCombat { get; }
    public IArmyHealthReplicator ArmyHealth { get; }
    private readonly IArmyMembers members;
    private readonly IArmyRoster armyRoster;
    private readonly IArmyRecovery armyRecovery;
    private readonly ArmyReadyInquiry armyReadyInquiry;

    /// <summary>Reports a concluded battle's result to the campaign server.</summary>
    public IBattleResultCommitter ResultCommitter { get; }

    /// <summary>Reports final siege engine state before the shared result is applied.</summary>
    public ISiegeEngineStateReporter SiegeEngineStateReporter { get; }

    /// <summary>The per-battle parts a naval battle builds its ship services on.</summary>
    public BattleContext Context { get; }

    private readonly IBattleInstanceLifecycle lifecycle;
    private readonly IBattleHealthReporter healthReporter;
    private readonly IOwnedAgentReplicator replicator;
    private readonly IOwnedFormationReplicator formationReplicator;
    private readonly IAgentDeathReporter deathReporter;
    private readonly IAgentRoutReporter routReporter;
    private readonly IPuppetSpawner puppetSpawner;
    private readonly IPuppetDeathApplier puppetDeathApplier;
    private readonly IPuppetRoutApplier puppetRoutApplier;
    private readonly IBattleDamageRouter damageRouter;
    private readonly IBattleAuthorityMigrator authorityMigrator;
    private readonly IReinforcementFielder reinforcementFielder;
    private readonly ISiegeEngineDeploymentReplicator siegeEngineDeployment;
    private readonly ISiegeMachineStateReplicator siegeMachineState;
#if DEBUG
    internal ISiegeMachineStateReplicator DebugSiegeMachineState => siegeMachineState;
    internal bool DebugEndConditionHoldReleased => endConditionHoldReleased;
#endif
    private readonly ISiegeWeaponFireReplicator siegeWeaponFire;
    private readonly IBattleHostRegistry hostRegistryRef;
    private NetworkBattleResultSnapshot? pendingResultSnapshot;

    // Whether the pre-live hold on vanilla's battle-end checks has been lifted (see OnMissionTick).
    private bool endConditionHoldReleased;
    // Long enough for the horse to lose its gait; the experiment showed a halted horse stays still once resumed.
    private const float HaltedMountSeconds = 0.75f;
    private Agent haltedMount;
    private float haltedMountUntil;
    private readonly ISupplyProgressReporter supplyReporter;
    private readonly BattleTeamDiagnostics diagnostics = new BattleTeamDiagnostics();
    private readonly IPuppetVisibilityDiagnostics visibilityDiagnostics;

    // Answer BattleSpawnGate.HeroAgentAuthorityProbe for paths in GameInterface (e.g. HeroExtensions.IsHealthControlledByThisInstance)
    private readonly Func<Hero, bool?> heroAgentAuthorityProbe;
    internal MissionMapTimeView MapTimeView { get; }
    internal PlayerNameplateMissionView PlayerNameplateView { get; }
#if DEBUG
    internal SiegeInteractionDebugBehavior SiegeInteractionDebugBehavior { get; }
#endif

    public CoopBattleController(
        IBattleNetwork network,
        INetwork relayNetwork,
        IMessageBroker messageBroker,
        IControllerIdProvider controllerIdProvider,
        IObjectManager objectManager,
        IPlayerManager playerManager,
        ICoopMissionComponent coopMissionComponent,
        INetworkWorldItemRegistry worldItemRegistry,
        IBattleHostRegistry hostRegistry,
        IAgentFormationAssigner formationAssigner,
        IOwnedFormationReplicatorFactory formationReplicatorFactory,
        IMissionContext missionContext,
        IHostEpochPolicy hostEpochPolicy,
        IBattleAgentBudget agentBudget,
        IGuardedHitWindow guardedHitWindow,
        IAgentNativeMountState agentNativeMountState,
        IPuppetMountStateRepairer puppetMountStateRepairer,
        IBattleAgentSpawnBatchCodec spawnBatchCodec,
        IBattleDamageDataMapper battleDamageDataMapper,
        IMissionWeaponDataMapper missionWeaponDataMapper,
        ISiegeGateHitApplier siegeGateHitApplier,
        IRangedSiegeWeaponPresentation rangedSiegeWeaponPresentation,
        ISiegeLadderPresentation siegeLadderPresentation,
        IBattleTeamResolver teamResolver,
        IBattleAgentFader agentFader,
        IBattlePlayerPartyResolver playerParties,
        MissionMapTimeView mapTimeView,
#if DEBUG
        SiegeInteractionDebugBehavior siegeInteractionDebugBehavior,
#endif
        PlayerNameplateMissionView playerNameplateView)
        : base(
            network,
            messageBroker,
            objectManager,
            coopMissionComponent,
            missionContext,
            Missions.Agents.Handlers.MovementCadenceProfile.Battle)
    {
        MapTimeView = mapTimeView;
        PlayerNameplateView = playerNameplateView;
#if DEBUG
        SiegeInteractionDebugBehavior = siegeInteractionDebugBehavior;
#endif

        var session = new BattleSession(controllerIdProvider, hostRegistry);
        Session = session;
        coopMissionComponent.WeaponDropHandler.ConfigureLocalHostProvider(
            () => session.IsLocalHost);
        var casualties = new CasualtyAttributionMap();

        var registry = coopMissionComponent.AgentRegistry;
        var armyReserves = new ArmyReserves(registry, casualties);
        var rosterMembers = new ArmyMembership(session, playerManager);
        members = rosterMembers;
        var supply = new ArmySupply(network, session, armyReserves, CoopTroopSupplierRegistry.GetSuppliers);
        armyRecovery = new ArmyRecovery(network, messageBroker, session, members, registry, armyReserves,
            hostEpochPolicy, AbortDeployment);
        armyRoster = new ArmyRoster(network, messageBroker, session, rosterMembers, registry, spawnBatchCodec, armyReserves,
            armyRecovery, supply, missionContext, AbortDeployment);
        ArmyCombat = new ArmyCombat(members, armyReserves, EnqueueArmyAction, army =>
            new ArmyCommand(session, coopMissionComponent, formationAssigner, members, army));
        ArmyPlans = new ArmyPlanCoordinator(network, messageBroker, session, hostEpochPolicy, members, armyRoster,
            armyRecovery, supply, ArmyCombat);
        armyReadyInquiry = new ArmyReadyInquiry(ArmyPlans);
        ArmyDeployment = new ArmyDeployment(messageBroker, session, registry, formationAssigner,
            armyRecovery, members, armyRoster, armyReserves, ArmyPlans, () => ArmyCombat.Command,
            EnqueueArmyAction, FinishArmyDeployment);
        var deployment = new BattleDeploymentCoordinator(network, messageBroker, session, ArmyDeployment, playerParties);
        Deployment = deployment;
        coopMissionComponent.AgentMovementHandler.ConfigurePlacement(deployment.IsArmyPreview);
        ArmyHealth = new ArmyHealthReplicator(network, messageBroker, session, registry, members, () => ArmyPlans.AllArmiesActive);

        var resultCommitter = new BattleResultCommitter(network, relayNetwork, session, messageBroker);

        healthReporter = new BattleHealthReporter(relayNetwork, messageBroker, session, registry, members,
            CoopTroopSupplierRegistry.GetSuppliers);
        lifecycle = new BattleInstanceLifecycle(
            network,
            relayNetwork,
            messageBroker,
            objectManager,
            registry,
            worldItemRegistry,
            session,
            missionContext,
            healthReporter);
        deathReporter = new AgentDeathReporter(network, relayNetwork, messageBroker, coopMissionComponent, session, casualties);
        routReporter = new AgentRoutReporter(network, messageBroker, coopMissionComponent, session, casualties, healthReporter);
        puppetRoutApplier = new PuppetRoutApplier(messageBroker, coopMissionComponent, casualties, agentFader, healthReporter);
        puppetDeathApplier = new PuppetDeathApplier(
            messageBroker,
            coopMissionComponent,
            casualties,
            puppetMountStateRepairer);
        reinforcementFielder = new ReinforcementFielder(messageBroker, objectManager, coopMissionComponent, session,
            deployment, formationAssigner, casualties, agentBudget, teamResolver, () => puppetSpawner.GetPendingPuppets());
        OwnedAgentReplicator ownedAgentReplicator = null;
        Action<IReadOnlyCollection<Guid>> authorityChanged = changedAgentIds => ownedAgentReplicator.BroadcastAuthorityRefresh(changedAgentIds);
        var troopWithdrawal = new BattleTroopWithdrawal(coopMissionComponent, healthReporter, casualties);
        var partyWithdrawal = new BattlePartyWithdrawal(coopMissionComponent, session, troopWithdrawal, agentFader, playerParties,
            authorityChanged);
        authorityMigrator = new BattleAuthorityMigrator(relayNetwork, messageBroker, objectManager, playerManager, coopMissionComponent, session, members, deployment, formationAssigner, missionContext, reinforcementFielder,
            partyWithdrawal, playerParties, authorityChanged);
        formationReplicator = formationReplicatorFactory.Create(coopMissionComponent, session, deployment);
        ownedAgentReplicator = new OwnedAgentReplicator(
            network,
            messageBroker,
            objectManager,
            coopMissionComponent,
            session,
            casualties,
            armyRoster,
            ArmyCombat.AssignReinforcement,
            deployment,
            spawnBatchCodec,
            missionWeaponDataMapper,
            authorityMigrator);
        replicator = ownedAgentReplicator;
        puppetSpawner = new PuppetSpawner(
            messageBroker,
            objectManager,
            playerManager,
            coopMissionComponent,
            session,
            casualties,
            members, armyRoster,
            ApplyArmyPuppet,
            deployment,
            formationAssigner,
            agentBudget,
            missionWeaponDataMapper,
            puppetRoutApplier,
            spawnBatchCodec,
            authorityMigrator,
            teamResolver,
            puppetDeathApplier);
        visibilityDiagnostics = new PuppetVisibilityDiagnostics(coopMissionComponent, session, deployment, puppetSpawner);
        damageRouter = new BattleDamageRouter(
            network,
            messageBroker,
            coopMissionComponent,
            session,
            guardedHitWindow,
            agentNativeMountState,
            puppetMountStateRepairer,
            battleDamageDataMapper,
            visibilityDiagnostics,
            members);
        // BR-102 shares one epoch watermark per battle across ArmyRecovery, ArmyPlanCoordinator
        // and the siege replicators. A newer host supersedes the old one for all of them.
        siegeEngineDeployment = new SiegeEngineDeploymentReplicator(network, messageBroker, session, hostEpochPolicy);
        siegeMachineState = new SiegeMachineStateReplicator(network, messageBroker, session, coopMissionComponent.AgentRegistry,
            hostEpochPolicy, rangedSiegeWeaponPresentation, siegeLadderPresentation);
        siegeWeaponFire = new SiegeWeaponFireReplicator(network, messageBroker, coopMissionComponent.AgentRegistry, session, siegeMachineState, siegeGateHitApplier, hostEpochPolicy, rangedSiegeWeaponPresentation);
        supplyReporter = new SupplyProgressReporter(relayNetwork, session);

        hostRegistryRef = hostRegistry;
        ResultCommitter = resultCommitter;
        Context = new BattleContext(session, deployment, coopMissionComponent, hostEpochPolicy, resultCommitter, reinforcementFielder,
            missionContext, troopWithdrawal, partyWithdrawal);
        SiegeEngineStateReporter = new SiegeEngineStateReporter(objectManager, session, hostRegistry, relayNetwork);
        messageBroker.Subscribe<NetworkBattleResultSnapshot>(Handle_BattleResultSnapshot);
        messageBroker.Subscribe<BattleHostAssignmentApplied>(Handle_BattleHostAssigned);

        heroAgentAuthorityProbe = ProbeHeroAgentAuthority;
        BattleSpawnGate.HeroAgentAuthorityProbe = heroAgentAuthorityProbe;

        // Decode order clips during battle setup so the first issued order does not hitch.
        coopMissionComponent.AgentVoiceHandler.WarmUp();
    }

    private static void EnqueueArmyAction(Action action) => GameThread.EnqueueSafe(action, context: nameof(CoopBattleController));

    private void FinishArmyDeployment()
    {
        var handler = Mission.Current?.GetMissionBehavior<DeploymentHandler>();
        if (handler == null)
        {
            Logger.Error("[BattleSync] Missing deployment handler while finishing army deployment for {Instance}", Session.InstanceId);
            return;
        }
        handler.FinishDeployment();
    }

    private void AbortDeployment()
    {
        var reason = new TextObject("{=str_coop_army_sync_failed}Army deployment could not be synchronized. Returning to the map.");
        messageBroker.Publish(this, new ShowLocalizedInformation(reason));
        Mission.Current.EndMission();
    }

    private void ApplyArmyPuppet(CoopAgentInfo info)
    {
        if (members.IsOwnArmyAgent(info.Agent) && !info.Agent.IsMount) armyRoster.RegisterPuppet(info.AgentId);
        ArmyHealth.OnPuppetRegistered(info);
        ArmyCombat.OnPuppetRegistered(info);
    }

    protected override void DisposeMission()
    {
        ReleaseHaltedMount(force: true);
        Cleanup(
            () => messageBroker.Publish(this, new BattleMissionEnded(Session.InstanceId)),
            lifecycle.Dispose,
            healthReporter.Dispose,
            replicator.Dispose,
            formationReplicator.Dispose,
            deathReporter.Dispose,
            routReporter.Dispose,
            puppetSpawner.Dispose,
            puppetDeathApplier.Dispose,
            puppetRoutApplier.Dispose,
            damageRouter.Dispose,
            authorityMigrator.Dispose,
            reinforcementFielder.Dispose,
            siegeEngineDeployment.Dispose,
            () => coopMissionComponent.AgentActionHandler.BindPilotSeats(null, null),
            siegeMachineState.Dispose,
            siegeWeaponFire.Dispose,
            Deployment.Dispose,
            armyReadyInquiry.Dispose,
            ArmyDeployment.Dispose,
            ArmyPlans.Dispose,
            ArmyCombat.Dispose,
            ArmyHealth.Dispose,
            armyRoster.Dispose,
            armyRecovery.Dispose,
            () => messageBroker.Unsubscribe<NetworkBattleResultSnapshot>(Handle_BattleResultSnapshot),
            () => messageBroker.Unsubscribe<BattleHostAssignmentApplied>(Handle_BattleHostAssigned),
            () =>
            {
                if (BattleSpawnGate.HeroAgentAuthorityProbe == heroAgentAuthorityProbe)
                    BattleSpawnGate.HeroAgentAuthorityProbe = null;
                // OnMissionTick sets these each frame; reset them here (their owner) so a stale authority
                // never bleeds into the next siege before the first tick refreshes it.
                SiegeMissionAuthorityGate.IsLocalAuthority = false;
                SiegeMissionAuthorityGate.IsAuthorityKnown = false;
                SiegeMissionAuthorityGate.ResetClaimedMachines();
                BattleConclusionGate.IsInCoopBattleMission = false;
            },
            base.DisposeMission);
    }

    // MISSION-READY (BR-010): the native MissionState.FinishMissionLoading fans Mission.AfterStart() out to
    // the behaviors only once Mission.IsLoadingFinished turned true, so this is the moment this client has
    // FINISHED LOADING the battle mission. Announce it so BattleHostHandler requests the host election —
    // the server's per-battle order becomes the mission-ready order (BR-013), not the entry order, except in a
    // hideout, where it follows the hideout state ready requests. The
    // session began at entry (PlayerEnteredBattle -> BattleInstanceLifecycle), well before loading finishes.
    public override void AfterStart()
    {
        base.AfterStart();

        BattleConclusionGate.IsInCoopBattleMission = true;

        // BR-025: the deployment time limit begins when this player becomes mission-ready — right here.
        Deployment.OnMissionReady();

        if (Session.HasInstance)
        {
            // Battle entry and native mission initialization follow controller construction.
            coopMissionComponent.AgentActionHandler.BindPilotSeats(Session.InstanceId, siegeMachineState);
            messageBroker.Publish(this, new BattleMissionReady(Session.InstanceId));
        }
        else
            Logger.Warning("[BattleHost] Battle mission finished loading with no instance session — cannot announce mission-ready");
    }

    public override void OnMissionTick(float dt)
    {
        // Reliable spawn work is queued before this frame's unreliable movement traffic.
        replicator.FlushSpawnsAndPreviews();
        formationReplicator.FlushPendingFormations();
        base.OnMissionTick(dt);

        // The mission host is the single siege authority (engine deployment and machine simulation);
        // host election can settle after the mission opens, so keep the patch-visible flags current
        // instead of latching them once. Siege missions only, so field battles never touch the gate.
        if (Mission?.IsSiegeBattle == true)
        {
            SiegeMissionAuthorityGate.IsLocalAuthority = Session.IsLocalHost;
            SiegeMissionAuthorityGate.IsAuthorityKnown = hostRegistryRef.TryGet(Session.InstanceId, out _);
        }

        // Route coop mission victories through the server's result-ready completion barrier.
        BattleConclusionGate.IsInCoopBattleMission = true;

        // Register the buffered puppet batch before the one-shot end-condition gate so it can observe both
        // sides as fielded even when a queued terminal event removes every agent on one side this tick.
        puppetSpawner.DrainPendingPuppets();
        replicator.RecoverRetainedPlayerHandoffs(dt);
        authorityMigrator.TickPlayerHandoffs(dt);
        reinforcementFielder.Tick();
        ReleaseHaltedMount(force: false);

        // Vanilla's end checks unlock at the LOCAL deployment finish, but a side whose troops arrive as
        // another client's puppets can be empty long after activation (own-party troops stay withheld
        // until their owner's commit), and the retreat check latches "everyone ran away" on an empty
        // side. Hold the end conditions until the battle is live AND both sides actually field a live
        // agent here. The only exception is a side whose reserve crossed the spawn handler's intentional
        // timeout fallback; that exact side is allowed to start empty so the battle can conclude instead of
        // wedging forever. The release is one-shot, so a later real depletion still concludes normally.
        // Hideout controllers own this switch across their camp/boss phases; enabling it here can resolve the
        // attacker victory after the camp is cleared, before the boss fight has actually concluded.
        if (!endConditionHoldReleased)
        {
            var battleEndLogic = ManagedBattleEndLogic();
            if (battleEndLogic != null)
            {
                bool battleLive = BattleReadyForEndChecks();
                battleEndLogic.ChangeCanCheckForEndCondition(battleLive);
                if (battleLive) endConditionHoldReleased = true;
            }
        }

        // Terminal events can now remove freshly registered puppets without preventing the one-shot gate
        // above from releasing. Vanilla end checks will observe the resulting depletion normally.
        puppetDeathApplier.DrainPendingDeaths();
        puppetRoutApplier.DrainPendingRouts();

        siegeEngineDeployment.DrainPending(dt);
        // Puppets registered this frame need their buffered equipment before pending load requests drain.
        coopMissionComponent.WeaponPickupHandler.RetryPendingSiegeGrants();
        siegeMachineState.Tick(dt);
        siegeWeaponFire.Tick(dt);
        diagnostics.Tick(dt);
        supplyReporter.Tick(dt);

        // BR-025: expire the local deployment time limit (auto-finishes deployment via the native Start
        // Battle path when the game-configured limit elapses; a no-op once deployment has finished).
        Deployment.Tick(dt);
        // Last, so a throw in the sweep can't skip this controller's gameplay ticks.
        visibilityDiagnostics.Tick(dt);
    }

    public override void OnPreDisplayMissionTick(float dt)
    {
        base.OnPreDisplayMissionTick(dt);
        damageRouter.Tick(dt);
    }

    // Whether the battle is live and both sides fielded here, a side whose reserve was abandoned excepted.
    private bool BattleReadyForEndChecks()
    {
        SidesFielded(Mission.Teams, out bool attackerFielded, out bool defenderFielded);
        return ShouldReleaseEndConditionHold(
            Deployment.IsActivated,
            attackerFielded,
            defenderFielded,
            BattleSpawnGate.IsMissingReserveSideAccepted(BattleSideEnum.Attacker),
            BattleSpawnGate.IsMissingReserveSideAccepted(BattleSideEnum.Defender));
    }

    /// <summary>
    /// Whether each side has a team with a live human agent here; puppets qualify, since they join teams like any agent.
    /// Mirrors CoopBattleDepletionPatch's live-agent count; the land and naval end-condition holds both read it.
    /// </summary>
    public static void SidesFielded(IEnumerable<Team> teams, out bool attackerFielded, out bool defenderFielded)
    {
        attackerFielded = false;
        defenderFielded = false;
        foreach (var team in teams)
        {
            if (!team.ActiveAgents.Any(agent => agent.IsHuman)) continue;

            if (team.Side == BattleSideEnum.Attacker) attackerFielded = true;
            else if (team.Side == BattleSideEnum.Defender) defenderFielded = true;
        }
    }

    /// <summary>
    /// Pure release rule for the pre-live end-condition hold. A timeout is a substitute only for the side
    /// whose reserve was deliberately abandoned; it cannot hide that the other side has not fielded yet.
    /// </summary>
    public static bool ShouldReleaseEndConditionHold(
        bool deploymentActivated,
        bool attackerFielded,
        bool defenderFielded,
        bool attackerMissingReserveAccepted,
        bool defenderMissingReserveAccepted)
    {
        return deploymentActivated
            && (attackerFielded || defenderFielded)
            && (attackerFielded || attackerMissingReserveAccepted)
            && (defenderFielded || defenderMissingReserveAccepted);
    }

    internal static bool ShouldManageBattleEndLogic(
        bool hasHideoutMissionController,
        bool hasHideoutAmbushMissionController)
        => !hasHideoutMissionController && !hasHideoutAmbushMissionController;

    // The land end logic this controller drives; null in a naval battle or where a hideout controller owns it.
    private BattleEndLogic ManagedBattleEndLogic()
    {
        bool managed = ShouldManageBattleEndLogic(
            Mission?.GetMissionBehavior<HideoutMissionController>() != null,
            Mission?.GetMissionBehavior<HideoutAmbushMissionController>() != null);
        return managed ? Mission?.GetMissionBehavior<BattleEndLogic>() : null;
    }

    // Ends this client's mission with the host's result by latching what vanilla's MissionEnded reads, because the
    // server already acts on that result and this client's own end checks can miss a retreat the host saw.
    private void ConcludeFromAcceptedResult()
    {
        var battleEndLogic = ManagedBattleEndLogic();
        if (battleEndLogic == null || !ResultCommitter.TryGetResolvedState(out var state)) return;

        // The host counted the defenders falling back to the keep; this client ends the walls the same way.
        if (state == BattleState.DefenderPullBack && battleEndLogic is CoopSiegeWallsEndLogic wallsEnd)
        {
            wallsEnd.AcceptPullBack();
            return;
        }

        if (state != BattleState.AttackerVictory && state != BattleState.DefenderVictory) return;

        bool playerWon = (state == BattleState.AttackerVictory) == (Mission.PlayerTeam.Side == BattleSideEnum.Attacker);
        battleEndLogic._isEnemySideRetreating = playerWon;
        battleEndLogic._isPlayerSideRetreating = !playerWon;
    }

    // Compare current authority with controller id
    private bool? ProbeHeroAgentAuthority(Hero hero)
    {
        if (!coopMissionComponent.AgentRegistry.TryGetHeroAgentInfo(hero, out var info))
            return null;

        return info.CurrentAuthority == Session.OwnControllerId;
    }

    public override void OnAgentRemoved(Agent affectedAgent, Agent affectorAgent, AgentState agentState, KillingBlow killingBlow)
    {
        base.OnAgentRemoved(affectedAgent, affectorAgent, agentState, killingBlow);

        deathReporter.OnAgentRemoved(affectedAgent, affectorAgent, agentState, killingBlow);
        if (agentState is AgentState.Killed or AgentState.Unconscious)
            ArmyCombat.OnFallen(affectedAgent);
        puppetRoutApplier.ForgetRemovedAgent(affectedAgent);
    }

    public override void OnAgentFleeing(Agent affectedAgent)
    {
        base.OnAgentFleeing(affectedAgent);
        // Mission.OnAgentFleeing calls this behavior before Agent.OnFleeing clears the formation.
        try
        {
            formationReplicator.FlushPendingFormationOf(affectedAgent);
        }
        catch (Exception exception)
        {
            Logger.Error(exception, "[BattleSync] Failed to flush formation for fleeing agent {AgentIndex}", affectedAgent.Index);
        }

        bool panicSent = false;
        try
        {
            panicSent = routReporter.TryReportFleeing(affectedAgent);
        }
        catch (Exception exception)
        {
            // Let vanilla finish fleeing so its formation clear still replicates after a failed send.
            Logger.Error(exception, "[BattleSync] Failed to report fleeing agent {AgentIndex}", affectedAgent.Index);
        }
        formationReplicator.SetFleeingClearCovered(affectedAgent, panicSent);
    }

    public override void OnScoreHit(
        Agent affectedAgent,
        Agent affectorAgent,
        WeaponComponentData attackerWeapon,
        bool isBlocked,
        bool isSiegeEngineHit,
        in Blow blow,
        in AttackCollisionData collisionData,
        float damagedHp,
        float hitDistance,
        float shotDifficulty)
    {
        base.OnScoreHit(
            affectedAgent,
            affectorAgent,
            attackerWeapon,
            isBlocked,
            isSiegeEngineHit,
            in blow,
            in collisionData,
            damagedHp,
            hitDistance,
            shotDifficulty);
        coopMissionComponent.CombatHitPresentationHandler.BroadcastAcceptedMeleeBlood(
            affectedAgent,
            affectorAgent,
            in blow,
            in collisionData);
        coopMissionComponent.AgentActionHandler.ObserveBlockedHit(
            affectedAgent,
            affectorAgent,
            isBlocked,
            in blow,
            in collisionData);
    }

    internal bool HasRetainedPlayerAgent(Agent agent) => puppetSpawner.HasRetainedPlayerAgent(agent);

    // The local player just finished their own deployment (Start Battle): the coordinator announces it to the
    // mesh (and marks the battle live if we are the host); on the FIRST commit we reveal the withheld own-party
    // troops at their deployed positions (requirement #4) — inline, on this same game-thread call, before the
    // native un-pause moves them.
    public override void OnDeploymentFinished()
    {
        base.OnDeploymentFinished();
        HaltLocalMount();

        siegeEngineDeployment.MarkLocalDeploymentFinished();

        Deployment.OnLocalDeploymentFinished(replicator.BroadcastOwnDeployedTroops);
        // A player who returns mid-battle fields new troops after the army plan went live. Every peer hands them to
        // their commanders on arrival, so this client must do the same with its own copies.
        ArmyCombat.RefreshLiveAuthority();

        ResultCommitter.ReportAcceptedResult();
        ConcludeFromAcceptedResult();
    }

    // A ridden horse keeps its gait, so the AI must not start our hero's horse toward a stale deployment target.
    private void HaltLocalMount()
    {
        var mount = Mission?.MainAgent?.MountAgent;
        if (mount == null || !mount.IsActive()) return;
        mount.SetIsAIPaused(true);
        haltedMount = mount;
        haltedMountUntil = Mission.CurrentTime + HaltedMountSeconds;
    }

    // Resumes the horse after the halt, at once if the player rides, leaves it or the mission ends.
    private void ReleaseHaltedMount(bool force)
    {
        var mount = haltedMount;
        if (mount == null) return;
        var rider = Mission?.MainAgent;
        if (!force && Mission.CurrentTime < haltedMountUntil && ReferenceEquals(rider?.MountAgent, mount)
            && !rider.MovementInputVector.IsNonZero()) return;
        haltedMount = null;
        if (!mount._isDeleted && mount.IsActive()) mount.SetIsAIPaused(false);
    }

    public override void OnAfterDeploymentFinished()
    {
        base.OnAfterDeploymentFinished();
        Deployment.OnAfterDeploymentFinished();
    }

    // The live fixture only replays to a peer that this mission has actually mapped to a connected P2P link.
    internal bool TryDebugReplayOwnedAgentsToConnectedPeer(string controllerId, out string error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(controllerId))
        {
            error = "the target controller id is empty";
            return false;
        }
        if (!Session.HasInstance || Mission.Current?.GetMissionBehavior<CoopBattleController>() != this)
        {
            error = "there is no active co-op battle mission";
            return false;
        }
        if (Session.IsOwn(controllerId))
        {
            error = "the target must be a remote controller";
            return false;
        }
        if (!missionContext.TryGetPeer(controllerId, out NetPeer peer) ||
            peer.ConnectionState != ConnectionState.Connected)
        {
            error = "the target is not a connected mission peer";
            return false;
        }

        replicator.ReplicateCurrentAgentsTo(controllerId);
        return true;
    }

    protected override void SendJoinInfo(string controllerId)
    {
        void ReplayJoinState()
        {
            replicator.ReplicateCurrentAgentsTo(controllerId);
            // The returner can receive its hero from the server first. Send join info on the same
            // ordered stream after all our agent batches, including when there were none.
            network.Send(controllerId, new NetworkMissionJoinInfo(
                Session.OwnControllerId, isPlayerAlive: true, aiAgentDatas: Array.Empty<CoopAgentSpawnData>()));
            Logger.Information("[BattleSync] Sent join info to {Controller} for instance {Instance}", controllerId, Session.InstanceId);

            siegeEngineDeployment.CatchUpJoiner(controllerId);
            siegeMachineState.CatchUpJoiner(controllerId);
            ArmyPlans.CatchUp(controllerId);
            Deployment.CatchUpJoiner(controllerId);
            Mission?.GetMissionBehavior<CoopHideoutMissionLogic>()?.CatchUpJoiner(controllerId);
            if (Session.IsLocalHost)
                coopMissionComponent.WeaponDropHandler.CatchUpJoiner(controllerId);

            if (Session.IsLocalHost && ResultCommitter.TryGetResolvedState(out var battleState))
            {
                network.Send(controllerId, new NetworkBattleResultSnapshot(
                    Session.InstanceId,
                    Session.OwnControllerId,
                    Session.HostEpoch,
                    battleState));
            }
        }

        // A timed-out blocking run never starts later, so the catch queues the replay again. The shared claim
        // keeps it to one run when the first copy had already started.
        int replayClaimed = 0;
        void ReplayJoinStateOnce()
        {
            if (System.Threading.Interlocked.Exchange(ref replayClaimed, 1) == 0)
                ReplayJoinState();
        }

        // Only an active battle waits and guarantees replay before activation. Before activation an inline
        // commit broadcast may overtake this queued replay; that is safe while activation remains idempotent
        // and puppets spawn unpaused, and avoids blocking while the load-time game-thread queue cannot drain.
        try
        {
            GameThread.RunSafe(
                ReplayJoinStateOnce,
                blocking: Deployment.IsActivated,
                context: nameof(SendJoinInfo));
        }
        catch (TimeoutException e)
        {
            GameThread.RunSafe(ReplayJoinStateOnce, context: nameof(SendJoinInfo));
            Logger.Warning(
                e,
                "[BattleSync] Join replay barrier for {Controller} timed out; the replay is queued again",
                controllerId);
        }
        catch (OperationCanceledException e)
        {
            Logger.Warning(
                e,
                "[BattleSync] Join replay barrier for {Controller} was canceled; the replay is not queued again",
                controllerId);
        }
    }

    protected override void HandleJoinInfo(NetPeer peer, NetworkMissionJoinInfo joinInfo)
    {
        // SendJoinInfo sends this after its agent batches, so it also marks the end of that peer's replay.
        reinforcementFielder.OnAgentReplayReceived(joinInfo.ControllerId);
        Logger.Information("[BattleSync] Received join info from {Controller} (instance {Instance})", joinInfo.ControllerId, Session.InstanceId);
    }

    private void Handle_BattleResultSnapshot(MessagePayload<NetworkBattleResultSnapshot> payload)
    {
        var snapshot = payload.What;
        GameThread.RunSafe(() => TryAcceptResultSnapshot(snapshot), context: nameof(Handle_BattleResultSnapshot));
    }

    private void Handle_BattleHostAssigned(MessagePayload<BattleHostAssignmentApplied> payload)
    {
        if (payload.What.Assignment.MapEventId != Session.InstanceId)
            return;

        GameThread.RunSafe(() =>
        {
            ArmyPlans.OnHostAssigned();
            if (pendingResultSnapshot.HasValue)
                TryAcceptResultSnapshot(pendingResultSnapshot.Value);
        }, context: nameof(Handle_BattleHostAssigned));
    }

    private void TryAcceptResultSnapshot(NetworkBattleResultSnapshot snapshot)
    {
        if (snapshot.InstanceId != Session.InstanceId)
            return;

        if (snapshot.HostEpoch > Session.HostEpoch)
        {
            if (!pendingResultSnapshot.HasValue ||
                snapshot.HostEpoch > pendingResultSnapshot.Value.HostEpoch)
            {
                pendingResultSnapshot = snapshot;
            }

            return;
        }

        if (snapshot.HostEpoch != Session.HostEpoch ||
            !Session.IsHostController(snapshot.HostControllerId))
        {
            ClearAppliedPendingResultSnapshot();
            return;
        }

        ClearAppliedPendingResultSnapshot();
        ResultCommitter.AcceptResolvedState(snapshot.BattleState);
        if (!Deployment.IsCommitted) return;

        // The committer reports a result once per state and host epoch, so a repeated snapshot sends nothing.
        ResultCommitter.ReportAcceptedResult();
        ConcludeFromAcceptedResult();
    }

    private void ClearAppliedPendingResultSnapshot()
    {
        if (pendingResultSnapshot.HasValue &&
            pendingResultSnapshot.Value.HostEpoch <= Session.HostEpoch)
        {
            pendingResultSnapshot = null;
        }
    }

    protected override void LeaveAfterIncompleteUpdateStream()
    {
        var result = Mission.MissionResult;
        if (result != null && BattleResultCommitter.EndsMission(result))
        {
            base.LeaveAfterIncompleteUpdateStream();
            return;
        }

        // The retreat confirmation fires OnBattleEnded before calling RetreatMission.
        Mission.OnEndMissionResult();
    }

    protected override void OnLeaving()
    {
        damageRouter.FlushForMissionEnd();

        var missionResult = Mission.Current?.MissionResult;
        if (missionResult?.BattleResolved == true)
            SiegeEngineStateReporter.ReportConcludedIfHost();
        else
            SiegeEngineStateReporter.ReportOnLeavingIfHost();

        // Retry the result-ready report before tearing the instance down; one already sent at this epoch is skipped.
        ResultCommitter.ReportResolvedResult(missionResult);

        // Retreats are reported separately by OnRetreatMission
        lifecycle.Leave(wasRetreat: false);
    }
}
