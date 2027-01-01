using Common;
using Common.Logging;
using Coop.Api.Messaging;
using GameInterface.Services.MapEvents;
using Missions.Agents.Extensions;
using Missions.Messages;
using Serilog;
using System;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

/// <summary>
/// Releases NPC AI after the first deployment finish and any required army plans are active.
/// Own-party and army troops stay out of public spawn batches until the local commit.
/// </summary>
public interface IBattleDeploymentCoordinator : IDisposable
{
    /// <summary>True once the battle is live: the NPC AI was released, or the host's broadcast recorded it as released.</summary>
    bool IsActivated { get; }

    /// <summary>True once the local player has committed deployment (the withheld own-party troops were revealed).</summary>
    bool IsCommitted { get; }

    /// <summary>
    /// [Game thread] Whether vanilla's team setup has fielded the mission's initial troops and ships: its deployment
    /// controller finished team setup or is gone. False without a mission.
    /// </summary>
    bool IsTeamSetupOver { get; }

    /// <summary>Withhold own-party and own-army spawns from public replication until commit.</summary>
    bool ShouldWithhold(Agent agent);

    /// <summary>Whether the agent belongs to the local player's party or army, which stay private until commit.</summary>
    bool IsPrivateDeployment(Agent agent);

    /// <summary>Whether the agent is an army troop that only the leader's layout may place until commit.</summary>
    bool IsArmyPreview(Agent agent);

    /// <summary>
    /// The local player finished their own deployment (Start Battle): announce it to the mesh, mark the battle
    /// live if we are the host, and charge our own troops when no player agent leads them. On the first commit,
    /// invoke <paramref name="replicateCommittedTroops"/> before either marker is sent. Returns true only for
    /// that first commit.
    /// </summary>
    bool OnLocalDeploymentFinished(Action replicateCommittedTroops = null);

    /// <summary>After native completion: hold AI while another army still deploys, and pause our hero's horse for a moment.</summary>
    void OnAfterDeploymentFinished();

    /// <summary>This client was just promoted to host (migration): release the adopted NPCs if the battle is live.</summary>
    void OnPromotedToHost();

    /// <summary>
    /// Catch a joining <paramref name="controllerId"/> up on the ACTIVATION state. NetworkBattleActivated is a
    /// one-shot broadcast sent when the battle went live, so a client that joins afterward never heard it and
    /// would otherwise sit at activated=false — its puppets stay frozen through its own deployment (they aren't
    /// un-paused; see the puppet spawn path) and a later promotion to host wouldn't release the NPCs it adopts
    /// (<see cref="OnPromotedToHost"/> gates on activation). Any already-activated peer re-tells the joiner;
    /// the receipt is idempotent. A no-op while the battle is not live.
    /// </summary>
    void CatchUpJoiner(string controllerId);

    /// <summary>
    /// This client became MISSION-READY (finished loading the battle mission): start its local deployment
    /// time limit (BR-025). The clock is per-player and local — each client times its own deployment.
    /// </summary>
    void OnMissionReady();

    /// <summary>
    /// Flushes private army deployment on the game thread. Army members wait for Ready regardless of
    /// the local timer. Other players use the native finish path when the BR-025 time limit expires.
    /// </summary>
    void Tick(float dt);
}

/// <inheritdoc cref="IBattleDeploymentCoordinator"/>
public class BattleDeploymentCoordinator : IBattleDeploymentCoordinator
{
    private static readonly ILogger Logger = LogManager.GetLogger<BattleDeploymentCoordinator>();

    private readonly IBattleNetwork network;
    private readonly IMessageBroker messageBroker;
    private readonly IBattleSession session;

    private readonly IBattleDeploymentActivator activator = new BattleDeploymentActivator();

    // BR-025: the pure per-player deployment time limit gate, fed elapsed time by the mission tick, and the
    // expiry side effect — invoking the native deployment finish (a seam so headless tests can observe the
    // expiry driving the same commit path as a manual finish; the default is the real native call). The seam
    // reports back whether the finish committed, could not run yet (retry), or can never run (unavailable), so
    // the timer only disarms on a terminal outcome — see BR-025 retry semantics in Tick.
    private readonly IBattleDeploymentTimer deploymentTimer;
    private readonly Func<DeploymentAutoFinishResult> finishNativeDeployment;
    private readonly Action<Action> enqueueDeferred;

