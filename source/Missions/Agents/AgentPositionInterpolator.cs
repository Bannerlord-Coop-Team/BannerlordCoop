using Common.Logging;
using GameInterface.Services.Locations;
using Missions.Agents.Packets;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace Missions.Agents;

public interface IAgentPositionInterpolator
{
    /// <summary>Record the latest continuous frame the owner reported for a rider puppet.</summary>
    void SetRiderTarget(Agent agent, AgentData data);

    /// <summary>Record the latest continuous frame the owner reported for a mounted rider puppet.</summary>
    void SetMountedRiderTarget(Agent agent, AgentData data);

    /// <summary>Record the latest continuous frame the owner reported for a mount puppet.</summary>
    void SetMountTarget(Agent mountAgent, AgentMountData data);

    /// <summary>
    /// Stop tracking an agent (e.g. it dismounted or was removed). Keeps any native target frame the follow set, so a
    /// client taking the agent over calls <see cref="Release"/> instead. A puppet running without its target frame
    /// also has its movement input cleared, so call this before the agent's next driver writes input.
    /// </summary>
    void Forget(Agent agent);

    /// <summary>
    /// [Game thread] Stop following a puppet this client now drives, and clear the native target frame the follow left on
    /// it, which would otherwise hold it on its last reported pose. Leaves the frame in place while a used game object
    /// locks the agent's position or frame.
    /// </summary>
    void Release(Agent agent);

    /// <summary>Read the latest owner-reported locomotion flags retained for a puppet.</summary>
    bool TryGetTargetMovementFlags(
        Agent agent,
        out uint riderMovementFlags,
        out uint mountMovementFlags);

    /// <summary>Read the latest owner-reported position, look, and local receive sequence.</summary>
    bool TryGetTargetFrame(
        Agent agent,
        out Vec3 position,
        out Vec3 lookDirection,
        out long updateSequence);
    /// <summary>[Game thread] Apply each tracked agent's latest native target frame.</summary>
    void Tick(float dt);

    /// <summary>[Game thread] Restore received look directions at a native Agent cycle boundary.</summary>
    void ReplayLookDirections();

    /// <summary>Drop all tracked targets (mission end).</summary>
    void Clear();
}

/// <summary>
/// [Game thread] Drives received puppets toward the position their owner last reported. On-foot puppets use the
/// engine's native target-frame path unless their owner outruns it; mounted puppets are eased directly onto the owner's
/// reported mount position.
/// A visible guard may snap meaningful drift once per received owner frame, but never chases the same stale frame.
/// Teleport handles large spawn/desync gaps.
/// <para>
/// All access is on the game thread — packet applies run inside <c>AgentMovementHandler</c>'s
/// <c>GameThread.RunSafe</c> and <see cref="Tick"/> runs in <c>OnMissionTick</c>, both serialized on the game
/// loop — so no locking is needed.
/// </para>
/// </summary>
public class AgentPositionInterpolator : IAgentPositionInterpolator
{
    private static readonly ILogger Logger = LogManager.GetLogger<AgentPositionInterpolator>();

    // Snap only when the replicated owner is far enough away that local locomotion has clearly diverged.
    private const float RiderSnapDistance = 6f;
    private const float MountSnapDistance = 12f;
    private const float StaleTargetSeconds = 1f;
    // The engine moves a frame-locked agent at 4 m/s at most, so a faster owner is followed without the frame. It is
    // taken back at a lower speed, otherwise an owner near the threshold toggles it every sample.
    private const float ReleaseFrameSpeed = 3.5f;
    private const float RetakeFrameSpeed = 3f;
    // Exponential ease rate for the mounted-puppet position follow: fraction MountedFollowRate*dt of the gap is
    // closed each frame, so it tracks the owner with a small lag and settles when the owner stops.
    private const float MountedFollowRate = 12f;
    private const float MountedPositionEpsilon = 0.0001f;
    private const float MountedGuardPositionTolerance = 0.15f;
    private readonly Dictionary<Agent, TargetFrame> _targets = new Dictionary<Agent, TargetFrame>();
    private readonly Dictionary<Agent, long> _mountedGuardProcessedSequences =
        new Dictionary<Agent, long>();
    // On-foot puppets this class released from their target frame and has not taken back.
    private readonly HashSet<Agent> _releasedPuppets = new HashSet<Agent>();
    private readonly INetworkAgentRegistry agentRegistry;
    private readonly ILocationNpcAuthorityState locationAuthorityState;
    // Reused scratch list so eviction doesn't allocate every tick.
    private readonly List<Agent> _evict = new List<Agent>();
    private float elapsed;
    private long updateSequence;
    private NavalDeckFrameResolver navalDeckFrame;
    private readonly NavalDeckDiagnostics deckDiagnostics;
    // The owner update each deck puppet last teleported for; a target still out of reach after that is walked to (R43: 2034).
    private readonly Dictionary<Agent, long> _deckTeleportSequences = new Dictionary<Agent, long>();

