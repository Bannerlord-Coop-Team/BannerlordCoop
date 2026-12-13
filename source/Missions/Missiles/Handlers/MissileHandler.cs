using Common.Logging;
using Common.Messaging;
using GameInterface.Services.MapEvents;
using Missions.Agents.Handlers;
using Missions.Agents;
using Missions.Battles;
using Missions.Missiles.Message;
using Serilog;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using TaleWorlds.Core;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.ObjectSystem;

namespace Missions.Missiles.Handlers;

/// <summary>Synchronizes missiles fired by registered mission agents.</summary>
public interface IMissileHandler : IHandler
{
#if DEBUG
    int ForcedBouncesRemaining { get; set; }
    void PrepareForcedBounce(ref AttackCollisionData collision, Agent victim, ref WeaponFlags flags);
#endif
    void DrainPendingShots();
    bool IsReconstructionPending(Guid agentId, long shotSequence);
    bool TryGetLocalShot(int missileIndex, out Guid agentId, out long shotSequence);
    void RecordImpactHint(Guid attackerAgentId, long shotSequence, Guid victimAgentId,
        bool isMountFallback, Vec3 impactVelocity);
    Guid PrepareCollision(Mission.Missile missile, ref Mission.MissileCollisionReaction reaction);
    void ReportCollision(Guid worldItemId, Mission.Missile missile, Mission.MissileCollisionReaction reaction,
        MatrixFrame frame, Agent victim, bool shield, sbyte boneIndex, MissionObject parent);
    void ForgetDeletedAgent(Agent agent);
}

/// <inheritdoc/>
public partial class MissileHandler : IMissileHandler
{
#if DEBUG
    public int ForcedBouncesRemaining { get; set; }

    public void PrepareForcedBounce(ref AttackCollisionData collision, Agent victim, ref WeaponFlags flags)
    {
        if (disposed || ForcedBouncesRemaining <= 0 || victim != null
            || !localShots.ContainsKey(collision.AffectorWeaponSlotOrMissileIndex)
            || !flags.HasAnyFlag(WeaponFlags.AmmoSticksWhenShot) || flags.HasAnyFlag(WeaponFlags.Burning)
            || collision.MissileGoneUnderWater || collision.MissileGoneOutOfBorder) return;
        var material = PhysicsMaterial.GetFromIndex(collision.PhysicsMaterialIndex);
        var materialFlags = material.IsValid ? material.GetFlags() : PhysicsMaterialFlags.None;
        if ((materialFlags & (PhysicsMaterialFlags.DontStickMissiles | PhysicsMaterialFlags.AttacksCanPassThrough)) != 0) return;

        flags &= ~(WeaponFlags.AmmoSticksWhenShot | WeaponFlags.AmmoBreakOnBounceBackMask);
        ForcedBouncesRemaining--;
        Logger.Debug("[MissileDebug] forced bounce remaining={Remaining}", ForcedBouncesRemaining);
    }
#endif
    private static readonly ILogger Logger = LogManager.GetLogger<MissileHandler>();

    private readonly IBattleNetwork network;
    private readonly IMessageBroker messageBroker;
    private readonly INetworkAgentRegistry networkAgentRegistry;
    private readonly IMissileOrientationCodec orientationCodec;
    private readonly IAgentVisualActionAccessor agentVisualActionAccessor;
    private readonly ConcurrentQueue<(NetworkAgentShoot Shot, int Attempts)> pendingShots = new();
    private readonly ConcurrentDictionary<(Guid AgentId, long ShotSequence), byte> pendingReconstructions = new();
    private readonly ConcurrentDictionary<(Guid AgentId, long ShotSequence), ImpactHint> impactHints = new();
    private readonly Dictionary<int, (Guid AgentId, long ShotSequence)> localShots = new();
    private readonly Dictionary<int, (Mission.Missile Missile, Guid AgentId, long ShotSequence)> reconstructedShots = new();
    private long nextShotSequence = CreateShotSequenceSeed();
    private volatile bool disposed;
    private const int MaxReconstructionAttempts = 30;

