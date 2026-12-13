using Common;
using Common.Messaging;
using Common.Util;
using Missions.Agents.Handlers;
using Missions.Agents;
using Missions.Battles;
using Missions.Missiles.Message;
using System;
using System.Collections.Generic;
using TaleWorlds.Core;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace Missions.Missiles.Handlers;

public partial class MissileHandler
{
    private const int MaxTrackedOutcomes = 8192;
    private const float RotationRoundTripToleranceSquared = 4e-12f;
    internal static readonly TimeSpan PendingOutcomeLifetime = TimeSpan.FromSeconds(30);
    // Expiry only bounds memory, so a quarter second of slack on a 30 s lifetime is harmless.
    internal static readonly TimeSpan OutcomePruneInterval = TimeSpan.FromSeconds(0.25);
    private readonly IWeaponDropWorldItemSpawner worldItemSpawner;
    private readonly INetworkWorldItemRegistry worldItemRegistry;
    private readonly INavalShipEngine shipEngine;
    private readonly IMissionObjectPath objectPath;
    private readonly Dictionary<Guid, ReplayOutcome> replayOutcomes = new();
    // Completed identities suppress duplicates without entering the per-frame retry and expiry scan.
    private readonly HashSet<Guid> completedOutcomes = new();
    private readonly Queue<Guid> completedOutcomeOrder = new();
    private readonly Dictionary<Guid, (NetworkMissileOutcome Message, DateTime Expires)> pendingOutcomes = new();
    // Replays that were given an outcome, so the per-frame retry skips shots still waiting for one.
    private readonly List<Guid> receivedOutcomeIds = new();
    private DateTime lastOutcomePrune = DateTime.MinValue;
    private readonly Dictionary<SpawnedItemEntity, Guid> bouncingItems = new();
    // Vanilla appends each body attachment and spawns it by that index when the agent becomes a corpse.
    private readonly Dictionary<Agent, Dictionary<int, Guid>> bodyMissileItemIds = new();
    private readonly HashSet<int> missingSceneParentIds = new();
    private long sentOutcomes;
    private long skippedOutcomes;

    private sealed class ReplayOutcome
    {
        public MissionWeapon Weapon { get; }
        public Mission.Missile Missile { get; set; }
        public NetworkMissileOutcome Message { get; private set; }
        public bool Applied { get; set; }
        public DateTime Expires { get; private set; }

        public ReplayOutcome(MissionWeapon weapon, DateTime expires)
        {
            Weapon = weapon;
            Expires = expires;
        }

        public bool HasExpired(DateTime now) => Expires <= now;

        // Only the first outcome counts; a later copy keeps the original deadline.
        // Call through AttachOutcome, which lists the replay for the per-frame retry.
        public bool Attach(NetworkMissileOutcome message, DateTime expires)
        {
            if (Message != null) return false;
            Message = message;
            Expires = expires;
            return true;
        }
    }

    public Guid PrepareCollision(Mission.Missile missile, ref Mission.MissileCollisionReaction reaction)
    {
        if (disposed || reaction == Mission.MissileCollisionReaction.PassThrough) return Guid.Empty;

        if (reconstructedShots.TryGetValue(missile.Index, out var replay)
            && ReferenceEquals(replay.Missile, missile))
        {
            reaction = Mission.MissileCollisionReaction.BecomeInvisible;
            return Guid.Empty;
        }

        return localShots.TryGetValue(missile.Index, out var local)
            ? CreateMissileItemId(local.AgentId, local.ShotSequence)
            : Guid.Empty;
    }