    public AgentPositionInterpolator(ILocationNpcAuthorityState locationAuthorityState)
        : this(null, locationAuthorityState) { }

    internal AgentPositionInterpolator(
        INetworkAgentRegistry agentRegistry,
        ILocationNpcAuthorityState locationAuthorityState)
    {
        this.agentRegistry = agentRegistry;
        this.locationAuthorityState = locationAuthorityState;
        deckDiagnostics = new NavalDeckDiagnostics(agentRegistry);
    }

    public void SetRiderTarget(Agent agent, AgentData data)
    {
        if (agent == null) return;
        if (HasDeckTarget(agent)) deckDiagnostics.LeftDeck();
        StoreRiderTarget(agent, data);
    }

    // Stores a world target from the owner's pose, replacing any earlier one.
    private void StoreRiderTarget(Agent agent, AgentData data)
    {
        _targets[agent] = new TargetFrame(
            data.Position,
            new ContinuousState(
                data.MovementDirection,
                data.LookDirection,
                data.GetMovementInput(agent),
                data.MovementFlag),
            hasMountSnapPosition: false,
            Vec3.Zero,
            default,
            updatedAt: elapsed,
            updateSequence: GetNextUpdateSequence(),
            ownerSpeed: data.Speed);
    }

    /// <summary>[Game thread] Configures the hull frame resolver; clearing it drops every deck target.</summary>
    internal void ConfigureNavalDeck(NavalDeckFrameResolver resolver)
    {
        foreach (Agent agent in _targets.Where(pair => pair.Value.Deck.HasValue).Select(pair => pair.Key).ToList())
            Forget(agent);
        navalDeckFrame = resolver;
        deckDiagnostics.Reset();
        _deckTeleportSequences.Clear();
    }

    /// <summary>Records a deck-relative rider target; false when its hull frame cannot be resolved now.</summary>
    internal bool TrySetRiderDeckTarget(Agent agent, AgentData data)
    {
        if (agent == null || navalDeckFrame == null || !navalDeckFrame(agent, data.DeckShip, out MatrixFrame hull))
            return false;
        bool hasTarget = _targets.TryGetValue(agent, out TargetFrame previous);
        deckDiagnostics.TargetSet(agent, replacedWorldTarget: hasTarget && !previous.Deck.HasValue,
            onNewDeck: !hasTarget || previous.Deck?.Ship != data.DeckShip);
        StoreRiderTarget(agent, data);
        _targets[agent] = _targets[agent].WithDeck(new NavalDeckTarget(data.DeckShip, data.DeckLocal, hull,
            data.MovementDirection, data.LookDirection));
        return true;
    }

    // The deck diagnostics for the naval inspect command.
    internal object InspectNavalDeck() => deckDiagnostics.Inspect(_targets.Values.Count(target => target.Deck.HasValue));

    // Whether the puppet's current target is a deck pose.
    private bool HasDeckTarget(Agent agent) => _targets.TryGetValue(agent, out TargetFrame target) && target.Deck.HasValue;

    // Takes the deck puppet's one teleport for this owner update; false when it already teleported for it.
    private bool ClaimDeckTeleport(Agent agent, long updateSequence)
    {
        if (_deckTeleportSequences.TryGetValue(agent, out long claimed) && claimed == updateSequence) return false;

        _deckTeleportSequences[agent] = updateSequence;
        return true;
    }

    // Whether the puppet is too far to walk to its target, so this tick teleports it; a mount gets more slack than a rider.
    private static bool ExceedsSnapDistance(Agent agent, Vec3 target) =>
        agent.Position.Distance(target) > (agent.IsMount ? MountSnapDistance : RiderSnapDistance);

