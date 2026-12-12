using Common;
using Common.Tests.Utils;
using GameInterface.Services.MapEvents;
using HarmonyLib;
using Missions;
using Missions.Battles;
using Missions.Messages;
using Moq;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Serialization;
using TaleWorlds.DotNet;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Xunit;

namespace Coop.Tests.Missions.Battles;

[Collection("Mission.Current")]
public class SiegeGateDestroyedReplayTests : IDisposable
{
    private const int GateId = 44;
    private const int DestroyedStateIndex = 2;
    private const float MaxHitPoints = 450f;

    private static readonly MethodInfo ApplySnapshotMethod =
        AccessTools.Method(typeof(SiegeMachineStateReplicator), "Apply");

    private static int destroyedReplays;
    private static Agent replayAgent;
    private static ScriptComponentBehavior replayAttacker;
    private static int replayDamage;
    private static int hitAnimations;
    private static readonly List<(GameEntity Wall, bool Visible)> WallVisibility = new();

    private readonly Harmony harmony = new("coop.tests.siege-gate-destroyed-replay");

    public SiegeGateDestroyedReplayTests()
    {
        destroyedReplays = 0;
        replayAgent = null;
        replayAttacker = null;
        replayDamage = -1;
        hitAnimations = 0;
        Stub(AccessTools.Method(typeof(ScriptComponentBehavior), "CacheEditableFieldsForAllScriptComponents"), nameof(Skip));
        Stub(AccessTools.Method(typeof(CastleGate), "OnDestroyed"), nameof(RecordDestroyedReplay));
        Stub(AccessTools.Method(typeof(DestructableComponent), nameof(DestructableComponent.SetDestructionLevel)),
            nameof(RecordDestructionLevel));
        Stub(AccessTools.Method(typeof(SynchedMissionObject), nameof(SynchedMissionObject.SetAnimationAtChannelSynched),
            new[] { typeof(string), typeof(int), typeof(float) }), nameof(RecordHitAnimation));
        Stub(AccessTools.Method(typeof(DestructableComponent), nameof(DestructableComponent.BurstHeavyHitParticles)), nameof(Skip));
        Stub(AccessTools.Method(typeof(SoundEvent), nameof(SoundEvent.GetEventIdFromString)), nameof(NoSound));
        Stub(AccessTools.PropertyGetter(typeof(WeakGameEntity), nameof(WeakGameEntity.GlobalPosition)), nameof(Origin));
        Stub(AccessTools.Method(typeof(Mission), nameof(Mission.MakeSound),
            new[] { typeof(int), typeof(Vec3), typeof(bool), typeof(bool), typeof(int), typeof(int) }), nameof(Skip));
        Stub(AccessTools.Method(typeof(UsableMachine), nameof(UsableMachine.Disable)), nameof(Skip));
    }

    public void Dispose()
    {
        harmony.UnpatchAll(harmony.Id);
        WallVisibility.Clear();
    }

    [Fact]
    public void PeerSnapshot_FirstDestroyedTransition_ReplaysCastleGateOnDestroyedOnce()
    {
        var gate = CreateGate(MaxHitPoints);

        ApplySnapshot(gate, 0f, DestroyedStateIndex);

        Assert.Equal(DestroyedStateIndex, (int)AccessTools.Field(typeof(DestructableComponent), "_currentStateIndex")
            .GetValue(gate.DestructionComponent));
        Assert.Equal(1, destroyedReplays);
        Assert.Null(replayAgent);
        Assert.Null(replayAttacker);
        Assert.Equal(0, replayDamage);

        ApplySnapshot(gate, 0f, DestroyedStateIndex);
        Assert.Equal(1, destroyedReplays);
    }

    [Theory]
    [InlineData(0f, 0f)]
    [InlineData(MaxHitPoints, 120f)]
    public void PeerSnapshot_WithoutDestroyedTransition_DoesNotReplay(float localHitPoints, float snapshotHitPoints)
    {
        var gate = CreateGate(localHitPoints);

        ApplySnapshot(gate, snapshotHitPoints, snapshotHitPoints > 0f ? 0 : DestroyedStateIndex);

        Assert.Equal(0, destroyedReplays);
    }

    [Fact]
    public void PeerSnapshot_UpwardResendThenDestroyedAgain_ReplaysAgain()
    {
        var gate = CreateGate(0f);

        ApplySnapshot(gate, MaxHitPoints, 0);
        Assert.Equal(0, destroyedReplays);

        ApplySnapshot(gate, 0f, DestroyedStateIndex);
        Assert.Equal(1, destroyedReplays);
    }

    [Fact]
    public void PeerSnapshot_DestroyedWhileOpen_ReplaysOnce()
    {
        var gate = CreateGate(MaxHitPoints, CastleGate.GateState.Open);

        ApplySnapshot(gate, 0f, DestroyedStateIndex, (int)CastleGate.GateState.Open);

        Assert.Equal(1, destroyedReplays);
    }