    public void ReportCollision(Guid worldItemId, Mission.Missile missile, Mission.MissileCollisionReaction reaction,
        MatrixFrame frame, Agent victim, bool shield, sbyte boneIndex, MissionObject parent)
    {
        if (disposed || worldItemId == Guid.Empty) return;

        if (reaction == Mission.MissileCollisionReaction.BecomeInvisible)
        {
            skippedOutcomes++;
            Logger.Debug("[MissileOutcome] sent={Sent} skipped={Skipped}", sentOutcomes, skippedOutcomes);
            return;
        }

        if (reaction == Mission.MissileCollisionReaction.Stick && victim != null)
        {
            if (!shield) RecordBodyMissile(victim, worldItemId);
            if (!networkAgentRegistry.TryGetCosmeticAgentId(victim, out Guid victimId))
            {
                Logger.Warning("Failed to get Agent id for missile attachment to {Agent}", victim);
                return;
            }

            SendOutcome(worldItemId, shield ? MissileOutcomeKind.Shield : MissileOutcomeKind.Body, frame,
                victimId, shield ? 0 : boneIndex, 0f,
                shieldSlot: shield ? victim.GetOffhandWieldedItemIndex() : EquipmentIndex.WeaponItemBeginSlot);
            return;
        }

        SpawnedItemEntity item = missile.Entity?.GetFirstScriptOfType<SpawnedItemEntity>();
        if (item == null) return;

        // The shot still names its item even if native deletion already retired the shooter identity.
        if (!worldItemRegistry.TryGetId(item, out Guid registeredId) || registeredId != worldItemId)
            messageBroker.Publish(this, new MissileItemIdentified(item, worldItemId));

        if (reaction == Mission.MissileCollisionReaction.BounceBack)
        {
            if (bouncingItems.Count < MaxTrackedOutcomes)
                bouncingItems[item] = worldItemId;
            else
                Logger.Warning("Dropping missile settle tracking: {Count} outcomes are pending", bouncingItems.Count);
        }
        else if (reaction == Mission.MissileCollisionReaction.Stick
            && worldItemSpawner.TryGetState(item, out var globalFrame, out float lifeTime))
        {
            SendWorldOutcome(worldItemId, MissileOutcomeKind.Ground, globalFrame, lifeTime, parent, item.GameEntity.Parent);
        }
    }

    private void HandlePhysicsSettled(MessagePayload<MissilePhysicsSettled> payload)
    {
        SpawnedItemEntity item = payload.What.Item;
        if (disposed || !bouncingItems.TryGetValue(item, out Guid itemId)) return;

        bouncingItems.Remove(item);
        if (!worldItemSpawner.TryGetState(item, out var frame, out float lifeTime)) return;

        MissionObject parent = null;
        if (item._groundEntityWhenDisabled != null)
        {
            foreach (MissionObject candidate in Mission.Current.MissionObjects)
            {
                if (candidate.GameEntity != item._groundEntityWhenDisabled.WeakEntity) continue;
                parent = candidate;
                break;
            }
            if (parent == null)
            {
                Logger.Warning("Failed to get mission object for settled missile parent {WorldItemId}", itemId);
                return;
            }
        }
        SendWorldOutcome(itemId, MissileOutcomeKind.BounceSettled, frame, lifeTime, parent);
    }

    private void SendWorldOutcome(Guid itemId, MissileOutcomeKind kind, MatrixFrame frame,
        float remainingLifeTime, MissionObject parent, WeakGameEntity attachmentParent = default)
    {
        int? sceneId = null;
        Guid? worldItemId = null;
        Guid? shipId = null;
        string shipObjectKey = null;
        int? shipObjectIndex = null;
        string parentEntityPath = null;
        if (parent != null)
        {
            if (!parent.Id.CreatedAtRuntime)
                sceneId = parent.Id.Id;
            else if (parent is SpawnedItemEntity item && worldItemRegistry.TryGetId(item, out Guid parentId))
                worldItemId = parentId;
            else
            {
                // The component owns the actual mission's transient ship registry.
                var ships = Mission.Current.GetMissionBehavior<CoopMissionController>()?.MissionComponent.ShipRegistry;
                if (ships != null && ships.TryGetByHull(parent, out var ship))
                    shipId = ship.ShipId;
                else if (ships != null && shipEngine != null)
                {
                    foreach (var candidate in ships.Ships)
                    {
                        if (candidate.Hull == null || !shipEngine.TryDescribeObject(candidate.Hull, parent,
                            out shipObjectKey, out int objectIndex)) continue;
                        shipObjectIndex = objectIndex;
                        shipId = candidate.ShipId;
                        break;
                    }
                }
                if (!shipId.HasValue)
                {
                    Logger.Warning("Failed to get network identity for missile parent {ParentId}", parent.Id);
                    return;
                }
            }
            if (kind == MissileOutcomeKind.BounceSettled) attachmentParent = parent.GameEntity;
            if (attachmentParent != parent.GameEntity)
            {
                parentEntityPath = objectPath.Describe(attachmentParent, parent.GameEntity);
                if (parentEntityPath == null)
                {
                    Logger.Warning("Failed to get entity path for missile parent {ParentId}", parent.Id);
                    return;
                }
            }
            frame = attachmentParent.GetGlobalFrame().TransformToLocalNonOrthogonal(in frame);
        }
        SendOutcome(itemId, kind, frame, null, 0, remainingLifeTime, sceneId, worldItemId, shipId,
            shipObjectKey, shipObjectIndex, parentEntityPath);
    }

