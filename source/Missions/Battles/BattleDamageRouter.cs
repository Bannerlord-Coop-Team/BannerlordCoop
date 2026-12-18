using Common;
using Common.Logging;
using Common.Messaging;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.Heroes.Messages;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.TroopSupply;
using Missions.Agents;
using Missions.Agents.Handlers;
using Missions.Messages;
using Missions.Missiles.Handlers;
using Missions.Missiles.Message;
using Serilog;
using Serilog.Events;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

/// <summary>Routes puppet damage to the client that owns the victim.</summary>
public interface IBattleDamageRouter : IDisposable
{
    void Tick(float dt);
    void FlushForMissionEnd();
}

/// <inheritdoc cref="IBattleDamageRouter"/>
public class BattleDamageRouter : IBattleDamageRouter
{
    private static readonly ILogger Logger = LogManager.GetLogger<BattleDamageRouter>();

    private readonly IBattleNetwork network;
    private readonly IArmyAgentLookup armyMembership;
    private readonly IMessageBroker messageBroker;
    private readonly ICoopMissionComponent coopMissionComponent;
    private readonly IBattleSession session;
    private readonly IGuardedHitWindow guardedHitWindow;
    private readonly IAgentNativeMountState agentNativeMountState;
    private readonly IPuppetMountStateRepairer puppetMountStateRepairer;
    private readonly IBattleDamageDataMapper battleDamageDataMapper;
    private readonly IPuppetVisibilityDiagnostics visibilityDiagnostics;
    private readonly Func<Agent, bool?> mountAuthorityProbe;
    private readonly object inboundDamageGate = new();
    private readonly ConcurrentQueue<NetworkApplyBattleDamage> inboundDamage = new();
    private readonly Queue<PendingLocalDamage> pendingLocalDamage = new();
    private readonly Queue<DeferredDamage> deferredDamage = new();
    private readonly Dictionary<(Guid AgentId, long ShotSequence), ReconstructionInfo> reconstructions = new();
    private readonly Queue<(Guid AgentId, long ShotSequence)> reconstructionHistory = new();
    private readonly Dictionary<Guid, NoHealthReductionWarningState> noHealthReductionWarnings = new();
    private long presentationEpoch;
    private float presentationTime;
    private bool disposed;
    private bool closing;
    private const int MinimumPresentationEpochs = 2;
    private const int MaxReconstructionHistory = 4096;
    private const double DamageTimeoutSeconds = 4d;
    private const float UnknownShotGraceSeconds = 0.5f;
    private const float MinimumFlightSeconds = 0.05f;
    private const float MaximumFlightSeconds = 2.5f;
    private const float MaximumTickSeconds = 0.1f;
    private const double NoHealthReductionWarningIntervalSeconds = 5d;

    private sealed class NoHealthReductionWarningState
    {
        public long LastWarningTimestamp { get; set; }
        public int SuppressedHits { get; set; }
    }

    private readonly struct ReconstructionInfo
    {
        public Vec3 Position { get; }
        public float Speed { get; }
        public float RemainingFlightSeconds { get; }
        public long Epoch { get; }
        public float Time { get; }

        public ReconstructionInfo(MissileReconstructed missile, long epoch, float time)
        {
            Position = missile.Position;
            Speed = missile.Speed;
            RemainingFlightSeconds = missile.RemainingFlightSeconds;
            Epoch = epoch;
            Time = time;
        }
    }

    private readonly struct DeferredDamage
    {
        public NetworkApplyBattleDamage Damage { get; }
        public bool NeedsPresentation { get; }
        public long EarliestEpoch { get; }
        public float EnqueuedPresentationTime { get; }
        public long EnqueuedTimestamp { get; }

        public DeferredDamage(NetworkApplyBattleDamage damage, bool needsPresentation,
            long earliestEpoch, float enqueuedTime)
        {
            Damage = damage;
            NeedsPresentation = needsPresentation;
            EarliestEpoch = earliestEpoch;
            EnqueuedPresentationTime = enqueuedTime;
            EnqueuedTimestamp = Stopwatch.GetTimestamp();
        }
    }

    private sealed class PendingLocalDamage
    {
        public BattlePuppetHit Hit { get; }
        public Guid AttackerId { get; }
        public long ShotSequence { get; }
        public string MissileItemId { get; }
        public int MissileUsageIndex { get; }
        public long ReadyEpoch { get; }
        public long GuardCandidateId { get; }

        public PendingLocalDamage(
            BattlePuppetHit hit,
            Guid attackerId,
            long shotSequence,
            string missileItemId,
            int missileUsageIndex,
            long readyEpoch,
            long guardCandidateId)
        {
            Hit = hit;
            AttackerId = attackerId;
            ShotSequence = shotSequence;
            MissileItemId = missileItemId;
            MissileUsageIndex = missileUsageIndex;
            ReadyEpoch = readyEpoch;
            GuardCandidateId = guardCandidateId;
        }
    }