    // Rebuilds the stored target in the current hull frame; input and flags are frame-invariant.
    private bool TryResolveDeckTarget(Agent agent, TargetFrame stored, out TargetFrame resolved, out MatrixFrame hull)
    {
        resolved = stored;
        hull = default;
        if (!stored.Deck.HasValue) return true;
        NavalDeckTarget deck = stored.Deck.Value;
        if (agent.MountAgent != null || navalDeckFrame == null || !navalDeckFrame(agent, deck.Ship, out hull))
            return false;
        resolved = new TargetFrame(
            deck.ResolvePosition(hull),
            new ContinuousState(
                deck.ResolveMovementDirection(hull),
                deck.ResolveLookDirection(hull),
                stored.AgentState.MovementInput,
                stored.AgentState.MovementFlags),
            hasMountSnapPosition: false,
            Vec3.Zero,
            default,
            stored.UpdatedAt,
            stored.UpdateSequence,
            stored.OwnerSpeed);
        return true;
    }

    // An evicted deck puppet keeps no walk input and no world seek target from the expired owner pose.
    private static void HaltDeckPuppet(Agent agent)
    {
        if (!agent.IsActive() || agent.Health <= 0f) return;
        Vec2 position = agent.Position.AsVec2;
        Vec3 direction = ResolveDirection(agent, agent.Position, Vec2.Zero);
        SetMovementTarget(agent, in position, in direction);
        AgentData.ApplyMovementInput(agent, Vec2.Zero);
        AgentData.ApplyLocomotionMovementFlags(agent, Agent.MovementControlFlag.None);
    }

    public void SetMountedRiderTarget(Agent agent, AgentData data)
    {
        if (agent == null || data.MountData == null) return;
        if (HasDeckTarget(agent)) deckDiagnostics.LeftDeck();
        _targets[agent] = new TargetFrame(
            data.Position,
            new ContinuousState(
                data.MountData.MountMovementDirection,
                data.MountData.MountLookDirection,
                data.MountData.GetMovementInput(),
                data.MountData.GetMovementFlags()),
            hasMountSnapPosition: true,
            data.MountData.MountPosition,
            new ContinuousState(
                data.MovementDirection,
                data.LookDirection,
                data.GetMovementInput(agent),
                data.MovementFlag),
            elapsed,
            GetNextUpdateSequence());
    }

    public void SetMountTarget(Agent mountAgent, AgentMountData data)
    {
        if (mountAgent == null) return;
        _targets[mountAgent] = new TargetFrame(
            data.MountPosition,
            new ContinuousState(
                data.MountMovementDirection,
                data.MountLookDirection,
                data.GetMovementInput(),
                data.GetMovementFlags()),
            hasMountSnapPosition: false,
            Vec3.Zero,
            default,
            updatedAt: elapsed,
            updateSequence: GetNextUpdateSequence());
    }

    public void SetMountedRiderTarget(
        Agent agent,
        Vec3 targetPosition,
        Vec2 riderMovementDirection,
        Vec2 mountMovementDirection,
        Vec3 mountSnapPosition)
    {
        if (agent == null) return;
        Agent mount = agent.MountAgent;
        _targets[agent] = new TargetFrame(
            targetPosition,
            ContinuousState.Capture(mount, mountMovementDirection),
            hasMountSnapPosition: true,
            mountSnapPosition,
            ContinuousState.Capture(agent, riderMovementDirection),
            elapsed,
            GetNextUpdateSequence());
    }

    public void Forget(Agent agent)
    {
        if (agent == null) return;

        StopIfReleased(agent);
        _targets.Remove(agent);
        _mountedGuardProcessedSequences.Remove(agent);
        _deckTeleportSequences.Remove(agent);
        deckDiagnostics.Forget(agent);
    }

    // Ends a release: nothing else stops a released puppet once the follow lets go of it. No frame is set, because a
    // caller may be handing the agent to AI.
    private void StopIfReleased(Agent agent)
    {
        if (!_releasedPuppets.Remove(agent)) return;
        if (!agent.IsActive() || agent.Health <= 0f) return;

        AgentData.ApplyMovementInput(agent, Vec2.Zero);
        AgentData.ApplyLocomotionMovementFlags(agent, Agent.MovementControlFlag.None);
    }