    // BR-025: logged once when the limit first expires, so the per-tick retry loop (while reserves are still
    // spawning) does not spam the log until the finish actually commits.
    private bool autoFinishRequested;
    private bool autoFinishPending;

    // Requirement #4 "hidden everywhere until deployed": own-party spawns are withheld from peers until the
    // local deployment commit (spawned locally so they can be placed, but not replicated); this latch is the
    // whole reveal gate. After commit nothing is withheld: own-party reinforcements replicate at once.
    private bool committed;

    // Whether the engine deployer (the mission host) has announced its deployment finished — the moment its
    // engine placements are final on this client. Our siege tactic re-latches once both this and the local
    // commit have happened.
    private bool deployerFinished;

    private readonly IArmyDeployment armyDeployment;
    private readonly IBattlePlayerPartyResolver playerParties;

    // Idle ridden horses were seen setting off at Start Battle after a leader returned before Ready, for a reason
    // not yet known. Remove this pause once that cause is fixed.
    private const float HaltedMountSeconds = 0.75f;
    private Agent haltedMount;
    private float haltedMountUntil;

    public BattleDeploymentCoordinator(
        IBattleNetwork network,
        IMessageBroker messageBroker,
        IBattleSession session,
        IArmyDeployment armyDeployment,
        IBattlePlayerPartyResolver playerParties,
        IBattleDeploymentTimer deploymentTimer = null,
        Func<DeploymentAutoFinishResult> finishNativeDeployment = null,
        Action<Action> enqueueDeferred = null)
    {
        this.armyDeployment = armyDeployment;
        this.playerParties = playerParties;
        this.network = network;
        this.messageBroker = messageBroker;
        this.session = session;
        this.deploymentTimer = deploymentTimer ?? new BattleDeploymentTimer();
        this.finishNativeDeployment = finishNativeDeployment ?? FinishNativeDeployment;
        this.enqueueDeferred = enqueueDeferred
            ?? (action => GameThread.EnqueueSafe(action, context: "BattleDeploymentCoordinator.AutoFinishDeployment"));

        // Clients announce when they finish deploying; the host releases the NPC AI on the first announcement
        // from any client and broadcasts that the battle is live (so a migrated host knows to release the NPCs
        // it adopts).
        messageBroker.Subscribe<NetworkBattleDeploymentFinished>(Handle_NetworkBattleDeploymentFinished);
        messageBroker.Subscribe<NetworkBattleActivated>(Handle_NetworkBattleActivated);
    }

    public void Dispose()
    {
        ReleaseHaltedMount();
        autoFinishPending = false;
        messageBroker.Unsubscribe<NetworkBattleDeploymentFinished>(Handle_NetworkBattleDeploymentFinished);
        messageBroker.Unsubscribe<NetworkBattleActivated>(Handle_NetworkBattleActivated);
    }

    public bool IsActivated => activator.IsActivated;

    public bool IsCommitted => committed;

    public bool IsTeamSetupOver
    {
        get
        {
            var mission = Mission.Current;
            if (mission == null) return false;

            // The deployment controller removes itself once deployment finishes, long after its team setup.
            var controller = mission.GetMissionBehavior<DeploymentMissionController>();
            return controller == null || controller.TeamSetupOver;
        }
    }

    // Army members receive private previews while other peers see only the committed deployment.
    public bool ShouldWithhold(Agent agent) => !committed && IsPrivateDeployment(agent);

    public bool IsPrivateDeployment(Agent agent) =>
        playerParties.IsLocalPartyAgent(agent) || armyDeployment.IsOwnArmyAgent(agent);

    public bool IsArmyPreview(Agent agent) => !committed && armyDeployment.IsOwnArmyAgent(agent);