    public BattleDamageRouter(IBattleNetwork network, IMessageBroker messageBroker,
        ICoopMissionComponent coopMissionComponent, IBattleSession session,
        IGuardedHitWindow guardedHitWindow,
        IAgentNativeMountState agentNativeMountState,
        IPuppetMountStateRepairer puppetMountStateRepairer,
        IBattleDamageDataMapper battleDamageDataMapper,
        IPuppetVisibilityDiagnostics visibilityDiagnostics,
        IArmyAgentLookup armyMembership)
    {
        this.network = network;
        this.armyMembership = armyMembership;
        this.messageBroker = messageBroker;
        this.coopMissionComponent = coopMissionComponent;
        this.session = session;
        this.guardedHitWindow = guardedHitWindow;
        this.agentNativeMountState = agentNativeMountState;
        this.puppetMountStateRepairer = puppetMountStateRepairer;
        this.battleDamageDataMapper = battleDamageDataMapper;
        this.visibilityDiagnostics = visibilityDiagnostics;

        messageBroker.Subscribe<BattlePuppetHit>(Handle_BattlePuppetHit);
        messageBroker.Subscribe<NetworkApplyBattleDamage>(Handle_NetworkApplyBattleDamage);
        messageBroker.Subscribe<MissileReconstructed>(Handle_MissileReconstructed);
        mountAuthorityProbe = ProbeMountAuthority;
        BattleSpawnGate.MountAuthorityProbe = mountAuthorityProbe;
    }

    public void Dispose()
    {
        lock (inboundDamageGate)
        {
            if (disposed)
                return;
            disposed = true;
            closing = true;
        }

        messageBroker.Unsubscribe<BattlePuppetHit>(Handle_BattlePuppetHit);
        messageBroker.Unsubscribe<NetworkApplyBattleDamage>(Handle_NetworkApplyBattleDamage);
        messageBroker.Unsubscribe<MissileReconstructed>(Handle_MissileReconstructed);
        deferredDamage.Clear();
        pendingLocalDamage.Clear();
        reconstructions.Clear();
        reconstructionHistory.Clear();
        noHealthReductionWarnings.Clear();
        while (inboundDamage.TryDequeue(out _)) { }

        if (BattleSpawnGate.MountAuthorityProbe == mountAuthorityProbe)
            BattleSpawnGate.MountAuthorityProbe = null;

        guardedHitWindow.Dispose();
    }

    private bool? ProbeMountAuthority(Agent mount)
    {
        if (!coopMissionComponent.AgentRegistry.TryGetAgentInfo(mount, out var info))
            return null;
        return info.CurrentAuthority != session.OwnControllerId;
    }

    private void Handle_MissileReconstructed(MessagePayload<MissileReconstructed> payload)
    {
        MissileReconstructed missile = payload.What;
        if (disposed || closing || missile.AgentId == Guid.Empty || missile.ShotSequence == 0)
            return;

        var key = (missile.AgentId, missile.ShotSequence);
        reconstructions[key] = new ReconstructionInfo(missile, presentationEpoch, presentationTime);
        reconstructionHistory.Enqueue(key);
        while (reconstructionHistory.Count > MaxReconstructionHistory)
            reconstructions.Remove(reconstructionHistory.Dequeue());
    }

    public void Tick(float dt)
    {
        if (disposed || closing)
            return;

        guardedHitWindow.Advance();
        DrainPendingLocalDamage();
        presentationEpoch++;
        if (!float.IsNaN(dt) && !float.IsInfinity(dt) && dt > 0f)
            presentationTime += Math.Min(dt, MaximumTickSeconds);

        DrainInboundDamage();
        int count = deferredDamage.Count;
        var blockedVictims = new HashSet<Guid>();
        for (int i = 0; i < count; i++)
        {
            DeferredDamage deferred = deferredDamage.Dequeue();
            Guid victimId = deferred.Damage.VictimAgentId;
            if (blockedVictims.Contains(victimId) || IsWaiting(deferred))
            {
                deferredDamage.Enqueue(deferred);
                blockedVictims.Add(victimId);
            }
            else
            {
                ApplyDeferredDamage(deferred.Damage);
            }
        }
    }

    public void FlushForMissionEnd()
    {
        lock (inboundDamageGate)
        {
            if (disposed || closing)
                return;
            closing = true;
        }

        DrainPendingLocalDamage(force: true);
        while (deferredDamage.Count > 0)
            ApplyDeferredDamage(deferredDamage.Dequeue().Damage);
        while (inboundDamage.TryDequeue(out NetworkApplyBattleDamage damage))
            TryApplyNetworkDamage(damage, authorityWasVerified: false);
    }