    // The frame lock outlives the stale target eviction, so it is cleared even when nothing is tracked any more.
    public void Release(Agent agent)
    {
        Forget(agent);
        if (agent == null || !agent.IsActive()) return;

        // A used object that locks its user owns this frame, and vanilla's StopUsingGameObject clears it when the
        // agent stops using it.
        var usedObject = agent.CurrentlyUsedGameObject;
        if (usedObject != null && (usedObject.LockUserFrames || usedObject.LockUserPositions)) return;

        agent.ClearTargetFrame();
    }

    /// <summary>[Game thread] Forgets the puppet's target and, if it had one, halts it, so it keeps no walk input or seek point
    /// from the dropped pose; a mounted puppet is left to its mount.</summary>
    internal void ForgetAndHalt(Agent agent)
    {
        if (agent == null) return;

        bool hadTarget = _targets.ContainsKey(agent);
        Forget(agent);
        if (hadTarget && agent.MountAgent == null) HaltDeckPuppet(agent);
    }

    public bool TryGetTargetMovementFlags(
        Agent agent,
        out uint riderMovementFlags,
        out uint mountMovementFlags)
    {
        riderMovementFlags = 0;
        mountMovementFlags = 0;
        if (agent == null || !_targets.TryGetValue(agent, out TargetFrame target))
            return false;

        if (target.HasMountSnapPosition)
        {
            riderMovementFlags = target.MountedRiderState.MovementFlags;
            mountMovementFlags = target.AgentState.MovementFlags;
        }
        else
        {
            riderMovementFlags = target.AgentState.MovementFlags;
        }
        return true;
    }

    public bool TryGetTargetFrame(
        Agent agent,
        out Vec3 position,
        out Vec3 lookDirection,
        out long targetUpdateSequence)
    {
        position = Vec3.Zero;
        lookDirection = Vec3.Zero;
        targetUpdateSequence = 0;
        if (agent == null ||
            !_targets.TryGetValue(agent, out TargetFrame target))
        {
            return false;
        }

        position = target.Position;
        lookDirection = target.HasMountSnapPosition
            ? target.MountedRiderState.LookDirection
            : target.AgentState.LookDirection;
        targetUpdateSequence = target.UpdateSequence;
        return true;
    }
    public void Clear()
    {
        _targets.Clear();
        _releasedPuppets.Clear();
        _mountedGuardProcessedSequences.Clear();
        _deckTeleportSequences.Clear();
        deckDiagnostics.Clear();
    }

    private long GetNextUpdateSequence()
    {
        updateSequence++;
        return updateSequence;
    }

    public void ReplayLookDirections()
    {
        foreach (var pair in _targets)
        {
            Agent agent = pair.Key;
            if (!agent.IsActive() ||
                agent.Health <= 0f ||
                elapsed - pair.Value.UpdatedAt > StaleTargetSeconds)
            {
                continue;
            }

            // A point-owned puppet's facing belongs to the point it is using — a look write per
            // native cycle is exactly the churn that spun seated NPCs.
            if (LocationPoseLock.IsPointOwned(locationAuthorityState, agent))
                continue;

            TargetFrame target = pair.Value;
            if (!TryResolveDeckTarget(agent, target, out target, out _))
                continue;
            if (agent.MountAgent != null && target.HasMountSnapPosition)
            {
                target.MountedRiderState.ApplyLookDirection(agent);
                target.AgentState.ApplyLookDirection(agent.MountAgent);
            }
            else
            {
                target.AgentState.ApplyLookDirection(agent);
            }
        }
    }