    // [All clients] The local player just finished their own deployment (Start Battle): the native
    // FinishDeployment un-paused our own troops and handed us our hero.
    public bool OnLocalDeploymentFinished(Action replicateCommittedTroops = null)
    {
        // The deployment finished (manually, or via this very gate's expiry) — the time limit no longer
        // applies (BR-025). Disarming here also covers the native auto-finish paths (e.g. a leaderless
        // rejoiner skipping the Order of Battle), which reach us through the same behavior fan-out.
        autoFinishPending = false;
        deploymentTimer.OnDeploymentFinished();

        // Commit and replicate the withheld troops before announcing deployment. Both messages use the same
        // ReliableOrdered stream, so a peer cannot accept the marker while this army is still behind it.
        bool firstCommit = !committed;
        if (firstCommit)
        {
            committed = true;
            try
            {
                replicateCommittedTroops?.Invoke();
            }
            catch
            {
                committed = false;
                throw;
            }

            if (deployerFinished) RelatchSiegeTactic();
        }

        network.SendAll(new NetworkBattleDeploymentFinished(session.OwnControllerId));

        // If WE are the host, that same native FinishDeployment also released our NPCs — record the battle as
        // live (ignoring later finishes) and tell everyone; no release needed.
        if (!armyDeployment.WaitingForArmies && activator.OnLocalDeploymentFinished(session.IsLocalHost))
            network.SendAll(new NetworkBattleActivated(session.InstanceId));

        if (Agent.Main == null && armyDeployment.Army == null)
            ChargeLeaderlessOwnTroops();

        Logger.Information("[BattleSync] Local deployment finished (host={IsHost}, activated={Active})",
            session.IsLocalHost, activator.IsActivated);

        return firstCommit;
    }

    // Pauses our hero's horse for a moment at Start Battle, as a live pause stopped the observed drift.
    private void HaltLocalMount()
    {
        ReleaseHaltedMount();
        var mission = Mission.Current;
        var mount = mission?.MainAgent?.MountAgent;
        if (!mount.IsLive()) return;
        mount.SetIsAIPaused(true);
        haltedMount = mount;
        haltedMountUntil = mission.CurrentTime + HaltedMountSeconds;
    }

    // The pause ends when its time is up, the player gives movement input or our hero leaves that horse.
    private void TickHaltedMount()
    {
        if (haltedMount == null) return;
        var mission = Mission.Current;
        var rider = mission?.MainAgent;
        bool expired = mission == null || mission.CurrentTime >= haltedMountUntil;
        bool leftHorse = !ReferenceEquals(rider?.MountAgent, haltedMount);
        bool playerMoves = rider != null && rider.MovementInputVector.LengthSquared > 0.0001f;
        if (expired || leftHorse || playerMoves) ReleaseHaltedMount();
    }

    // Never leaves a horse paused, whatever ended the halt.
    private void ReleaseHaltedMount()
    {
        var mount = haltedMount;
        haltedMount = null;
        if (mount.IsLive()) mount.SetIsAIPaused(false);
    }

    public void OnAfterDeploymentFinished()
    {
        // Native completion can release AI while a different army is still placing troops.
        if (session.IsLocalHost && armyDeployment.WaitingForArmies)
            Mission.Current.AllowAiTicking = false;
        // After vanilla's unpause and Player handback, so neither undoes the pause.
        HaltLocalMount();
    }

    public void OnPromotedToHost()
    {
        // If the battle was already live when we were promoted, release the NPC AI we just adopted — a still-
        // deploying new host has AI ticking off, which would otherwise hold them frozen even though they were
        // moving under the previous host. If the battle was not live yet, the gate holds.
        if (activator.OnPromotedToHost())
            ActivateNpcAi();
    }

    public void CatchUpJoiner(string controllerId)
    {
        if (!activator.IsActivated) return;

        network.Send(controllerId, new NetworkBattleActivated(session.InstanceId));
        Logger.Information("[BattleSync] Told joining {Controller} the battle is already activated", controllerId);
    }

    public void OnMissionReady() => deploymentTimer.OnMissionReady();