    private void Handle_BattlePuppetHit(MessagePayload<BattlePuppetHit> payload)
    {
        if (disposed || closing)
            return;
        var registry = coopMissionComponent.AgentRegistry;
        Guid attackerId = Guid.Empty;
        if (payload.What.Attacker != null
            && registry.TryGetAgentInfo(payload.What.Attacker, out var attackerInfo))
        {
            attackerId = attackerInfo.AgentId;
        }

        long shotSequence = 0;
        string missileItemId = null;
        int missileUsageIndex = 0;
        if (payload.What.Blow.IsMissile)
        {
            int missileIndex = payload.What.Blow.WeaponRecord.AffectorWeaponSlotOrMissileIndex;
            if (Mission.Current?._missilesDictionary.TryGetValue(missileIndex, out var missile) == true)
                battleDamageDataMapper.PackMissileWeapon(missile.Weapon, out missileItemId, out missileUsageIndex);
            else
                Logger.Error("Failed to resolve routed missile weapon at source index {MissileIndex}", missileIndex);

            if (coopMissionComponent.MissileHandler.TryGetLocalShot(missileIndex,
                out Guid shotAgentId, out shotSequence))
            {
                if (attackerId != Guid.Empty && attackerId != shotAgentId)
                    shotSequence = 0;
                else
                    attackerId = shotAgentId;
            }
            else
            {
                Logger.Warning("Could not correlate local missile hit at source index {MissileIndex}",
                    missileIndex);
            }
        }

        Blow candidateBlow = payload.What.Blow;
        AttackCollisionData candidateCollision =
            payload.What.CollisionData;
        long guardCandidateId = payload.What.IsMount
            ? 0
            : guardedHitWindow.RegisterCandidate(
                payload.What.Victim,
                payload.What.Attacker,
                in candidateBlow,
                in candidateCollision);
        var pending = new PendingLocalDamage(
            payload.What,
            attackerId,
            shotSequence,
            missileItemId,
            missileUsageIndex,
            guardedHitWindow.Epoch + 1,
            guardCandidateId);

        if (payload.What.IsMount)
        {
            RouteLocalDamage(pending);
            return;
        }

        pendingLocalDamage.Enqueue(pending);
    }
    private void DrainPendingLocalDamage(bool force = false)
    {
        int count = pendingLocalDamage.Count;
        for (int i = 0; i < count; i++)
        {
            PendingLocalDamage pending = pendingLocalDamage.Dequeue();
            if (!force &&
                pending.ReadyEpoch > guardedHitWindow.Epoch)
            {
                pendingLocalDamage.Enqueue(pending);
                continue;
            }

            if (guardedHitWindow.CompleteCandidate(
                    pending.GuardCandidateId))
            {
                continue;
            }

            RouteLocalDamage(pending);
        }
    }

    private void RouteLocalDamage(PendingLocalDamage pending)
    {
        var registry = coopMissionComponent.AgentRegistry;
        BattlePuppetHit hit = pending.Hit;
        if (registry.TryGetAgentInfo(hit.Victim, out var victimInfo))
        {
            if (Logger.IsEnabled(LogEventLevel.Debug))
            {
                Logger.Debug(
                    "[BattleDamage] Routing blow: victimId={VictimId} victimAuthority={VictimAuthority} " +
                    "victimIndex={VictimIndex} attackerId={AttackerId} sourceController={SourceController} " +
                    "damage={Damage} victimIsMount={VictimIsMount} riderKeyedMount={RiderKeyedMount} " +
                    "missile={Missile} shotSequence={ShotSequence}",
                    victimInfo.AgentId,
                    victimInfo.CurrentAuthority,
                    hit.Victim?.Index ?? -1,
                    pending.AttackerId,
                    session.OwnControllerId,
                    hit.Blow.InflictedDamage,
                    hit.Victim?.IsMount ?? hit.IsMount,
                    false,
                    hit.Blow.IsMissile,
                    pending.ShotSequence);
            }
            RouteNetworkDamage(victimInfo, CreateNetworkDamage(
                victimInfo.AgentId,
                pending,
                isMount: false));
            return;
        }

        if (hit.IsMount &&
            hit.Victim?.RiderAgent is Agent rider &&
            registry.TryGetAgentInfo(rider, out var riderInfo))
        {
            if (Logger.IsEnabled(LogEventLevel.Debug))
            {
                Logger.Debug(
                    "[BattleDamage] Routing blow: victimId={VictimId} victimAuthority={VictimAuthority} " +
                    "victimIndex={VictimIndex} attackerId={AttackerId} sourceController={SourceController} " +
                    "damage={Damage} victimIsMount={VictimIsMount} riderKeyedMount={RiderKeyedMount} " +
                    "missile={Missile} shotSequence={ShotSequence}",
                    riderInfo.AgentId,
                    riderInfo.CurrentAuthority,
                    hit.Victim?.Index ?? -1,
                    pending.AttackerId,
                    session.OwnControllerId,
                    hit.Blow.InflictedDamage,
                    hit.Victim?.IsMount ?? true,
                    true,
                    hit.Blow.IsMissile,
                    pending.ShotSequence);
            }
            RouteNetworkDamage(riderInfo, CreateNetworkDamage(
                riderInfo.AgentId,
                pending,
                isMount: true));
            return;
        }

        Logger.Warning(
            "[BattleDamage] Local hit on an unregistered puppet could not be routed: victimIndex={VictimIndex} " +
            "victimName={VictimName} attackerId={AttackerId} sourceController={SourceController} " +
            "damage={Damage} victimIsMount={VictimIsMount} missile={Missile}",
            hit.Victim?.Index ?? -1,
            hit.Victim?.Name,
            pending.AttackerId,
            session.OwnControllerId,
            hit.Blow.InflictedDamage,
            hit.Victim?.IsMount ?? hit.IsMount,
            hit.Blow.IsMissile);
    }