    private readonly struct ImpactHint
    {
        public Guid VictimAgentId { get; }
        public bool IsMountFallback { get; }
        public Vec3 ImpactVelocity { get; }

        public ImpactHint(Guid victimAgentId, bool isMountFallback, Vec3 impactVelocity)
        {
            VictimAgentId = victimAgentId;
            IsMountFallback = isMountFallback;
            ImpactVelocity = impactVelocity;
        }
    }

    public MissileHandler(IBattleNetwork network, IMessageBroker messageBroker,
        INetworkAgentRegistry networkAgentRegistry, IMissileOrientationCodec orientationCodec,
        IWeaponDropWorldItemSpawner worldItemSpawner, INetworkWorldItemRegistry worldItemRegistry,
        IMissionObjectPath objectPath, IAgentVisualActionAccessor agentVisualActionAccessor,
        INavalShipEngine shipEngine = null)
    {
        this.network = network;
        this.messageBroker = messageBroker;
        this.networkAgentRegistry = networkAgentRegistry;
        this.orientationCodec = orientationCodec;
        this.agentVisualActionAccessor = agentVisualActionAccessor;
        this.worldItemSpawner = worldItemSpawner;
        this.worldItemRegistry = worldItemRegistry;
        this.shipEngine = shipEngine;
        this.objectPath = objectPath;
        messageBroker.Subscribe<AgentShoot>(AgentShootSend);
        messageBroker.Subscribe<NetworkAgentShoot>(AgentShootReceive);
        messageBroker.Subscribe<MissileItemDropped>(Handle_MissileItemDropped);
        messageBroker.Subscribe<MissileItemSpawnedOnCorpse>(Handle_MissileItemSpawnedOnCorpse);
        messageBroker.Subscribe<MissileRemoved>(Handle_MissileRemoved);
        messageBroker.Subscribe<NetworkMissileOutcome>(ReceiveOutcome);
        messageBroker.Subscribe<MissilePhysicsSettled>(HandlePhysicsSettled);
    }