    public void Tick(float dt)
    {
        if (dt <= 0f) return;
        elapsed += dt;
        if (_targets.Count == 0)
        {
            return;
        }

        int trackedBefore = _targets.Count;
        int staleTargets = 0;
        float oldestStaleAge = 0f;
        Agent oldestStaleAgent = null;
        TargetFrame oldestStaleTarget = default;

        foreach (var pair in _targets)
        {
            Agent agent = pair.Key;
            TargetFrame target = pair.Value;
            // Evict agents whose native object is gone (mission teardown, death). IsActive() mirrors the guard on
            // every other native-agent touch (see the movement-capture teardown races).
            if (!agent.IsActive() || agent.Health <= 0f)
            {
                _evict.Add(agent);
                continue;
            }

            // A stale target (owner stopped reporting) expires instead of pinning the puppet to an old position.
            float targetAge = elapsed - target.UpdatedAt;
            if (targetAge > StaleTargetSeconds)
            {
                _evict.Add(agent);
                staleTargets++;
                if (oldestStaleAgent == null || targetAge > oldestStaleAge)
                {
                    oldestStaleAge = targetAge;
                    oldestStaleAgent = agent;
                    oldestStaleTarget = target;
                }
                continue;
            }

            bool deck = target.Deck.HasValue;
            if (!TryResolveDeckTarget(agent, target, out target, out MatrixFrame hull))
            {
                _evict.Add(agent);
                continue;
            }
            // A deck puppet snaps at most once per owner update and walks the rest.
            bool teleport = ExceedsSnapDistance(agent, target.Position)
                && (!deck || ClaimDeckTeleport(agent, target.UpdateSequence));
            if (deck) deckDiagnostics.Sample(agent, pair.Value.Deck.Value, hull, teleport, elapsed);

            // Mounted riders are eased onto their horse's reported position directly, so they don't use snapDistance.
            if (agent.MountAgent != null)
            {
                // No clear here: FollowMounted writes the rider's input and flags itself unless its mount is inactive.
                _releasedPuppets.Remove(agent);
                FollowMounted(agent, target, dt);
                continue;
            }

            // A settlement puppet USING a scene point (seated, at an animation point) is owned by
            // that point: the point's own machinery aligns it, animates it and holds it — on this
            // client exactly as on the host, because the puppet uses the SAME local point
            // (replicated semantically via NetworkNpcPointUse). Driving movement here would only
            // fight it. When the use ends, the point plays its leave action and this seek resumes.
            if (LocationPoseLock.IsPointOwned(locationAuthorityState, agent))
            {
                // Only clears the run input a release left; a puppet that was not released is not written to.
                StopIfReleased(agent);
                continue;
            }

            FollowOnFoot(agent, target, deck, teleport);
            target.AgentState.Apply(agent);
        }

        if (_evict.Count > 0)
        {
            foreach (Agent agent in _evict)
            {
                bool deckEvicted = HasDeckTarget(agent);
                Forget(agent);
                if (deckEvicted)
                {
                    deckDiagnostics.Evicted();
                    HaltDeckPuppet(agent);
                }
            }
            _evict.Clear();
        }

        if (staleTargets > 0)
        {
            try
            {
                LogStaleTargets(staleTargets, trackedBefore, oldestStaleAge, oldestStaleAgent, oldestStaleTarget);
            }
            catch (OutOfMemoryException)
            {
                // Stale targets are already released; optional diagnostics must not stop the mission tick.
            }
        }
    }

    private void LogStaleTargets(
        int staleTargets,
        int trackedBefore,
        float oldestAge,
        Agent sampleAgent,
        TargetFrame sampleTarget)
    {
        Guid agentId = Guid.Empty;
        string authority = null;
        string movementScope = null;
        ushort movementId = 0;
        if (agentRegistry != null && agentRegistry.TryGetAgentInfo(sampleAgent, out var info))
        {
            agentId = info.AgentId;
            authority = info.CurrentAuthority;
            movementScope = info.MovementScopeId;
            movementId = info.MovementId;
        }

        Logger.Warning(
            "[BattleDesync] Expired {StaleTargets} active movement target(s): trackedBefore={TrackedBefore} " +
            "oldestAge={OldestAge:0.000}s sampleAgentId={AgentId} sampleAuthority={Authority} " +
            "sampleMovementIdentity={MovementScope}/{MovementId} sampleIndex={AgentIndex} sampleName={AgentName} " +
            "sampleHealth={Health:0.0} sampleController={Controller} sampleAiControlled={AiControlled} " +
            "sampleSpeed={Speed:0.00} sampleDistance={Distance:0.00} samplePosition={Position} " +
            "sampleTarget={Target} sampleSequence={Sequence}",
            staleTargets,
            trackedBefore,
            oldestAge,
            agentId,
            authority,
            movementScope,
            movementId,
            sampleAgent.Index,
            sampleAgent.Name,
            sampleAgent.Health,
            sampleAgent.Controller,
            sampleAgent.IsAIControlled,
            sampleAgent.GetRealGlobalVelocity().AsVec2.Length,
            sampleAgent.Position.Distance(sampleTarget.Position),
            sampleAgent.Position,
            sampleTarget.Position,
            sampleTarget.UpdateSequence);
    }