    // The blow goes to the victim's owner, the hint to every other peer; a victim that became ours during the
    // guard epoch is queued locally.
    private void RouteNetworkDamage(
        CoopAgentInfo victim,
        NetworkApplyBattleDamage damage)
    {
        if (armyMembership.IsArmyAgent(victim.Agent))
            damage = damage.ForAuthority(victim);

        string authorityControllerId = victim.CurrentAuthority;
        if (CarriesImpactHint(damage))
            network.SendAllBut(authorityControllerId, CreateImpactHint(damage));

        if (authorityControllerId == session.OwnControllerId)
            QueueOwnedDamage(damage);
        else
            network.Send(authorityControllerId, damage);
    }

    // Our own hit already landed natively, so it skips the presentation wait; the next deferred pass applies it.
    private void QueueOwnedDamage(NetworkApplyBattleDamage damage)
    {
        deferredDamage.Enqueue(new DeferredDamage(damage, needsPresentation: false,
            presentationEpoch, presentationTime));
    }

    private NetworkApplyBattleDamage CreateNetworkDamage(
        Guid victimId,
        PendingLocalDamage pending,
        bool isMount)
    {
        Blow blow = pending.Hit.Blow;
        AttackCollisionData collisionData = pending.Hit.CollisionData;
        BattleDamageData damageData = battleDamageDataMapper.Pack(in blow, in collisionData);
        var damage = new NetworkApplyBattleDamage(
            victimId,
            pending.AttackerId,
            damageData,
            blow.IsMissile,
            isMount,
            pending.ShotSequence,
            pending.MissileItemId,
            pending.MissileUsageIndex,
            session.OwnControllerId);
        damage.AttachDecodedData(blow, collisionData);
        return damage;
    }

    private void Handle_NetworkApplyBattleDamage(MessagePayload<NetworkApplyBattleDamage> payload)
    {
        NetworkApplyBattleDamage damage = payload.What;
        if (!battleDamageDataMapper.TryResolve(
                damage.DamageData,
                out Blow blow,
                out AttackCollisionData collisionData))
        {
            Logger.Error(
                "[BattleDamage] Dropping routed blow with invalid compact data: victimId={VictimId}",
                damage.VictimAgentId);
            return;
        }
        damage.AttachDecodedData(blow, collisionData);
        if (CarriesImpactHint(damage))
            coopMissionComponent.MissileHandler.RecordImpactHint(CreateImpactHint(damage));
        if (damage.VictimControllerId != null && !session.IsOwn(damage.VictimControllerId)) return;

        bool enqueued = false;
        lock (inboundDamageGate)
        {
            if (!disposed && !closing)
            {
                inboundDamage.Enqueue(damage);
                enqueued = true;
            }
        }

        if (enqueued)
            GameThread.RunSafe(DrainInboundDamage);
    }

    private static NetworkMissileImpactHint CreateImpactHint(NetworkApplyBattleDamage damage)
    {
        Vec3 impactVelocity = damage.Blow.WeaponRecord.Velocity;
        if (!MissileReplayPlanner.IsFinite(impactVelocity) || impactVelocity.LengthSquared <= 0.0001f)
            impactVelocity = damage.CollisionData.MissileVelocity;

        return new NetworkMissileImpactHint(damage.AttackerAgentId, damage.MissileShotSequence,
            damage.VictimAgentId, damage.IsMount, impactVelocity);
    }

    private void DrainInboundDamage()
    {
        while (inboundDamage.TryDequeue(out NetworkApplyBattleDamage damage))
        {
            var route = RouteInboundDamage(damage);
            if (route == DamageRoute.Drop) continue;

            bool missile = IsMissileDamage(damage);
            if (missile || route == DamageRoute.Defer || HasDeferredDamageFor(damage.VictimAgentId))
            {
                deferredDamage.Enqueue(new DeferredDamage(damage, missile,
                    presentationEpoch + (missile ? MinimumPresentationEpochs : 0),
                    presentationTime));
            }
            else
            {
                TryApplyNetworkDamage(damage, authorityWasVerified: true);
            }
        }
    }