    ~MissileHandler() => Dispose();

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        messageBroker.Unsubscribe<AgentShoot>(AgentShootSend);
        messageBroker.Unsubscribe<NetworkAgentShoot>(AgentShootReceive);
        messageBroker.Unsubscribe<MissileItemDropped>(Handle_MissileItemDropped);
        messageBroker.Unsubscribe<MissileItemSpawnedOnCorpse>(Handle_MissileItemSpawnedOnCorpse);
        messageBroker.Unsubscribe<MissileRemoved>(Handle_MissileRemoved);
        messageBroker.Unsubscribe<NetworkMissileOutcome>(ReceiveOutcome);
        messageBroker.Unsubscribe<MissilePhysicsSettled>(HandlePhysicsSettled);
        pendingReconstructions.Clear();
        impactHints.Clear();
        localShots.Clear();
        reconstructedShots.Clear();
        replayOutcomes.Clear();
        completedOutcomes.Clear();
        completedOutcomeOrder.Clear();
        pendingOutcomes.Clear();
        receivedOutcomeIds.Clear();
        bouncingItems.Clear();
        bodyMissileItemIds.Clear();
        missingSceneParentIds.Clear();
        while (pendingShots.TryDequeue(out _)) { }
    }

    private void AgentShootSend(MessagePayload<AgentShoot> payload)
    {
        if (!networkAgentRegistry.IsLocallyControlled(payload.What.Agent))
            return;

        if (!networkAgentRegistry.TryGetAgentInfo(payload.What.Agent, out var agentInfo))
        {
            Logger.Warning("No agentID was found for the Agent: {agent}", payload.What.Agent);
            return;
        }

        MissionWeapon missileWeapon = payload.What.MissionWeapon.CurrentUsageItem.IsRangedWeapon
            && payload.What.MissionWeapon.CurrentUsageItem.IsConsumable
                ? payload.What.MissionWeapon
                : payload.What.MissionWeapon.AmmoWeapon;
        ItemObject missileItem = missileWeapon.Item;
        if (missileItem == null || string.IsNullOrEmpty(missileItem.StringId))
        {
            Logger.Warning("Cannot send missile {idx}: its item has no StringId", payload.What.MissileIndex);
            return;
        }

        if (missileWeapon.IsEmpty || missileWeapon.CurrentUsageIndex < 0
            || missileWeapon.CurrentUsageIndex >= missileWeapon.WeaponsCount)
        {
            Logger.Warning("Cannot send missile {idx}: item {itemId} has invalid usage {usageIndex}/{usageCount}",
                payload.What.MissileIndex, missileItem.StringId, missileWeapon.CurrentUsageIndex,
                missileWeapon.WeaponsCount);
            return;
        }

        string modifierId = missileWeapon.ItemModifier?.StringId;
        long sequence = Interlocked.Increment(ref nextShotSequence);
        localShots[payload.What.MissileIndex] = (agentInfo.AgentId, sequence);

        Logger.Debug("Sending missile sequence {sequence}, source {index}, item {itemId}, usage {usageIndex}/{usageCount}",
            sequence, payload.What.MissileIndex, missileItem.StringId, missileWeapon.CurrentUsageIndex,
            missileWeapon.WeaponsCount);
        // Vanilla reads a weapon's banner only to paint a tableau item, so arrows, bolts and javelins skip it.
        Banner banner = missileItem.IsUsingTableau ? missileWeapon.Banner : null;
        Mat3? exactOrientation = null;
        if (!orientationCodec.TryPack(payload.What.Orientation, out ulong packedOrientation))
        {
            exactOrientation = payload.What.Orientation;
            packedOrientation = 0;
        }
        network.SendAll(new NetworkAgentShoot(agentInfo.AgentId, payload.What.Position, payload.What.Direction,
            packedOrientation, exactOrientation, payload.What.HasRigidBody, missileItem.StringId, modifierId,
            banner, payload.What.BaseSpeed, payload.What.Speed, missileWeapon.CurrentUsageIndex, sequence));
    }

    private void AgentShootReceive(MessagePayload<NetworkAgentShoot> payload)
    {
        NetworkAgentShoot shot = payload.What;
        var key = (shot.AgentId, shot.ShotSequence);
        if (disposed || shot.ShotSequence == 0 || !pendingReconstructions.TryAdd(key, 0))
            return;

        pendingShots.Enqueue((shot, 0));
    }

    public void DrainPendingShots() => DrainPendingShots(DateTime.UtcNow);

    // [Game thread] Called from the mission tick.
    internal void DrainPendingShots(DateTime now)
    {
        try
        {
            RetryReceivedOutcomes(now);
            if (now >= nextOutcomePrune
                && (replayOutcomes.Count > 0 || pendingOutcomes.Count > 0 || bouncingItems.Count > 0))
            {
                nextOutcomePrune = now + OutcomePruneInterval;
                PruneOutcomes(now);
            }
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Failed to update missile outcomes");
        }

        int count = pendingShots.Count;
        for (int i = 0; i < count && pendingShots.TryDequeue(out var pending); i++)
        {
            bool retry = false;
            try
            {
                if (!disposed)
                    retry = !Reconstruct(pending.Shot);
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Failed to reconstruct missile sequence {sequence}", pending.Shot.ShotSequence);
            }

            if (retry && pending.Attempts < MaxReconstructionAttempts)
            {
                pendingShots.Enqueue((pending.Shot, pending.Attempts + 1));
                continue;
            }

            if (retry)
            {
                Logger.Warning("Dropping missile sequence {sequence}: no cosmetic shooter became available",
                    pending.Shot.ShotSequence);
            }
            CompleteReconstruction(pending.Shot);
        }
    }

    public bool IsReconstructionPending(Guid agentId, long shotSequence) =>
        !disposed && shotSequence != 0 && pendingReconstructions.ContainsKey((agentId, shotSequence));

    // A hit keeps the shot because the missile can still bounce off a shield into a world item that needs its id;
    // the engine's missile removal forgets it.
    public bool TryGetLocalShot(int missileIndex, out Guid agentId, out long shotSequence)
    {
        if (!disposed && localShots.TryGetValue(missileIndex, out var shot))
        {
            agentId = shot.AgentId;
            shotSequence = shot.ShotSequence;
            return true;
        }

        agentId = Guid.Empty;
        shotSequence = 0;
        return false;
    }

    // [Game thread] A stuck missile became a pickable world item. The shooter's client and every client that
    // replayed the shot each hold their own copy, so the shot identity names all of them with one world-item id
    // and a pickup on any client retires every copy instead of being rejected as an unknown runtime item.
    private void Handle_MissileItemDropped(MessagePayload<MissileItemDropped> payload)
    {
        MissileItemDropped dropped = payload.What;
        if (disposed || dropped.Item == null) return;

        // The missile index is finishing now, so any other entry left at it belongs to an older missile.
        bool hasLocal = localShots.TryGetValue(dropped.MissileIndex, out var localShot);
        bool hasReconstructed = reconstructedShots.TryGetValue(dropped.MissileIndex, out var reconstructedShot);
        localShots.Remove(dropped.MissileIndex);
        reconstructedShots.Remove(dropped.MissileIndex);

        // A replayed shot may fly from a stand-in shooter, so it is matched by the missile object it was replayed
        // as. That still rejects an entry left behind by an older missile at the same index.
        (Guid AgentId, long ShotSequence) shot;
        if (hasReconstructed && dropped.Missile != null && ReferenceEquals(reconstructedShot.Missile, dropped.Missile))
            shot = (reconstructedShot.AgentId, reconstructedShot.ShotSequence);
        else if (hasLocal && networkAgentRegistry.TryGetCosmeticAgentId(dropped.Shooter, out Guid shooterId)
            && localShot.AgentId == shooterId)
            shot = localShot;
        else
            return;

        messageBroker.Publish(this, new MissileItemIdentified(
            dropped.Item,
            CreateMissileItemId(shot.AgentId, shot.ShotSequence)));
    }

    // [Game thread] Each client turns its own copy of a thrown weapon stuck in a body into a pickable item when the
    // victim becomes a corpse, so the copies take the shot's id the same way a missile stuck in the ground does.
    private void Handle_MissileItemSpawnedOnCorpse(MessagePayload<MissileItemSpawnedOnCorpse> payload)
    {
        MissileItemSpawnedOnCorpse spawned = payload.What;
        if (disposed || !bodyMissileItemIds.TryGetValue(spawned.Agent, out var itemIds)
            || !itemIds.TryGetValue(spawned.AttachedWeaponIndex, out Guid worldItemId)) return;

        itemIds.Remove(spawned.AttachedWeaponIndex);
        messageBroker.Publish(this, new MissileItemIdentified(spawned.Item, worldItemId));
    }

    // Vanilla's OnAgentAddedAsCorpse spawns only attachments that can be picked up from a corpse (never arrows or
    // bolts), so only those need the shot's id.
    private void RecordBodyMissile(Agent victim, Guid worldItemId)
    {
        int index = victim.GetAttachedWeaponsCount() - 1;
        if (!victim.GetAttachedWeapon(index).Item.ItemFlags.HasAnyFlag(ItemFlags.CanBePickedUpFromCorpse)) return;

        if (!bodyMissileItemIds.TryGetValue(victim, out var itemIds))
            bodyMissileItemIds[victim] = itemIds = new Dictionary<int, Guid>();
        itemIds[index] = worldItemId;
    }

    // [Game thread] Releases the ids kept for a deleted agent, including ones a late outcome added after its corpse
    // spawn and ones for an agent that never became a corpse. Not on deregistration, which comes before the corpse spawn.
    public void ForgetDeletedAgent(Agent agent) => bodyMissileItemIds.Remove(agent);

    // [Game thread] The engine removed a missile. Hits, vanished misses and drops all end here, so whatever is
    // still kept for this index belongs to a missile that no longer exists and must not outlive it.
    private void Handle_MissileRemoved(MessagePayload<MissileRemoved> payload)
    {
        if (disposed) return;

        if (reconstructedShots.TryGetValue(payload.What.MissileIndex, out var shot)
            && replayOutcomes.TryGetValue(CreateMissileItemId(shot.AgentId, shot.ShotSequence), out var replay)
            && ReferenceEquals(replay.Missile, shot.Missile))
            replay.Missile = null;
        localShots.Remove(payload.What.MissileIndex);
        reconstructedShots.Remove(payload.What.MissileIndex);
    }

    internal static Guid CreateMissileItemId(Guid agentId, long shotSequence)
    {
        byte[] input = new byte[24];
        agentId.ToByteArray().CopyTo(input, 0);
        BitConverter.GetBytes(shotSequence).CopyTo(input, 16);
        using (var md5 = System.Security.Cryptography.MD5.Create())
            return new Guid(md5.ComputeHash(input));
    }

    public void RecordImpactHint(Guid attackerAgentId, long shotSequence, Guid victimAgentId,
        bool isMountFallback, Vec3 impactVelocity)
    {
        var key = (attackerAgentId, shotSequence);
        if (disposed || attackerAgentId == Guid.Empty || shotSequence == 0
            || !pendingReconstructions.ContainsKey(key))
        {
            return;
        }

        impactHints.TryAdd(key, new ImpactHint(victimAgentId, isMountFallback, impactVelocity));
        if (!pendingReconstructions.ContainsKey(key))
            impactHints.TryRemove(key, out _);
    }

    private void CompleteReconstruction(NetworkAgentShoot shot)
    {
        var key = (shot.AgentId, shot.ShotSequence);
        pendingReconstructions.TryRemove(key, out _);
        impactHints.TryRemove(key, out _);
    }

    private bool TryTakeImpactHint(NetworkAgentShoot shot, out ImpactHint hint) =>
        impactHints.TryRemove((shot.AgentId, shot.ShotSequence), out hint);

    private bool Reconstruct(NetworkAgentShoot shot)
    {
        Mission mission = Mission.Current;
        if (mission == null)
            return false;

        ItemObject missileItem = string.IsNullOrEmpty(shot.MissileItemId)
            ? null
            : MBObjectManager.Instance.GetObject<ItemObject>(shot.MissileItemId);
        if (missileItem == null)
        {
            Logger.Warning("Cannot reconstruct missile sequence {sequence}: item {itemId} was not found",
                shot.ShotSequence, shot.MissileItemId);
            return true;
        }

        ItemModifier modifier = string.IsNullOrEmpty(shot.ItemModifierId)
            ? null
            : MBObjectManager.Instance.GetObject<ItemModifier>(shot.ItemModifierId);
        MissionWeapon missileWeapon = new MissionWeapon(missileItem, modifier, shot.Banner);
        if (missileWeapon.IsEmpty || shot.CurrentUsageIndex < 0
            || shot.CurrentUsageIndex >= missileWeapon.WeaponsCount)
        {
            Logger.Warning("Cannot reconstruct missile sequence {sequence}: item {itemId} has invalid usage {usageIndex}/{usageCount}",
                shot.ShotSequence, shot.MissileItemId, shot.CurrentUsageIndex, missileWeapon.WeaponsCount);
            return true;
        }

        missileWeapon.CurrentUsageIndex = shot.CurrentUsageIndex;
        missileWeapon.Amount = 1;

        Guid worldItemId = CreateMissileItemId(shot.AgentId, shot.ShotSequence);
        if (completedOutcomes.Contains(worldItemId)) return true;
        if (!TryTrackOutcome(worldItemId, missileWeapon, out var outcome))
        {
            Logger.Warning("Dropping missile replay: {Count} shots are unresolved", replayOutcomes.Count);
            return true;
        }
        if (outcome.Message != null)
        {
            if (outcome.Expires <= DateTime.UtcNow) return true;
            if (!TryApplyOutcome(outcome.Message, outcome)) return false;
            replayOutcomes.Remove(worldItemId);
        }
        if (outcome.Applied) return true;

        Agent agent = null;
        if (networkAgentRegistry.TryGetAgentInfo(shot.AgentId, out var info)
            && info.Agent != null && info.Agent.Mission == mission && info.Agent.IsActive()
            && !networkAgentRegistry.IsLocallyControlled(info.Agent))
            agent = info.Agent;
        else if (BattleSpawnGate.IsCoopBattleActive)
            agent = FindStandInShooter(mission);

        if (agent == null) return false;

        ImpactHint hint = default;
        Vec3 impactTarget = default;
        bool fastForward = TryTakeImpactHint(shot, out hint)
            && TryResolveImpactTarget(hint, mission, out impactTarget);
        Mat3 launchOrientation = shot.ExactOrientation ?? orientationCodec.Unpack(shot.PackedOrientation);
        MissileReplayPlan replay = MissileReplayPlanner.Plan(shot.Position, shot.Velocity, launchOrientation,
            shot.Speed, fastForward, impactTarget, hint.ImpactVelocity);
        if (replay.IsFastForwarded)
        {
            Logger.Debug("Fast-forwarding missile sequence {sequence} to a {durationMs:0}ms segment aimed at the current victim position",
                shot.ShotSequence, replay.RemainingFlightSeconds * 1000f);
        }

        Vec3 position = replay.Position;
        Vec3 direction = replay.Direction;
        Mat3 orientation = replay.Orientation;
        float baseSpeed = IsUsableSpeed(shot.BaseSpeed) ? shot.BaseSpeed : replay.Speed;
        WeaponData weaponData = missileWeapon.GetWeaponData(true);
        int index;
        GameEntity missileEntity;
        try
        {
            if (missileWeapon.WeaponsCount == 1)
            {
                WeaponStatsData stats = missileWeapon.GetWeaponStatsDataForUsage(0);
                index = mission.AddMissileSingleUsageAux(-1, false, agent, in weaponData, in stats, 0f,
                    ref position, ref direction, ref orientation, baseSpeed, replay.Speed, shot.HasRigidBody,
                    WeakGameEntity.Invalid, false, out missileEntity);
            }
            else
            {
                WeaponStatsData[] stats = missileWeapon.GetWeaponStatsData();
                index = mission.AddMissileAux(-1, false, agent, in weaponData, stats, 0f,
                    ref position, ref direction, ref orientation, baseSpeed, replay.Speed, shot.HasRigidBody,
                    WeakGameEntity.Invalid, false, out missileEntity);
            }
        }
        finally
        {
            weaponData.DeinitializeManagedPointers();
        }

        if (index < 0 || missileEntity == null || !missileEntity.WeakEntity.IsValid)
        {
            Logger.Warning("Cannot reconstruct missile sequence {sequence}: native add returned no entity",
                shot.ShotSequence);
            return true;
        }

        Mission.Missile missile = new Mission.Missile(mission, index, missileEntity, agent, missileWeapon, null);
        mission._missilesList.Add(missile);
        mission._missilesDictionary[index] = missile;
        reconstructedShots[index] = (missile, shot.AgentId, shot.ShotSequence);
        outcome.Missile = missile;

        Logger.Debug("Reconstructed missile sequence {sequence} as local {localIndex}", shot.ShotSequence, index);
        messageBroker.Publish(this, new MissileReconstructed(
            shot.AgentId,
            shot.ShotSequence,
            shot.MissileItemId,
            position,
            replay.Speed,
            replay.RemainingFlightSeconds));
        return true;
    }

    private bool TryResolveImpactTarget(ImpactHint hint, Mission mission, out Vec3 target)
    {
        if (networkAgentRegistry.TryGetAgentInfo(hint.VictimAgentId, out var info))
        {
            Agent victim = hint.IsMountFallback ? info.Agent?.MountAgent : info.Agent;
            if (victim != null && victim.Mission == mission && victim.IsActive())
            {
                target = victim.GetChestGlobalPosition();
                return MissileReplayPlanner.IsFinite(target);
            }
        }

        target = default;
        return false;
    }

    private static Agent FindStandInShooter(Mission mission)
    {
        foreach (Agent candidate in mission.Agents)
        {
            if (candidate.IsHuman && candidate.IsActive() && candidate.Controller == AgentControllerType.None)
                return candidate;
        }

        return null;
    }

    private static bool IsUsableSpeed(float value) =>
        !float.IsNaN(value) && !float.IsInfinity(value) && value > 0f;

    private static long CreateShotSequenceSeed() =>
        BitConverter.ToInt64(Guid.NewGuid().ToByteArray(), 0) & long.MaxValue;
}