    private void SendOutcome(Guid itemId, MissileOutcomeKind kind, MatrixFrame frame, Guid? victimId,
        int boneIndex, float remainingLifeTime,
        int? parentMissionObjectId = null, Guid? parentWorldItemId = null, Guid? parentShipId = null,
        string parentShipObjectKey = null, int? parentShipObjectIndex = null, string parentEntityPath = null,
        EquipmentIndex shieldSlot = EquipmentIndex.WeaponItemBeginSlot)
    {
        Mat3 rotation = frame.rotation;
        Quaternion quaternion = Quaternion.QuaternionFromMat3(rotation);
        Mat3 decoded = quaternion.ToMat3();
        bool exact = victimId.HasValue
            || (rotation.s - decoded.s).LengthSquared > RotationRoundTripToleranceSquared
            || (rotation.f - decoded.f).LengthSquared > RotationRoundTripToleranceSquared
            || (rotation.u - decoded.u).LengthSquared > RotationRoundTripToleranceSquared;
        float[] orientation = exact
            ? new[] { rotation.s.x, rotation.s.y, rotation.s.z, rotation.f.x, rotation.f.y, rotation.f.z,
                rotation.u.x, rotation.u.y, rotation.u.z }
            : new[] { quaternion.X, quaternion.Y, quaternion.Z, quaternion.W };

        network.SendAll(new NetworkMissileOutcome(itemId, kind, frame.origin, orientation,
            victimId, boneIndex, remainingLifeTime, parentMissionObjectId, parentWorldItemId, parentShipId,
            parentShipObjectKey, parentShipObjectIndex, parentEntityPath, shieldSlot));
        sentOutcomes++;
        Logger.Debug("[MissileOutcome] sent={Sent} skipped={Skipped} kind={Kind}",
            sentOutcomes, skippedOutcomes, kind);
    }

    private void ReceiveOutcome(MessagePayload<NetworkMissileOutcome> payload)
    {
        GameThread.RunSafe(() =>
        {
            if (disposed) return;

            NetworkMissileOutcome message = payload.What;
            if (completedOutcomes.Contains(message.WorldItemId)) return;
            if (replayOutcomes.TryGetValue(message.WorldItemId, out var replay))
            {
                DateTime now = utcNow();
                AttachOutcome(message.WorldItemId, replay, message, now.Add(PendingOutcomeLifetime));
                TryCompleteOutcome(message.WorldItemId, replay, now);
                return;
            }
            if (pendingOutcomes.ContainsKey(message.WorldItemId)) return;
            // Only outcomes whose shots have not arrived need a separate bounded slot.
            if (pendingOutcomes.Count >= MaxTrackedOutcomes)
            {
                Logger.Warning("Dropping missile outcome: {Count} shots are pending", pendingOutcomes.Count);
                return;
            }
            pendingOutcomes.Add(message.WorldItemId, (message, utcNow().Add(PendingOutcomeLifetime)));
        });
    }

    private bool TryTrackOutcome(Guid itemId, MissionWeapon weapon, DateTime now, out ReplayOutcome replay)
    {
        if (replayOutcomes.TryGetValue(itemId, out replay)) return true;
        while (replayOutcomes.Count + completedOutcomes.Count >= MaxTrackedOutcomes && completedOutcomeOrder.Count > 0)
            completedOutcomes.Remove(completedOutcomeOrder.Dequeue());
        if (replayOutcomes.Count >= MaxTrackedOutcomes) return false;

        replay = new ReplayOutcome(weapon, now.Add(PendingOutcomeLifetime));
        if (pendingOutcomes.TryGetValue(itemId, out var pending))
        {
            AttachOutcome(itemId, replay, pending.Message, pending.Expires);
            pendingOutcomes.Remove(itemId);
        }
        replayOutcomes.Add(itemId, replay);
        return true;
    }

    // Lists the replay for the per-frame retry the first time it gets an outcome.
    private void AttachOutcome(Guid itemId, ReplayOutcome replay, NetworkMissileOutcome message, DateTime expires)
    {
        if (replay.Attach(message, expires)) receivedOutcomeIds.Add(itemId);
    }

    private bool TryCompleteOutcome(Guid itemId, ReplayOutcome replay, DateTime now)
    {
        if (replay.HasExpired(now) || !TryApplyOutcome(replay.Message, replay)) return false;
        replayOutcomes.Remove(itemId);
        return true;
    }