    private bool HasDeferredDamageFor(Guid victimId)
    {
        foreach (DeferredDamage deferred in deferredDamage)
        {
            if (deferred.Damage.VictimAgentId == victimId)
                return true;
        }
        return false;
    }

    internal enum DamageRoute { Apply, Defer, Forward, Drop }

    internal static DamageRoute DecideRoute(long localRevision, bool ownsVictim, long? targetRevision)
    {
        // A non-army blow has no target revision. It is never deferred or forwarded.
        if (localRevision < targetRevision) return DamageRoute.Defer;
        if (ownsVictim) return DamageRoute.Apply;
        return localRevision > targetRevision ? DamageRoute.Forward : DamageRoute.Drop;
    }

    private DamageRoute Route(CoopAgentInfo info, NetworkApplyBattleDamage damage) =>
        DecideRoute(info.AuthorityRevision, info.CurrentAuthority == session.OwnControllerId,
            damage.VictimControllerId == null ? null : damage.VictimRevision);

    private bool IsAwaitingTransfer(NetworkApplyBattleDamage damage) =>
        damage.VictimControllerId != null
        && coopMissionComponent.AgentRegistry.TryGetAgentInfo(damage.VictimAgentId, out var info)
        && Route(info, damage) == DamageRoute.Defer;

    private bool IsWaiting(DeferredDamage deferred)
    {
        // Transfers wait in mission time. Missile reconstruction still has a wall-clock deadline.
        if (IsAwaitingTransfer(deferred.Damage))
            return presentationTime - deferred.EnqueuedPresentationTime < DamageTimeoutSeconds;
        if (!deferred.NeedsPresentation)
            return false;
        if (presentationEpoch < deferred.EarliestEpoch)
            return true;
        if (ElapsedSeconds(deferred.EnqueuedTimestamp) >= DamageTimeoutSeconds)
            return false;

        NetworkApplyBattleDamage damage = deferred.Damage;
        if (damage.AttackerAgentId != Guid.Empty && damage.MissileShotSequence != 0)
        {
            if (coopMissionComponent.MissileHandler.IsReconstructionPending(
                damage.AttackerAgentId, damage.MissileShotSequence))
            {
                return true;
            }

            if (reconstructions.TryGetValue((damage.AttackerAgentId, damage.MissileShotSequence),
                out ReconstructionInfo reconstruction))
            {
                if (presentationEpoch < reconstruction.Epoch + MinimumPresentationEpochs)
                    return true;
                return presentationTime < reconstruction.Time + EstimateFlightSeconds(damage, reconstruction);
            }
        }

        return presentationTime < deferred.EnqueuedPresentationTime + UnknownShotGraceSeconds;
    }

    private static float EstimateFlightSeconds(NetworkApplyBattleDamage damage, ReconstructionInfo reconstruction)
    {
        if (reconstruction.RemainingFlightSeconds > 0f)
            return Math.Min(MaximumFlightSeconds, reconstruction.RemainingFlightSeconds);

        Vec3 impact = MissileReplayPlanner.IsFinite(damage.Blow.GlobalPosition)
            ? damage.Blow.GlobalPosition
            : damage.CollisionData.CollisionGlobalPosition;
        Vec3 displacement = impact - reconstruction.Position;
        if (!MissileReplayPlanner.IsFinite(displacement) || reconstruction.Speed <= 1f)
            return MinimumFlightSeconds;

        Vec3 impactVelocity = damage.Blow.WeaponRecord.Velocity;
        if (!MissileReplayPlanner.IsFinite(impactVelocity) || impactVelocity.LengthSquared <= 1f)
            impactVelocity = damage.CollisionData.MissileVelocity;
        double impactSpeed = MissileReplayPlanner.IsFinite(impactVelocity)
            ? Math.Sqrt(impactVelocity.LengthSquared)
            : 0d;
        double averageSpeed = impactSpeed > 1d
            ? (reconstruction.Speed + impactSpeed) * 0.5d
            : reconstruction.Speed;
        float flight = (float)(Math.Sqrt(displacement.LengthSquared) / averageSpeed);
        return Math.Max(MinimumFlightSeconds, Math.Min(MaximumFlightSeconds, flight));
    }