    // [Game thread — CoopBattleController.OnMissionTick] BR-025: the countdown is driven by the mission tick
    // (never a background Timer — those hang the single-threaded harness when they touch the broker/network).
    // Once the limit expires the timer fires on EVERY tick (not just once) until the native finish actually
    // commits or reports it can never run: a single no-op finish — e.g. the limit elapsing while reserves are
    // still inside the spawn handler's hold, so TeamSetupOver is false — must not lose the auto-finish forever.
    // The seam's outcome feeds straight back to the timer, which disarms only on a terminal (non-Retry) result.
    public void Tick(float dt)
    {
        TickHaltedMount();
        // A host that already deployed gets no remote finish from an entirely absent army.
        if (committed && !activator.IsActivated && session.IsLocalHost && !armyDeployment.WaitingForArmies)
            ActivateAfterDeployment();
        if (armyDeployment.Army != null)
        {
            if (!committed) armyDeployment.Flush(dt);
            return;
        }
        if (autoFinishPending || !deploymentTimer.Tick(dt)) return;

        if (!autoFinishRequested)
        {
            autoFinishRequested = true;
            Logger.Information("[BattleSync] Deployment time limit expired — auto-finishing the local deployment (BR-025)");
        }

        // Native finish removes both deployment behaviors. Defer it until Mission.OnTick has finished
        // reverse-indexing MissionBehaviors, otherwise the shortened list makes its next index invalid.
        autoFinishPending = true;
        enqueueDeferred(FinishDeferredDeployment);
    }

    private void FinishDeferredDeployment()
    {
        if (!autoFinishPending) return;

        autoFinishPending = false;
        DeploymentAutoFinishResult result = finishNativeDeployment();
        deploymentTimer.OnAutoFinishResult(result);
    }

    // [Game thread] BR-025 expiry: finish the local deployment through the SAME native entry point the
    // deployment UI's Start Battle button funnels into — the button chain is OrderOfBattleVM.ExecuteBeginMission
    // → MissionGauntletOrderOfBattleUIHandler.OnBeginMission → MissionGauntletSingleplayerOrderUIHandler
    // .OnBeginMission → MissionOrderDeploymentControllerVM.ExecuteBeginMission → DeploymentHandler
    // .FinishDeployment() (virtual: the siege subclass adds its deployment-point cleanup) →
    // DeploymentMissionController.FinishDeployment(). That native call un-pauses our troops at their current
    // positions, hands us our hero, and fans MissionBehavior.OnDeploymentFinished out — which re-enters
    // CoopBattleController.OnDeploymentFinished → this coordinator's OnLocalDeploymentFinished, so the mesh
    // announce (BR-024 activation input) and the first-commit reveal (BR-023) run exactly as a manual finish.
    // Outcomes (fed back to the timer, which disarms only on a terminal one):
    //  - Unavailable (permanent disarm): no DeploymentMissionController — either the mission never had a
    //    deployment phase (the behaviors were never attached), or the controller REMOVED ITSELF when deployment
    //    already finished (its presence == the local player is still deploying); and no DeploymentHandler is
    //    attached. Neither can ever be auto-finished, so retrying would spin forever.
    //  - Retry (stay armed): TeamSetupOver is false — the limit elapsed while the teams are still being set up
    //    (reserves still inside CoopBattleMissionSpawnHandler's hold). This is transient; disarming here (as the
    //    original one-shot did) would leave the AFK player never auto-finished once setup completes, so we ask
    //    again on the next tick.
    //  - Finished (permanent disarm): the native FinishDeployment was queued for the next game-loop pump;
    //    its fan-out re-enters OnLocalDeploymentFinished, so the announce/activation/reveal follow exactly
    //    as a manual finish.
    private static DeploymentAutoFinishResult FinishNativeDeployment()
    {
        var mission = Mission.Current;
        var deploymentController = mission?.GetMissionBehavior<DeploymentMissionController>();
        if (deploymentController == null)
        {
            Logger.Information("[BattleSync] Deployment limit expiry: no active deployment phase — nothing to auto-finish");
            return DeploymentAutoFinishResult.Unavailable;
        }

        if (!deploymentController.TeamSetupOver)
        {
            // Transient: teams still being set up (reserves still spawning). Retry next tick rather than
            // disarming. The caller logged the expiry once already, so this per-tick path stays silent.
            return DeploymentAutoFinishResult.Retry;
        }

        var deploymentHandler = mission.GetMissionBehavior<DeploymentHandler>();
        if (deploymentHandler == null)
        {
            Logger.Warning("[BattleSync] Deployment limit expired but no DeploymentHandler is attached — cannot auto-finish");
            return DeploymentAutoFinishResult.Unavailable;
        }

        Logger.Information("[BattleSync] Queuing native DeploymentHandler.FinishDeployment outside the mission behavior tick");
        GameThread.EnqueueSafe(() =>
        {
            if (!ReferenceEquals(Mission.Current, mission)) return;

            var currentController = mission.GetMissionBehavior<DeploymentMissionController>();
            var currentHandler = mission.GetMissionBehavior<DeploymentHandler>();
            if (currentController?.TeamSetupOver != true || currentHandler == null) return;

            Logger.Information("[BattleSync] Auto-finishing the local deployment via the native DeploymentHandler.FinishDeployment");
            currentHandler.FinishDeployment();
        }, "deferred battle deployment auto-finish");
        return DeploymentAutoFinishResult.Finished;
    }