    private bool TryApplyOutcome(NetworkMissileOutcome message, ReplayOutcome replay)
    {
        if (replay.Applied) return true;
        Mission mission = Mission.Current;
        if (mission == null || !worldItemSpawner.IsReady) return false;

        float[] rotation = message.Rotation;
        if (rotation == null || (rotation.Length != 4 && rotation.Length != 9))
            return false;
        Mat3 orientation = rotation.Length == 4
            ? new Quaternion(rotation[0], rotation[1], rotation[2], rotation[3]).ToMat3()
            : new Mat3(new Vec3(rotation[0], rotation[1], rotation[2]),
                new Vec3(rotation[3], rotation[4], rotation[5]), new Vec3(rotation[6], rotation[7], rotation[8]));
        var frame = new MatrixFrame(orientation, message.Origin);

        using var allowed = new AllowedThread();
        MissionWeapon weapon = replay.Weapon;
        if (message.Kind == MissileOutcomeKind.Body || message.Kind == MissileOutcomeKind.Shield)
        {
            if (!message.VictimId.HasValue
                || !networkAgentRegistry.TryGetCosmeticAgent(message.VictimId.Value, out var victim)
                || victim == null || victim.Mission != mission)
                return false;

            if (message.Kind == MissileOutcomeKind.Shield)
            {
                // The shooter's slot, so a later shield switch doesn't move it; wait while that slot holds no shield here.
                EquipmentIndex shieldSlot = message.ShieldSlot;
                if (shieldSlot < EquipmentIndex.WeaponItemBeginSlot || shieldSlot >= EquipmentIndex.NumAllWeaponSlots
                    || victim.Equipment[shieldSlot].IsEmpty || !victim.Equipment[shieldSlot].IsShield())
                    return false;
                victim.AttachWeaponToWeapon(shieldSlot, weapon, null, ref frame);
            }
            // A cosmetic id can outlive the visual entity. Finish the outcome and remove the missile if it is gone.
            else if (agentVisualActionAccessor.HasVisualEntity(victim))
            {
                victim.AttachWeaponToBone(weapon, null, (sbyte)message.BoneIndex, ref frame);
                RecordBodyMissile(victim, message.WorldItemId);
            }
            else
                Logger.Debug("[MissileOutcome] skipped body attach for {VictimId}: victim has no visual entity", message.VictimId);
        }
        else
        {
            if (!TryResolveParent(message, mission, out var parent)) return false;
            GameEntity attachmentParent = null;
            if (parent != null)
            {
                var entity = message.ParentEntityPath == null ? parent.GameEntity
                    : objectPath.Resolve(parent.GameEntity, message.ParentEntityPath);
                if (!entity.IsValid) return false;
                attachmentParent = GameEntity.CreateFromWeakEntity(entity);
            }

            bool settledBounce = message.Kind == MissileOutcomeKind.BounceSettled;
            Mission.WeaponSpawnFlags flags = Mission.WeaponSpawnFlags.AsMissile
                | (settledBounce ? Mission.WeaponSpawnFlags.WithPhysics : Mission.WeaponSpawnFlags.WithStaticPhysics);
            if (!worldItemSpawner.TrySpawn(ref weapon, flags, true, message.RemainingLifeTime, frame, out var item, parent,
                settledBounce ? null : attachmentParent))
                return false;

            // Spawn at the final frame because co-op does not tick vanilla's multiplayer frame fade.
            if (settledBounce)
                item.StopPhysicsAndSetFrameForClient(frame, attachmentParent);
            messageBroker.Publish(this, new MissileItemIdentified(item, message.WorldItemId));
        }

        replay.Applied = true;
        MarkOutcomeCompleted(message.WorldItemId);
        Mission.Missile missile = replay.Missile;
        replay.Missile = null;
        if (missile != null && mission._missilesDictionary.TryGetValue(missile.Index, out var flying)
            && ReferenceEquals(flying, missile))
        {
            missile.Entity.Remove(81);
            mission.RemoveMissileAsClient(missile.Index);
        }
        return true;
    }