    private DamageRoute RouteInboundDamage(NetworkApplyBattleDamage damage)
    {
        if (!coopMissionComponent.AgentRegistry.TryGetAgentInfo(damage.VictimAgentId, out var info))
        {
            // A dead victim means the sender hit the puppet before this owner's death broadcast reached it.
            var (level, reason) = ClassifyUnregisteredVictimDrop(damage, "unregistered-victim");
            Logger.Write(
                level,
                "[BattleDamage] Dropping routed blow at receive: victimId={VictimId} attackerId={AttackerId} " +
                "localController={LocalController} damage={Damage} riderKeyedMount={RiderKeyedMount} " +
                "missile={Missile} reason={Reason}",
                damage.VictimAgentId,
                damage.AttackerAgentId,
                session.OwnControllerId,
                damage.Blow.InflictedDamage,
                damage.IsMount,
                IsMissileDamage(damage),
                reason);
            return DamageRoute.Drop;
        }

        var route = Route(info, damage);
        if (route != DamageRoute.Drop) return route;

        // Only a handoff race sends a blow to a non-owner.
        if (Logger.IsEnabled(LogEventLevel.Debug))
        {
            Logger.Debug(
                "[BattleDamage] Dropping routed blow at receive: victimId={VictimId} attackerId={AttackerId} " +
                "localController={LocalController} currentAuthority={CurrentAuthority} damage={Damage} " +
                "reason=not-authority-at-receive",
                damage.VictimAgentId,
                damage.AttackerAgentId,
                session.OwnControllerId,
                info.CurrentAuthority,
                damage.Blow.InflictedDamage);
        }
        return DamageRoute.Drop;
    }

    // Picks the log level and reason for an unregistered-victim drop, at Debug when the victim is already a corpse.
    // Mounts are excluded because a mount blow is keyed by its rider's id, so a dead rider says nothing about the mount.
    private (LogEventLevel Level, string Reason) ClassifyUnregisteredVictimDrop(
        NetworkApplyBattleDamage damage,
        string fallbackReason)
    {
        if (!damage.IsMount
            && coopMissionComponent.AgentRegistry.TryGetCosmeticAgent(damage.VictimAgentId, out Agent corpse)
            && !corpse.IsActive())
            return (LogEventLevel.Debug, "victim-already-dead");

        return (LogEventLevel.Warning, fallbackReason);
    }

    private void ApplyDeferredDamage(NetworkApplyBattleDamage damage)
    {
        TryApplyNetworkDamage(damage, authorityWasVerified: true);
        if (damage.AttackerAgentId != Guid.Empty && damage.MissileShotSequence != 0)
            reconstructions.Remove((damage.AttackerAgentId, damage.MissileShotSequence));
    }

    private void TryApplyNetworkDamage(
        NetworkApplyBattleDamage damage,
        bool authorityWasVerified)
    {
        try
        {
            ApplyNetworkDamage(damage, authorityWasVerified);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Failed to apply routed battle damage");
        }
    }

    private static bool IsMissileDamage(NetworkApplyBattleDamage damage) =>
        damage.IsMissile || damage.Blow.IsMissile;

    // Every peer places its replay of a correlated missile shot from the hit; other blows matter only to the owner.
    private static bool CarriesImpactHint(NetworkApplyBattleDamage damage) =>
        IsMissileDamage(damage) && damage.MissileShotSequence != 0;

    private static double ElapsedSeconds(long timestamp) =>
        (Stopwatch.GetTimestamp() - timestamp) / (double)Stopwatch.Frequency;