    [Fact]
    public void CosmeticGateHit_OnDestroyedGate_DoesNotAnimateDoorOrPlank()
    {
        using var mission = new MissionCurrentScope();
        AddToMission(mission, CreateGate(0f, withDoorSkeleton: true));

        bool applied = new SiegeGateHitApplier().TryApply(CosmeticHit(), applyDamage: false);

        Assert.Equal(0, hitAnimations);
        Assert.True(applied);
    }

    [Fact]
    public void CosmeticGateHit_WithoutDoorSkeleton_DoesNotAnimate()
    {
        using var mission = new MissionCurrentScope();
        AddToMission(mission, CreateGate(MaxHitPoints, withDoorSkeleton: false));

        bool applied = new SiegeGateHitApplier().TryApply(CosmeticHit(), applyDamage: false);

        Assert.Equal(0, hitAnimations);
        Assert.True(applied);
    }

    [Fact]
    public void CosmeticGateHit_OnStandingGate_AnimatesDoorAndPlank()
    {
        using var mission = new MissionCurrentScope();
        AddToMission(mission, CreateGate(MaxHitPoints, withDoorSkeleton: true));

        bool applied = new SiegeGateHitApplier().TryApply(CosmeticHit(), applyDamage: false);

        Assert.Equal(2, hitAnimations);
        Assert.True(applied);
    }

    [Fact]
    public void TowerSnapshotsWhileLoading_OpenWithTheDestroyedBattlementVisible()
    {
        using var mission = new MissionCurrentScope().AsSiegeBattle();
        mission.SetState(Mission.State.Initializing);
        using var broker = new TestMessageBroker();
        var session = new Mock<IBattleSession>();
        session.SetupGet(s => s.HostEpoch).Returns(1);
        session.Setup(s => s.IsHostController("host")).Returns(true);
        using var replicator = new SiegeMachineStateReplicator(Mock.Of<IBattleNetwork>(), broker, session.Object,
            Mock.Of<INetworkAgentRegistry>(), new HostEpochPolicy(), Mock.Of<IRangedSiegeWeaponPresentation>(),
            Mock.Of<ISiegeLadderPresentation>());
        Stub(AccessTools.Method(typeof(SiegeTower), "OnSiegeTowerGateStateChange"), nameof(Skip));
        Stub(AccessTools.Method(typeof(GameEntity), nameof(GameEntity.SetVisibilityExcludeParents)), nameof(RecordWallVisibility));

#pragma warning disable SYSLIB0050
        var tower = (SiegeTower)FormatterServices.GetUninitializedObject(typeof(SiegeTower));
#pragma warning restore SYSLIB0050
        const int towerId = 72;
        AccessTools.Property(typeof(MissionObject), nameof(MissionObject.Id)).SetValue(tower, new MissionObjectId(towerId, false));
        var intactWall = CreateNativeObject<GameEntity>();
        var destroyedWall = CreateNativeObject<GameEntity>();
        var pointer = AccessTools.Property(typeof(NativeObject), nameof(NativeObject.Pointer));
        pointer.SetValue(intactWall, new UIntPtr(1u));
        pointer.SetValue(destroyedWall, new UIntPtr(2u));
        AccessTools.Field(typeof(SiegeTower), "_nonDestroyedWallEntity").SetValue(tower, intactWall);
        AccessTools.Field(typeof(SiegeTower), "_destroyedWallEntity").SetValue(tower, destroyedWall);
        AddToMission(mission, tower);

        bool previousKnown = SiegeMissionAuthorityGate.IsAuthorityKnown;
        SiegeMissionAuthorityGate.IsAuthorityKnown = false;
        try
        {
            broker.Publish(this, Snapshot(SiegeTower.GateState.GateFallingWallDestroyed));
            broker.Publish(this, Snapshot(SiegeTower.GateState.Open));
            GameThread.Run(() => { }, blocking: true);
            Assert.Equal(SiegeTower.GateState.Closed, tower.State);
            Assert.Empty(WallVisibility);

            mission.SetState(Mission.State.Continuing);
            GameThread.Run(() => replicator.Tick(0.25f), blocking: true);

            Assert.Equal(SiegeTower.GateState.Open, tower.State);
            Assert.Equal(new[] { (intactWall, false), (destroyedWall, true) }, WallVisibility);
        }
        finally
        {
            SiegeMissionAuthorityGate.IsAuthorityKnown = previousKnown;
            SiegeMissionAuthorityGate.ResetClaimedMachines();
        }

        NetworkSiegeMachineState Snapshot(SiegeTower.GateState state) => new(towerId, -1f, -1, (int)state,
            -1, -1f, false, -1, -1000f, -1000f, hostEpoch: 1, senderControllerId: "host");
    }