    // [Host] A peer finished deploying before we did. Release the NPC AI now so it engages while we (and any
    // other players) are still placing our own formations — the "any client" gate. Our own troops stay frozen
    // until our own Start Battle. Non-hosts drive no NPCs (theirs are puppets that follow us), so the activator
    // returns false for them; and once activated (our own finish, or an earlier peer), later finishes are no-ops.
    private void Handle_NetworkBattleDeploymentFinished(MessagePayload<NetworkBattleDeploymentFinished> payload)
    {
        string controllerId = payload.What.ControllerId;
        // Spawn batches received before this marker also use GameThread.RunSafe. Keeping the whole marker apply
        // on that FIFO queue makes deployment and activation a barrier behind puppet registration.
        GameThread.RunSafe(() =>
        {
            Logger.Information("[BattleSync] Peer {Controller} finished deployment", controllerId);

            if (!armyDeployment.WaitingForArmies) ActivateAfterDeployment();

            if (session.IsHostController(controllerId) && !session.IsLocalHost)
            {
                deployerFinished = true;
                if (committed) RelatchSiegeTactic();
            }
        }, context: nameof(Handle_NetworkBattleDeploymentFinished));
    }

    private void ActivateAfterDeployment()
    {
        if (!activator.OnRemoteDeploymentFinished(session.IsLocalHost)) return;
        network.SendAll(new NetworkBattleActivated(session.InstanceId));
        ActivateNpcAi();
    }

    // [Non-deployer, game thread] Our siege tactic latched its assault lanes at our own commit, possibly
    // against a not-yet-complete engine set — formations then charge the gate on foot instead of escorting
    // the ram — and a same-side lane reassignment never re-fires the behaviors' machine scan. Reset the
    // latched sides and the tactic so they rescan the final machine set.
    private static void RelatchSiegeTactic()
    {
        GameThread.RunSafe(() =>
        {
            var mission = Mission.Current;
            if (mission?.PlayerTeam == null || !mission.IsSiegeBattle) return;

            foreach (var formation in mission.PlayerTeam.FormationsIncludingSpecialAndEmpty)
            {
                if (formation.CountOfUnits <= 0) continue;
                formation.AI.Side = FormationAI.BehaviorSide.BehaviorSideNotSet;
            }

            mission.PlayerTeam.QuerySystem.Expire();
            mission.PlayerTeam.ResetTactic();

            Logger.Information("[BattleSync] Re-latched the siege tactic against the deployer's final engine set");
        });
    }

    // The host announced the battle is live (NPCs released). Record it so a later promotion to host (migration)
    // releases the NPCs we adopt even while we are still in our own deployment. Non-hosts otherwise need no
    // action — their NPCs are host-driven puppets that follow the host's movement.
    private void Handle_NetworkBattleActivated(MessagePayload<NetworkBattleActivated> payload)
    {
        string mapEventId = payload.What.MapEventId;
        GameThread.RunSafe(() =>
        {
            if (mapEventId != session.InstanceId) return;
            Logger.Information("[BattleSync] Battle-activated signal received for {Instance}", mapEventId);
            activator.OnBattleActivatedReceived();
        }, context: nameof(Handle_NetworkBattleActivated));
    }