    private void ApplyNetworkDamage(
        NetworkApplyBattleDamage damage,
        bool authorityWasVerified)
    {
        var registry = coopMissionComponent.AgentRegistry;
        if (!registry.TryGetAgentInfo(damage.VictimAgentId, out var info))
        {
            if (authorityWasVerified)
            {
                // An earlier queued blow can kill the victim after this one was accepted.
                var (level, reason) = ClassifyUnregisteredVictimDrop(damage, "registry-lost-after-accept");
                Logger.Write(
                    level,
                    "[BattleDamage] Dropping routed blow at apply: victimId={VictimId} attackerId={AttackerId} " +
                    "localController={LocalController} damage={Damage} reason={Reason}",
                    damage.VictimAgentId,
                    damage.AttackerAgentId,
                    session.OwnControllerId,
                    damage.Blow.InflictedDamage,
                    reason);
            }
            return;
        }
        var route = Route(info, damage);
        // IsWaiting already held this blow for the transfer until the deadline or the final flush.
        if (route == DamageRoute.Defer)
        {
            Logger.Warning("[BattleDamage] Dropping routed blow at apply: victimId={VictimId} attackerId={AttackerId} " +
                "revision={Revision} expected={Expected} damage={Damage} reason=transfer-not-applied",
                damage.VictimAgentId, damage.AttackerAgentId, info.AuthorityRevision, damage.VictimRevision, damage.Blow.InflictedDamage);
            return;
        }
        if (route == DamageRoute.Forward)
        {
            // Membership can change in flight. Forward only to a strictly newer decision.
            network.Send(info.CurrentAuthority, damage.ForAuthority(info));
            return;
        }
        if (route == DamageRoute.Drop)
        {
            if (authorityWasVerified)
            {
                Logger.Warning(
                    "[BattleDamage] Dropping routed blow at apply: victimId={VictimId} attackerId={AttackerId} " +
                    "localController={LocalController} currentAuthority={CurrentAuthority} damage={Damage} " +
                    "reason=authority-changed-after-accept",
                    damage.VictimAgentId,
                    damage.AttackerAgentId,
                    session.OwnControllerId,
                    info.CurrentAuthority,
                    damage.Blow.InflictedDamage);
            }
            return;
        }

        Agent victim = damage.IsMount ? info.Agent?.MountAgent : info.Agent;
        Blow blow = damage.Blow;
        AttackCollisionData collisionData = damage.CollisionData;
        Mission mission = Mission.Current;
        if (mission == null || victim == null || !victim.IsActive() || victim.Health <= 0)
        {
            if (authorityWasVerified)
            {
                Logger.Warning(
                    "[BattleDamage] Dropping routed blow at apply: victimId={VictimId} attackerId={AttackerId} " +
                    "localController={LocalController} damage={Damage} riderKeyedMount={RiderKeyedMount} " +
                    "missionPresent={MissionPresent} victimPresent={VictimPresent} " +
                    "victimActive={VictimActive} victimHealth={VictimHealth:0.0} reason=invalid-native-victim",
                    damage.VictimAgentId,
                    damage.AttackerAgentId,
                    session.OwnControllerId,
                    damage.Blow.InflictedDamage,
                    damage.IsMount,
                    mission != null,
                    victim != null,
                    victim?.IsActive() ?? false,
                    victim?.Health ?? -1f);
            }
            return;
        }

        bool hasNativeMountedPair = !blow.BlowFlag.HasAnyFlag(BlowFlags.CanDismount)
            || agentNativeMountState.HasMountedPair(victim);
        if (RemoveIncompatibleDismountFlag(ref blow, hasNativeMountedPair))
        {
            Logger.Debug(
                "[BattleDamage] Removed stale routed dismount reaction: victimId={VictimId} " +
                "victimIndex={VictimIndex} attackerId={AttackerId}",
                damage.VictimAgentId,
                victim.Index,
                damage.AttackerAgentId);
        }

        // The cosmetic identity outlives deregistration until native deletion, so this resolves a live attacker or its corpse.
        Agent attacker = registry.TryGetCosmeticAgent(damage.AttackerAgentId, out Agent cosmeticAttacker) ? cosmeticAttacker : null;
        // Vanilla HandleBlow calls IsEnemyOf on the blow owner for an AI victim in a formation, which throws without one.
        if (attacker == null && victim.Controller == AgentControllerType.AI && victim.Formation != null)
        {
            Logger.Warning(
                "[BattleDamage] Dropping routed blow at apply: victimId={VictimId} attackerId={AttackerId} " +
                "localController={LocalController} damage={Damage} reason=unresolved-attacker",
                damage.VictimAgentId,
                damage.AttackerAgentId,
                session.OwnControllerId,
                damage.Blow.InflictedDamage);
            return;
        }
        blow.OwnerId = attacker?.Index ?? -1;
        int routedDamage = blow.InflictedDamage;
        // The source calculated this blow against a puppet, so vanilla could not apply its main-agent multiplier.
        ApplyPlayerReceivedDamageMultiplier(victim, ref blow, ref collisionData);
        int inputDamage = blow.InflictedDamage;

        bool wasMissile = IsMissileDamage(damage);
        // The victim owner relays blood so a fatal effect stays ordered before its death broadcast.
        coopMissionComponent.CombatHitPresentationHandler.PresentRoutedMeleeBlood(
            victim,
            attacker,
            in blow,
            in collisionData,
            damage.SourceControllerId);
        if (wasMissile)
        {
            blow.WeaponRecord._isMissile = false;
            blow.WeaponRecord.AffectorWeaponSlotOrMissileIndex = -1;
        }

        float healthBefore = victim.Health;
        var mortalityBefore = victim.CurrentMortalityState;
        bool disableDying = mission.DisableDying;
        MissionMode missionMode = mission.Mode;
        Agent mountBeforeBlow = victim.IsMount ? null : victim.MountAgent;
        WeaponComponentData routedWeapon =
            battleDamageDataMapper.ResolveMissileWeapon(damage.MissileItemId, damage.MissileUsageIndex);
        try
        {
            BattleSpawnGate.RunWithRoutedBlow(routedWeapon, damage.SourceControllerId,
                () => victim.RegisterBlow(blow, in collisionData));
        }
        finally
        {
            puppetMountStateRepairer.PreserveRiderlessPuppet(mountBeforeBlow);
        }

        float healthAfter = victim.Health;
        float appliedDamage = healthBefore - healthAfter;
        bool activeAfter = victim.IsActive();
        var mortalityAfter = victim.CurrentMortalityState;
        if (Logger.IsEnabled(LogEventLevel.Debug))
        {
            Logger.Debug(
                "[BattleDamage] Applied routed blow: victimId={VictimId} victimAuthority={VictimAuthority} " +
                "victimIndex={VictimIndex} victimName={VictimName} attackerId={AttackerId} " +
                "sourceController={SourceController} routedDamage={RoutedDamage} inputDamage={InputDamage} " +
                "appliedDamage={AppliedDamage:0.0} " +
                "victimIsMount={VictimIsMount} riderKeyedMount={RiderKeyedMount} missile={Missile} " +
                "healthBefore={HealthBefore:0.0} healthAfter={HealthAfter:0.0} activeAfter={ActiveAfter} " +
                "mortalityBefore={MortalityBefore} mortalityAfter={MortalityAfter} " +
                "disableDying={DisableDying} missionMode={MissionMode}",
                damage.VictimAgentId,
                info.CurrentAuthority,
                victim.Index,
                victim.Name,
                damage.AttackerAgentId,
                damage.SourceControllerId,
                routedDamage,
                inputDamage,
                appliedDamage,
                victim.IsMount,
                damage.IsMount,
                wasMissile,
                healthBefore,
                healthAfter,
                activeAfter,
                mortalityBefore,
                mortalityAfter,
                disableDying,
                missionMode);
        }

        if (inputDamage > 0 && activeAfter && appliedDamage <= 0f &&
            ShouldLogNoHealthReductionWarning(damage.VictimAgentId, out int suppressedHits))
        {
            Logger.Warning(
                "[BattleDamage] Routed blow did not reduce health: victimId={VictimId} " +
                "victimAuthority={VictimAuthority} victimIndex={VictimIndex} attackerId={AttackerId} " +
                "inputDamage={InputDamage} appliedDamage={AppliedDamage:0.0} victimIsMount={VictimIsMount} " +
                "healthBefore={HealthBefore:0.0} healthAfter={HealthAfter:0.0} " +
                "mortalityBefore={MortalityBefore} mortalityAfter={MortalityAfter} " +
                "disableDying={DisableDying} missionMode={MissionMode} suppressedHits={SuppressedHits}",
                damage.VictimAgentId,
                info.CurrentAuthority,
                victim.Index,
                damage.AttackerAgentId,
                inputDamage,
                appliedDamage,
                victim.IsMount,
                healthBefore,
                healthAfter,
                mortalityBefore,
                mortalityAfter,
                disableDying,
                missionMode,
                suppressedHits);
        }

        if (healthAfter > 0 && victim.Character is CharacterObject character && character.IsHero
            && character.HeroObject is Hero hero)
        {
            RequestSurvivingHeroHealth(hero, healthAfter);
        }

        // Last and caught here, so a diagnostic throw neither costs the blow nor reads as a failed apply in a #5218 log.
        try
        {
            visibilityDiagnostics.CheckRoutedAttacker(damage.AttackerAgentId, attacker, victim, wasMissile);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "[PuppetVisibility] Routed attacker check failed after the blow landed");
        }
    }

    // Agent health reaches Hero.HitPoints only at the agent's removal, so the hero's health owner asks the server to mirror
    // surviving damage; Hero.HitPoints is server-authoritative, so a client never writes it (as CoopAgentOrigin reports it).
    private void RequestSurvivingHeroHealth(Hero hero, float health)
    {
        if (!hero.IsHealthControlledByThisInstance()) return;

        int hitPoints = Math.Max(1, (int)health);
        if (hero.HitPoints == hitPoints) return;

        messageBroker.Publish(this, new HeroHitPointsChangeRequested(hero, hitPoints));
    }

    internal static bool RemoveIncompatibleDismountFlag(
        ref Blow blow,
        bool hasNativeMountedPair)
    {
        if (hasNativeMountedPair
            || !blow.BlowFlag.HasAnyFlag(BlowFlags.CanDismount))
        {
            return false;
        }

        blow.BlowFlag &= ~BlowFlags.CanDismount;
        return true;
    }

    private bool ShouldLogNoHealthReductionWarning(Guid victimId, out int suppressedHits)
    {
        long now = Stopwatch.GetTimestamp();
        if (!noHealthReductionWarnings.TryGetValue(victimId, out var warningState))
        {
            noHealthReductionWarnings[victimId] = new NoHealthReductionWarningState
            {
                LastWarningTimestamp = now
            };
            suppressedHits = 0;
            return true;
        }

        if (ElapsedSeconds(warningState.LastWarningTimestamp) < NoHealthReductionWarningIntervalSeconds)
        {
            warningState.SuppressedHits++;
            suppressedHits = warningState.SuppressedHits;
            return false;
        }

        suppressedHits = warningState.SuppressedHits;
        warningState.LastWarningTimestamp = now;
        warningState.SuppressedHits = 0;
        return true;
    }

    private static void ApplyPlayerReceivedDamageMultiplier(
        Agent victim,
        ref Blow blow,
        ref AttackCollisionData collisionData)
    {
        if (!victim.IsMainAgent)
            return;

        int scaledDamage = TaleWorlds.Library.MathF.Round(
            blow.InflictedDamage * Mission.Current.DamageToPlayerMultiplier);
        blow.InflictedDamage = scaledDamage;
        collisionData.InflictedDamage = scaledDamage;
    }
}