    private static bool RecordWallVisibility(GameEntity __instance, bool visible)
    {
        WallVisibility.Add((__instance, visible));
        return false;
    }

    private static CastleGate CreateGate(
        float hitPoints,
        CastleGate.GateState state = CastleGate.GateState.Closed,
        bool withDoorSkeleton = true)
    {
#pragma warning disable SYSLIB0050
        var gate = (CastleGate)FormatterServices.GetUninitializedObject(typeof(CastleGate));
        var destruction = (DestructableComponent)FormatterServices.GetUninitializedObject(typeof(DestructableComponent));
        var door = (SynchedMissionObject)FormatterServices.GetUninitializedObject(typeof(SynchedMissionObject));
        var plank = (SynchedMissionObject)FormatterServices.GetUninitializedObject(typeof(SynchedMissionObject));
#pragma warning restore SYSLIB0050
        AccessTools.Property(typeof(MissionObject), "Id").SetValue(gate, new MissionObjectId(GateId, false));
        AccessTools.Field(typeof(UsableMachine), "<DestructionComponent>k__BackingField").SetValue(gate, destruction);
        AccessTools.Field(typeof(DestructableComponent), "_hitPoint").SetValue(destruction, hitPoints);
        destruction.MaxHitPoint = MaxHitPoints;
        AccessTools.Field(typeof(CastleGate), "<State>k__BackingField").SetValue(gate, state);
        AccessTools.Field(typeof(CastleGate), "_door").SetValue(gate, door);
        AccessTools.Field(typeof(CastleGate), "_plank").SetValue(gate, plank);
        AccessTools.Field(typeof(CastleGate), "_doorSkeleton").SetValue(gate, withDoorSkeleton ? CreateNativeObject<Skeleton>() : null);
        return gate;
    }

    private static T CreateNativeObject<T>() where T : NativeObject
    {
        // The native base type initializer reads the engine class table, which the bridge reports as empty.
        var managed = AccessTools.Field(AccessTools.TypeByName("TaleWorlds.DotNet.LibraryApplicationInterface"), "IManaged");
        object original = managed.GetValue(null);
        managed.SetValue(null, typeof(DispatchProxy).GetMethod(nameof(DispatchProxy.Create), Type.EmptyTypes)
            .MakeGenericMethod(managed.FieldType, typeof(EmptyEngineClassTable))
            .Invoke(null, null));
        try
        {
#pragma warning disable SYSLIB0050
            var instance = (T)FormatterServices.GetUninitializedObject(typeof(T));
#pragma warning restore SYSLIB0050
            GC.SuppressFinalize(instance);
            return instance;
        }
        finally
        {
            managed.SetValue(null, original);
        }
    }

    private static void ApplySnapshot(CastleGate gate, float hitPoints, int destructionState, int gateState = -1)
    {
        var state = new NetworkSiegeMachineState(GateId, hitPoints, destructionState, gateState, -1, -1f,
            false, -1, -1000f, -1000f, hostEpoch: 1, senderControllerId: "host");
        ApplySnapshotMethod.Invoke(null, new object[] { gate, state });
    }

    private static NetworkGateHit CosmeticHit() => new NetworkGateHit(GateId, 15, 350, "ram-owner", 1, 0);

    private static void AddToMission(MissionCurrentScope mission, MissionObject machine) =>
        ((MBList<MissionObject>)AccessTools.Field(typeof(Mission), "_missionObjects").GetValue(mission.Instance)).Add(machine);

    private void Stub(MethodBase method, string prefix) =>
        harmony.Patch(method, prefix: new HarmonyMethod(AccessTools.Method(typeof(SiegeGateDestroyedReplayTests), prefix)));

    private static bool Skip() => false;

    private static bool NoSound(ref int __result)
    {
        __result = 0;
        return false;
    }

    private static bool Origin(ref Vec3 __result)
    {
        __result = Vec3.Zero;
        return false;
    }

    private static bool RecordDestroyedReplay(Agent destroyerAgent, ScriptComponentBehavior attackerScriptComponentBehavior,
        int inflictedDamage)
    {
        destroyedReplays++;
        replayAgent = destroyerAgent;
        replayAttacker = attackerScriptComponentBehavior;
        replayDamage = inflictedDamage;
        return false;
    }

    private static bool RecordDestructionLevel(DestructableComponent __instance, int state)
    {
        AccessTools.Field(typeof(DestructableComponent), "_currentStateIndex").SetValue(__instance, state);
        return false;
    }

    private static bool RecordHitAnimation()
    {
        hitAnimations++;
        return false;
    }

    public class EmptyEngineClassTable : DispatchProxy
    {
        protected override object Invoke(MethodInfo targetMethod, object[] args)
        {
            if (targetMethod.Name == "GetClassTypeDefinitionCount") return 0;
            throw new InvalidOperationException("Unexpected native call: " + targetMethod.Name);
        }
    }
}