    // [Host, game thread] Release the host-driven NPC AI so it engages mid-deployment. The mission gates AI
    // globally during deployment (Mission.AllowAiTicking == false) and the agents are AI-paused; turn ticking
    // back on and un-pause the enemy side exactly as the native FinishDeployment does per agent. The host's OWN
    // deploying troops stay put because they remain AI-paused until the host's own Start Battle.
    // Phase B scope: the enemy side (the NPCs the host owns and drives). Releasing allied AI on the host's own
    // side, while excluding the host's own still-deploying party, needs the per-party ownership info that comes
    // with the deployment-authority work (requirement #3/#4) — until then those release on the host's own finish.
    private static void ActivateNpcAi()
    {
        GameThread.RunSafe(() =>
        {
            var mission = Mission.Current;
            if (mission == null) return;
            var hideout = mission.GetMissionBehavior<Missions.Hideouts.CoopHideoutMissionLogic>();
            if (hideout?.PreserveStealthPosture == true || hideout?.HoldsSurrenderedDefenders == true)
            {
                mission.AllowAiTicking = true;
                return;
            }

            var playerSide = mission.PlayerTeam?.Side ?? BattleSideEnum.None;
            if (playerSide != BattleSideEnum.Attacker && playerSide != BattleSideEnum.Defender)
            {
                Logger.Warning("[BattleSync] Cannot release enemy NPCs without a valid mission player side");
                return;
            }

            var enemySide = playerSide == BattleSideEnum.Attacker ? BattleSideEnum.Defender : BattleSideEnum.Attacker;

            // Global AI gate back on so the enemy formations tick; our own side stays put because it is AI-paused.
            mission.AllowAiTicking = true;

            int released = 0;
            foreach (var team in mission.Teams)
            {
                if (team.Side != enemySide) continue;

                foreach (var formation in team.FormationsIncludingSpecialAndEmpty)
                {
                    if (formation.CountOfUnits <= 0) continue;

                    formation.SetControlledByAI(true);
                    formation.ApplyActionOnEachUnit(agent =>
                    {
                        if (!agent.IsAIControlled) return;
                        AgentAiWaker.Wake(agent, onlyResetCachesIfCanWieldWeapon: true);
                        released++;
                    });
                }

                team.QuerySystem.Expire();
                team.ResetTactic();
            }

            Logger.Information("[BattleSync] Released {Count} enemy NPC agent(s) on first deployment finish", released);
        });
    }

    // [Leaderless client, game thread] Our own-party troops spawned but nothing drives them: no player agent (our
    // hero is down) and, in a coop battle, no AI general on the player team. Give each of our formations to the AI
    // and charge so they fight instead of standing idle. Mirrors the per-agent wake the NPC-release and adopt paths
    // do (native FinishDeployment un-pauses agents but issues no formation movement order — that is normally the
    // player's or the AI general's job). Deferred so it runs after native FinishDeployment completes
    // (AllowAiTicking already true). Puppets sit on the ally team, so this only charges our own troops.
    private static void ChargeLeaderlessOwnTroops()
    {
        GameThread.RunSafe(() =>
        {
            var mission = Mission.Current;
            if (mission?.PlayerTeam == null) return;

            mission.AllowAiTicking = true;

            int charged = 0;
            foreach (var formation in mission.PlayerTeam.FormationsIncludingSpecialAndEmpty)
            {
                if (formation.CountOfUnits <= 0) continue;

                formation.SetControlledByAI(true);
                formation.ApplyActionOnEachUnit(agent => AgentAiWaker.Wake(agent, onlyResetCachesIfCanWieldWeapon: true));
                formation.SetMovementOrder(MovementOrder.MovementOrderCharge);
                charged++;
            }

            mission.PlayerTeam.QuerySystem.Expire();
            mission.PlayerTeam.ResetTactic();

            Logger.Information("[BattleSync] Leaderless deployment: charged {Count} own formation(s)", charged);
        });
    }
}