    // Seeks the agent to the target position through the native target frame, which locks it until cleared.
    private static void MoveTowardTarget(Agent agent, TargetFrame target)
    {
        Vec2 targetPosition = target.Position.AsVec2;
        Vec3 targetDirection = ResolveDirection(
            agent,
            target.Position,
            target.AgentState.MovementDirection);
        SetMovementTarget(agent, in targetPosition, in targetDirection);
    }

    private static void SetMovementTarget(Agent agent, in Vec2 position, in Vec3 direction)
    {
        // Crouched puppets follow replicated inputs because native crouch requires an unlocked frame.
        if (agent.IsHuman && AgentActionData.HasScriptedCrouch(agent)) return;
        agent.SetTargetPositionAndDirection(in position, in direction);
    }

    // Teleports, seeks or releases the on-foot puppet; a released puppet runs on the replicated input alone and stays
    // released down to the retake speed.
    private void FollowOnFoot(Agent agent, TargetFrame target, bool deck, bool teleport)
    {
        bool wasReleased = _releasedPuppets.Remove(agent);
        if (teleport)
        {
            Teleport(agent, target);
            return;
        }

        // A deck puppet is never released, so it always keeps its target frame.
        bool release = !deck && target.OwnerSpeed > (wasReleased ? RetakeFrameSpeed : ReleaseFrameSpeed);
        if (!release)
        {
            MoveTowardTarget(agent, target);
            return;
        }

        _releasedPuppets.Add(agent);
        agent.ClearTargetFrame();
    }

    // Ease the horse directly toward the owner's reported position without a physical seek. A guarded puppet gets
    // at most one semantic teleport per owner frame because TeleportToPosition also resets rider components.
    private void FollowMounted(Agent rider, TargetFrame target, float dt)
    {
        Agent mount = rider.MountAgent;
        if (mount == null || !mount.IsActive()) return;

        Vec3 mountTarget = target.HasMountSnapPosition ? target.MountSnapPosition : target.Position;
        Vec3 cur = mount.Position;
        float distance = cur.Distance(mountTarget);
        bool hasGuardPresentation = HasGuardPresentation(rider);
        if (hasGuardPresentation)
        {
            if (_mountedGuardProcessedSequences.TryGetValue(
                    rider,
                    out long processedSequence) &&
                processedSequence == target.UpdateSequence)
            {
                target.AgentState.Apply(mount);
                target.MountedRiderState.Apply(rider);
                return;
            }

            _mountedGuardProcessedSequences[rider] =
                target.UpdateSequence;
            if (distance <= MountedGuardPositionTolerance)
            {
                target.AgentState.Apply(mount);
                target.MountedRiderState.Apply(rider);
                return;
            }
        }
        if (distance <= MountedPositionEpsilon)
        {
            target.AgentState.Apply(mount);
            target.MountedRiderState.Apply(rider);
            return;
        }

        float alpha = System.Math.Min(1f, MountedFollowRate * dt);
        // Snap a guarded puppet only after measurable drift, then leave its action timeline alone again.
        Vec3 next = hasGuardPresentation ||
                    distance > MountSnapDistance
            ? mountTarget
            : cur + ((mountTarget - cur) * alpha);

        mount.TeleportToPosition(next);
        // Teleporting a horse rewrites its rider's movement basis. Install both owner snapshots once afterward.
        target.AgentState.Apply(mount);
        target.MountedRiderState.Apply(rider);
    }

    private static bool HasGuardPresentation(Agent rider)
    {
        if (AgentActionData.GetDefendMovementFlags(rider.MovementFlags)
            != Agent.MovementControlFlag.None)
        {
            return true;
        }

        return AgentActionData.IsGuardPresentationAction(
                rider.GetCurrentActionType(0))
            || AgentActionData.IsGuardPresentationAction(
                rider.GetCurrentActionType(1));
    }

    private static Vec3 ResolveDirection(
        Agent agent,
        Vec3 targetPosition,
        Vec2 movementDirection)
    {
        Vec2 direction = movementDirection;
        if (direction.LengthSquared <= 0.0001f)
            direction = targetPosition.AsVec2 - agent.Position.AsVec2;
        if (direction.LengthSquared <= 0.0001f)
            direction = agent.LookDirection.AsVec2;
        if (direction.LengthSquared <= 0.0001f)
            direction = Vec2.Forward;

        direction.Normalize();
        return new Vec3(direction.X, direction.Y, 0f);
    }