    private bool TryResolveParent(NetworkMissileOutcome message, Mission mission, out MissionObject parent)
    {
        parent = null;
        if (message.ParentMissionObjectId.HasValue)
        {
            int id = message.ParentMissionObjectId.Value;
            if (missingSceneParentIds.Contains(id)) return false;
            foreach (MissionObject candidate in mission.MissionObjects)
            {
                if (candidate.Id.CreatedAtRuntime || candidate.Id.Id != id) continue;
                parent = candidate;
                return true;
            }
            missingSceneParentIds.Add(id);
            return false;
        }
        if (message.ParentWorldItemId.HasValue)
        {
            if (!worldItemRegistry.TryGet(message.ParentWorldItemId.Value, out var item)
                || !worldItemSpawner.IsPresent(item)) return false;
            parent = item;
        }
        if (message.ParentShipId.HasValue)
        {
            var ships = mission.GetMissionBehavior<CoopMissionController>()?.MissionComponent.ShipRegistry;
            if (ships == null || !ships.TryGet(message.ParentShipId.Value, out var ship) || ship.Hull == null)
                return false;
            parent = message.ParentShipObjectIndex.HasValue
                ? shipEngine?.ResolveObject(ship.Hull, message.ParentShipObjectKey ?? string.Empty, message.ParentShipObjectIndex.Value)
                : ship.Hull;
            return parent != null;
        }
        return true;
    }

    // Reconstruct and ReceiveOutcome skip completed ids, so the shot can't be tracked again.
    private void MarkOutcomeCompleted(Guid itemId)
    {
        completedOutcomes.Add(itemId);
        completedOutcomeOrder.Enqueue(itemId);
    }

    // [Game thread] Every mission tick.
    private void UpdateOutcomes(DateTime now)
    {
        if (disposed) return;

        bool hasOutcomeState = replayOutcomes.Count > 0 || pendingOutcomes.Count > 0 || bouncingItems.Count > 0;
        // A clock stepped back also prunes, so it can't hold the throttle shut.
        bool pruneDue = now - lastOutcomePrune >= OutcomePruneInterval || now < lastOutcomePrune;
        if (hasOutcomeState && pruneDue)
        {
            lastOutcomePrune = now;
            try
            {
                PruneOutcomes(now);
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Failed to prune missile outcomes");
            }
        }
        RetryReceivedOutcomes(now);
    }

    // Keeps ids whose outcome can't apply yet; drops ids whose replay is gone or applied, or whose apply threw.
    private void RetryReceivedOutcomes(DateTime now)
    {
        int kept = 0;
        for (int i = 0; i < receivedOutcomeIds.Count; i++)
        {
            Guid itemId = receivedOutcomeIds[i];
            if (!replayOutcomes.TryGetValue(itemId, out var replay) || replay.Message == null) continue;
            try
            {
                if (TryCompleteOutcome(itemId, replay, now)) continue;
            }
            catch (Exception ex)
            {
                // A throw may have half-applied it, so finish it now rather than retry or hold its slot.
                Logger.Error(ex, "Failed to apply missile outcome {WorldItemId}", itemId);
                replayOutcomes.Remove(itemId);
                MarkOutcomeCompleted(itemId);
                continue;
            }
            receivedOutcomeIds[kept++] = itemId;
        }
        receivedOutcomeIds.RemoveRange(kept, receivedOutcomeIds.Count - kept);
    }

    private void PruneOutcomes(DateTime now)
    {
        List<Guid> finished = null;
        foreach (var pending in pendingOutcomes)
        {
            if (pending.Value.Expires <= now)
            {
                Logger.Warning("Failed to get missile shot using {WorldItemId}", pending.Key);
                (finished ??= new List<Guid>()).Add(pending.Key);
            }
        }
        if (finished != null)
            foreach (Guid itemId in finished) pendingOutcomes.Remove(itemId);

        List<Guid> expired = null;
        foreach (var replay in replayOutcomes)
        {
            if (replay.Value.HasExpired(now))
            {
                if (replay.Value.Message != null)
                    Logger.Warning("Failed to apply missile outcome using {WorldItemId}: victim={VictimId} parent={ParentId}",
                        replay.Key, replay.Value.Message.VictimId, replay.Value.Message.ParentMissionObjectId);
                (expired ??= new List<Guid>()).Add(replay.Key);
            }
        }
        if (expired != null)
            foreach (Guid itemId in expired) replayOutcomes.Remove(itemId);

        List<SpawnedItemEntity> removed = null;
        foreach (var bounce in bouncingItems)
        {
            if (!worldItemSpawner.IsPresent(bounce.Key))
                (removed ??= new List<SpawnedItemEntity>()).Add(bounce.Key);
        }
        if (removed != null)
        {
            foreach (SpawnedItemEntity item in removed)
                bouncingItems.Remove(item);
        }
    }
}