    private static void Teleport(Agent agent, TargetFrame target)
    {
        var lookDirection = agent.LookDirection;
        var movementDirection = agent.GetMovementDirection();
        if (agent.MountAgent != null && target.HasMountSnapPosition)
        {
            Teleport(agent.MountAgent, new TargetFrame(
                target.MountSnapPosition,
                target.AgentState,
                hasMountSnapPosition: false,
                Vec3.Zero,
                default,
                target.UpdatedAt,
                target.UpdateSequence));
        }
        else
        {
            agent.TeleportToPosition(target.Position);
        }

        agent.LookDirection = lookDirection;
        agent.SetMovementDirection(movementDirection);
        MoveTowardTarget(agent, target);
    }

    private struct TargetFrame
    {
        public TargetFrame(
            Vec3 position,
            ContinuousState agentState,
            bool hasMountSnapPosition,
            Vec3 mountSnapPosition,
            ContinuousState mountedRiderState,
            float updatedAt,
            long updateSequence,
            float ownerSpeed = 0f)
        {
            Position = position;
            AgentState = agentState;
            HasMountSnapPosition = hasMountSnapPosition;
            MountSnapPosition = mountSnapPosition;
            MountedRiderState = mountedRiderState;
            UpdatedAt = updatedAt;
            UpdateSequence = updateSequence;
            Deck = null;
            OwnerSpeed = ownerSpeed;
        }

        public Vec3 Position { get; }
        public ContinuousState AgentState { get; }
        public bool HasMountSnapPosition { get; }
        public Vec3 MountSnapPosition { get; }
        public ContinuousState MountedRiderState { get; }
        public float UpdatedAt { get; }
        public long UpdateSequence { get; }
        // A deck-relative pose; the stored world position is only its receive-time fallback.
        public NavalDeckTarget? Deck { get; private set; }
        // The owner's ground speed for an on-foot rider pose; 0 for mounted and mount targets.
        public float OwnerSpeed { get; }

        // A copy of this target that follows the given deck pose.
        public TargetFrame WithDeck(NavalDeckTarget deck)
        {
            TargetFrame copy = this;
            copy.Deck = deck;
            return copy;
        }
    }

    private readonly struct ContinuousState
    {
        public ContinuousState(
            Vec2 movementDirection,
            Vec3 lookDirection,
            Vec2 movementInput,
            uint movementFlags)
        {
            MovementDirection = movementDirection;
            LookDirection = lookDirection;
            MovementInput = movementInput;
            MovementFlags = movementFlags;
        }

        public Vec2 MovementDirection { get; }
        public Vec3 LookDirection { get; }
        public Vec2 MovementInput { get; }
        public uint MovementFlags { get; }

        public static ContinuousState Capture(
            Agent agent,
            Vec2 movementDirection)
        {
            if (agent == null)
            {
                return new ContinuousState(
                    movementDirection,
                    new Vec3(
                        movementDirection.X,
                        movementDirection.Y,
                        0f),
                    Vec2.Zero,
                    0);
            }

            return new ContinuousState(
                movementDirection,
                agent.LookDirection,
                agent.MovementInputVector,
                (uint)AgentData.GetLocomotionMovementFlags(
                    agent.MovementFlags));
        }

        public void Apply(Agent agent)
        {
            if (agent == null ||
                !agent.IsActive() ||
                agent.Health <= 0f)
            {
                return;
            }

            AgentData.ApplyMovementDirection(agent, MovementDirection);
            AgentData.ApplyLookDirection(agent, LookDirection);
            AgentData.ApplyMovementInput(agent, MovementInput);
            // Native continuous-state setters can consume or rewrite the move mask. Install it last so the
            // upcoming Agent tick sees the owner's translation and turn inputs.
            AgentData.ApplyLocomotionMovementFlags(
                agent,
                (Agent.MovementControlFlag)MovementFlags);
        }

        public void ApplyLookDirection(Agent agent)
        {
            if (agent == null ||
                !agent.IsActive() ||
                agent.Health <= 0f)
            {
                return;
            }

            AgentData.ApplyLookDirection(agent, LookDirection);
        }
    }
}
