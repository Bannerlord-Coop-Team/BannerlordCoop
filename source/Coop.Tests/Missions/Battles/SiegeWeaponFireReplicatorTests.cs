using Common;
using Common.Messaging;
using Coop.Api.Messaging;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Patches;
using HarmonyLib;
using Missions;
using Missions.Battles;
using Missions.Messages;
using Moq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using TaleWorlds.Core;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.ObjectSystem;
using Xunit;

namespace Coop.Tests.Missions.Battles;

[Collection("Mission.Current")]
public class SiegeWeaponFireReplicatorTests
{
    private static readonly UIntPtr HostGateEntityPointer = new(5268);
    private static readonly UIntPtr PeerGateEntityPointer = new(5269);

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    public void NetworkGateHit_AppliesDamageOnlyOnTheHostForARemoteRam(
        bool isLocalHost,
        bool ramSimulatedLocally,
        bool expected)
    {
        bool result = SiegeWeaponFireReplicator.ShouldApplyHostGateDamage(isLocalHost, ramSimulatedLocally);

        Assert.Equal(expected, result);
    }

    [Fact]
    public void SiegeMachineEvents_AcceptOnlyTheCurrentAuthorityTuple()
    {
        Assert.True(SiegeWeaponFireReplicator.IsCurrentMachineAuthority(
            "owner-b", 7, 3, "owner-b", 7, 3));
        Assert.False(SiegeWeaponFireReplicator.IsCurrentMachineAuthority(
            "owner-a", 7, 2, "owner-b", 7, 3));
        Assert.False(SiegeWeaponFireReplicator.IsCurrentMachineAuthority(
            "owner-b", 6, 3, "owner-b", 7, 3));
    }

    [Fact]
    public void SiegeMachineEvents_ClassifyFutureAndConflictingAuthorityTuples()
    {
        Assert.Equal(1, SiegeWeaponFireReplicator.CompareMachineAuthority(
            "owner-b", 7, 4, "owner-b", 7, 3));
        Assert.Equal(-1, SiegeWeaponFireReplicator.CompareMachineAuthority(
            "owner-a", 7, 2, "owner-b", 7, 3));
        Assert.Equal(2, SiegeWeaponFireReplicator.CompareMachineAuthority(
            "owner-a", 7, 3, "owner-b", 7, 3));
    }

    [Fact]
    public void FutureFire_IsBufferedUntilAuthorityChange_AndStaleOrConflictingFireIsDroppedWithoutLosingCurrentFire()
    {
        const int machineId = 42;
        using var missionScope = new MissionCurrentScope();
        SiegeMissionAuthorityGate.ResetClaimedMachines();

        var broker = new Mock<IMessageBroker>();
        Action<MessagePayload<NetworkSiegeWeaponFired>> receive = null;
        broker.Setup(b => b.Subscribe(
                It.IsAny<Action<MessagePayload<NetworkSiegeWeaponFired>>>()))
            .Callback<Action<MessagePayload<NetworkSiegeWeaponFired>>>(handler => receive = handler);

        var machineState = new Mock<ISiegeMachineStateReplicator>();
        ConfigureAuthority(machineState, "owner-a", 7, 3);
        using var sut = new SiegeWeaponFireReplicator(
            Mock.Of<IBattleNetwork>(),
            broker.Object,
            Mock.Of<INetworkAgentRegistry>(),
            Mock.Of<IBattleSession>(),
            machineState.Object, Mock.Of<ISiegeGateHitApplier>(), new HostEpochPolicy(), Mock.Of<IRangedSiegeWeaponPresentation>());

        Assert.NotNull(receive);
        var future = Fire(machineId, "owner-a", 7, 4);
        receive(new MessagePayload<NetworkSiegeWeaponFired>(this, future));
        DrainGameThread();
        Assert.Equal(1, PendingFireCount(sut));

        ConfigureAuthority(machineState, "owner-a", 7, 4);
        machineState.Raise(state => state.AuthorityChanged += null, machineId);
        DrainGameThread();
        Assert.Equal(1, PendingFireCount(sut));

        receive(new MessagePayload<NetworkSiegeWeaponFired>(this, Fire(machineId, "owner-a", 7, 3)));
        DrainGameThread();
        receive(new MessagePayload<NetworkSiegeWeaponFired>(this, Fire(machineId, "owner-b", 7, 4)));
        DrainGameThread();
        sut.Tick(0f);
        DrainGameThread();
        Assert.Equal(1, PendingFireCount(sut));
    }

    [Fact]
    public void FireBeforeFirstAuthorityAssignment_RemainsBufferedUntilAssignmentAndDropsAfterHandback()
    {
        const int machineId = 42;
        using var missionScope = new MissionCurrentScope();
        SiegeMissionAuthorityGate.ResetClaimedMachines();
        var broker = new Mock<IMessageBroker>();
        Action<MessagePayload<NetworkSiegeWeaponFired>> receive = null;
        broker.Setup(b => b.Subscribe(It.IsAny<Action<MessagePayload<NetworkSiegeWeaponFired>>>()))
            .Callback<Action<MessagePayload<NetworkSiegeWeaponFired>>>(handler => receive = handler);
        var machineState = new Mock<ISiegeMachineStateReplicator>();
        Assert.False(machineState.Object.TryGetMachineAuthority(machineId, out _, out _, out _));
        using var sut = new SiegeWeaponFireReplicator(Mock.Of<IBattleNetwork>(), broker.Object,
            Mock.Of<INetworkAgentRegistry>(), Mock.Of<IBattleSession>(), machineState.Object,
            Mock.Of<ISiegeGateHitApplier>(), new HostEpochPolicy(), Mock.Of<IRangedSiegeWeaponPresentation>());

        Assert.NotNull(receive);
        receive(new MessagePayload<NetworkSiegeWeaponFired>(this, Fire(machineId, "owner-a", 7, 3)));
        DrainGameThread();
        Assert.Equal(1, PendingFireCount(sut));
        sut.Tick(0f);
        DrainGameThread();
        Assert.Equal(1, PendingFireCount(sut));

        ConfigureAuthority(machineState, "owner-a", 7, 3);
        machineState.Raise(state => state.AuthorityChanged += null, machineId);
        DrainGameThread();
        // Registration is still absent, so the now-current fire must remain queued.
        Assert.Equal(1, PendingFireCount(sut));

        ConfigureAuthority(machineState, "owner-b", 7, 4);
        machineState.Raise(state => state.AuthorityChanged += null, machineId);
        DrainGameThread();
        Assert.Equal(0, PendingFireCount(sut));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void SharedHostEpoch_DropsOldFireAndGateHitsDespiteMatchingMachineAuthority(
        bool gateHit, bool bufferedBeforeMigration)
    {
        using var mission = new MissionCurrentScope();
        bool previousHost = SiegeMissionAuthorityGate.IsLocalAuthority;
        SiegeMissionAuthorityGate.IsLocalAuthority = false;
        SiegeMissionAuthorityGate.ResetClaimedMachines();
        try
        {
            var broker = new Mock<IMessageBroker>();
            Action<MessagePayload<NetworkSiegeWeaponFired>> receiveFire = null;
            Action<MessagePayload<NetworkGateHit>> receiveGateHit = null;
            broker.Setup(x => x.Subscribe(It.IsAny<Action<MessagePayload<NetworkSiegeWeaponFired>>>()))
                .Callback<Action<MessagePayload<NetworkSiegeWeaponFired>>>(handler => receiveFire = handler);
            broker.Setup(x => x.Subscribe(It.IsAny<Action<MessagePayload<NetworkGateHit>>>()))
                .Callback<Action<MessagePayload<NetworkGateHit>>>(handler => receiveGateHit = handler);
            var state = new Mock<ISiegeMachineStateReplicator>();
            ConfigureAuthority(state, "remote", 7, 3);
            var session = new Mock<IBattleSession>();
            session.SetupGet(x => x.HostEpoch).Returns(7);
            session.SetupGet(x => x.IsLocalHost).Returns(true);
            var applier = new Mock<ISiegeGateHitApplier>();
            var policy = new HostEpochPolicy();
            using var sut = new SiegeWeaponFireReplicator(Mock.Of<IBattleNetwork>(), broker.Object,
                Mock.Of<INetworkAgentRegistry>(), session.Object, state.Object, applier.Object, policy, Mock.Of<IRangedSiegeWeaponPresentation>());
            void Receive(int epoch)
            {
                if (gateHit)
                    receiveGateHit(new MessagePayload<NetworkGateHit>(this,
                        new NetworkGateHit(44, 42, 250, "remote", epoch, 3)));
                else
                    receiveFire(new MessagePayload<NetworkSiegeWeaponFired>(this, Fire(42, "remote", epoch, 3)));
                DrainGameThread();
            }

            if (bufferedBeforeMigration)
            {
                Receive(7);
                Assert.Equal(1, PendingFireCount(sut) + PendingGateHitCount(sut));
            }
            // Another siege receiver accepts the new epoch before this machine's tuple catches up.
            Assert.False(policy.IsStale(8, session.Object.HostEpoch));
            applier.Invocations.Clear();
            sut.Tick(0f);
            DrainGameThread();
            Receive(7);
            Assert.Equal(0, PendingFireCount(sut) + PendingGateHitCount(sut));
            applier.Verify(x => x.TryApply(It.IsAny<NetworkGateHit>(), It.IsAny<bool>()), Times.Never);

            ConfigureAuthority(state, "remote", 8, 3);
            Receive(8);
            Assert.Equal(1, PendingFireCount(sut) + PendingGateHitCount(sut));
        }
        finally
        {
            SiegeMissionAuthorityGate.IsLocalAuthority = previousHost;
            SiegeMissionAuthorityGate.ResetClaimedMachines();
        }
    }

    private static Func<RangedSiegeWeapon, NetworkSiegeWeaponFired, bool> projectileReplay;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BufferedFire_AppliesOnceAfterRegistration_AndNeverRetriesReplayFailure(bool throwsAfterReplay)
    {
        using var mission = new MissionCurrentScope();
        var harmony = new Harmony("coop.tests.buffered-siege-fire");
        bool previousHost = SiegeMissionAuthorityGate.IsLocalAuthority;
        SiegeMissionAuthorityGate.IsLocalAuthority = false;
        SiegeMissionAuthorityGate.ResetClaimedMachines();
        try
        {
            harmony.Patch(AccessTools.Method(typeof(ScriptComponentBehavior), "CacheEditableFieldsForAllScriptComponents"),
                prefix: new HarmonyMethod(AccessTools.Method(typeof(SiegeWeaponFireReplicatorTests), nameof(SkipScriptComponentCache))));
#pragma warning disable SYSLIB0050
            var weapon = (Ballista)FormatterServices.GetUninitializedObject(typeof(Ballista));
#pragma warning restore SYSLIB0050
            int machineId = weapon.Id.Id;
            int replays = 0;
            projectileReplay = (actualWeapon, message) =>
            {
                Assert.Same(weapon, actualWeapon);
                Assert.Equal(machineId, message.MachineId);
                replays++;
                if (throwsAfterReplay) throw new InvalidOperationException("after projectile replay");
                return true;
            };
            harmony.Patch(AccessTools.Method(typeof(SiegeWeaponFireReplicator), "TrySpawnProjectile"),
                prefix: new HarmonyMethod(AccessTools.Method(typeof(SiegeWeaponFireReplicatorTests), nameof(ReplayProjectile))));
            var broker = new Mock<IMessageBroker>();
            Action<MessagePayload<NetworkSiegeWeaponFired>> receive = null;
            broker.Setup(b => b.Subscribe(It.IsAny<Action<MessagePayload<NetworkSiegeWeaponFired>>>()))
                .Callback<Action<MessagePayload<NetworkSiegeWeaponFired>>>(handler => receive = handler);
            var state = new Mock<ISiegeMachineStateReplicator>();
            ConfigureAuthority(state, "remote", 7, 3);
            using var sut = new SiegeWeaponFireReplicator(Mock.Of<IBattleNetwork>(), broker.Object,
                Mock.Of<INetworkAgentRegistry>(), Mock.Of<IBattleSession>(), state.Object,
                Mock.Of<ISiegeGateHitApplier>(), new HostEpochPolicy(), Mock.Of<IRangedSiegeWeaponPresentation>());

            receive(new MessagePayload<NetworkSiegeWeaponFired>(this, Fire(machineId, "remote", 7, 4)));
            DrainGameThread();
            Assert.Equal(1, PendingFireCount(sut));
            ConfigureAuthority(state, "remote", 7, 4);
            state.Raise(x => x.AuthorityChanged += null, machineId);
            DrainGameThread();
            sut.Tick(0f);
            DrainGameThread();
            Assert.Equal(0, replays);
            Assert.Equal(1, PendingFireCount(sut));

            var objects = (MBList<MissionObject>)AccessTools.Field(typeof(Mission), "_missionObjects").GetValue(mission.Instance);
            objects.Add(weapon);
            sut.Tick(0f);
            DrainGameThread();
            Assert.Equal(1, replays);
            Assert.Equal(0, PendingFireCount(sut));
            sut.Tick(0f);
            state.Raise(x => x.AuthorityChanged += null, machineId);
            DrainGameThread();
            Assert.Equal(1, replays);
            Assert.Equal(0, PendingFireCount(sut));
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            projectileReplay = null;
            SiegeMissionAuthorityGate.IsLocalAuthority = previousHost;
            SiegeMissionAuthorityGate.ResetClaimedMachines();
        }
    }

    private static bool SkipScriptComponentCache() => false;

    private static bool ReplayProjectile(RangedSiegeWeapon weapon, NetworkSiegeWeaponFired msg, ref bool __result)
    {
        __result = projectileReplay(weapon, msg);
        return false;
    }

    [Fact]
    public void LocallySimulatedRam_PublishesOneGateHit()
    {
        var harmony = new Harmony("coop.tests.ram-gate-hit");
        bool wasEnabled = BattleSpawnConfig.Enabled;
        bool wasLocalAuthority = SiegeMissionAuthorityGate.IsLocalAuthority;
        var hits = new List<GateHitByRam>();
        void Capture(MessagePayload<GateHitByRam> payload) => hits.Add(payload.What);

        BattleSpawnConfig.Enabled = true;
        BattleSpawnGate.BeginBattle("ram-gate-hit");
        SiegeMissionAuthorityGate.IsLocalAuthority = false;
        SiegeMissionAuthorityGate.SetClaimedMachines(new HashSet<int> { 42 }, new HashSet<int>());
        MessageBroker.Instance.Subscribe<GateHitByRam>(Capture);
        try
        {
            PatchGateEngineCalls(harmony);
            harmony.CreateClassProcessor(typeof(CastleGateHitCapturePatch)).Patch();
#pragma warning disable SYSLIB0050
            var gate = (CastleGate)FormatterServices.GetUninitializedObject(typeof(CastleGate));
            var ram = (BatteringRam)FormatterServices.GetUninitializedObject(typeof(BatteringRam));
#pragma warning restore SYSLIB0050
            AccessTools.Property(typeof(MissionObject), nameof(MissionObject.Id)).SetValue(ram, new MissionObjectId(42, false));
            AccessTools.Method(typeof(CastleGate), "OnHitTaken").Invoke(gate,
                new object[] { null, null, default(MissionWeapon), ram, 150 });

            var hit = Assert.Single(hits);
            Assert.Same(gate, hit.Gate);
            Assert.Same(ram, hit.Ram);
            Assert.Equal(150, hit.Damage);
        }
        finally
        {
            MessageBroker.Instance.Unsubscribe<GateHitByRam>(Capture);
            harmony.UnpatchAll(harmony.Id);
            SiegeMissionAuthorityGate.ResetClaimedMachines();
            SiegeMissionAuthorityGate.IsLocalAuthority = wasLocalAuthority;
            BattleSpawnGate.EndBattle();
            BattleSpawnConfig.Enabled = wasEnabled;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MeleeGateHit_AppliesOnceOnTheBattleHost_AndPuppetSwingsDoNotDamageTheLocalGate(bool hitBeforeHostAssignment)
    {
        const int gateId = 44;
        const int damage = 35;
        const float initialHitPoints = 100f;
        const int hostEpoch = 7;
        const string hostId = "host";
        using var mission = new MissionCurrentScope().AsSiegeBattle();
        using var hostBroker = new MessageBroker();
        var network = new Mock<IBattleNetwork>();
        var peer = new Mock<IBattleSession>();
        peer.SetupGet(x => x.OwnControllerId).Returns("peer");
        peer.SetupGet(x => x.HostControllerId).Returns(hostId);
        peer.SetupGet(x => x.HostEpoch).Returns(hostEpoch);
        var host = new Mock<IBattleSession>();
        host.SetupGet(x => x.OwnControllerId).Returns(hostId);
        bool promoted = !hitBeforeHostAssignment;
        host.SetupGet(x => x.IsLocalHost).Returns(() => promoted);
        host.SetupGet(x => x.HostEpoch).Returns(() => promoted ? hostEpoch : hostEpoch - 1);
        var registry = new Mock<INetworkAgentRegistry>();
        var machineState = new Mock<ISiegeMachineStateReplicator>();
        using var sender = new SiegeWeaponFireReplicator(network.Object, MessageBroker.Instance, registry.Object,
            peer.Object, machineState.Object, new SiegeGateHitApplier(), new HostEpochPolicy(),
            Mock.Of<IRangedSiegeWeaponPresentation>());
        using var receiver = new SiegeWeaponFireReplicator(Mock.Of<IBattleNetwork>(), hostBroker,
            Mock.Of<INetworkAgentRegistry>(), host.Object, machineState.Object, new SiegeGateHitApplier(), new HostEpochPolicy(),
            Mock.Of<IRangedSiegeWeaponPresentation>());
        network.Setup(x => x.Send(hostId, It.IsAny<IMessage>())).Callback<string, IMessage>((_, message) =>
        {
            var hit = ProtoBuf.Serializer.DeepClone(Assert.IsType<NetworkGateWeaponHit>(message));
            Assert.Equal("gate-test-axe", hit.WeaponItemId);
            Assert.Equal(1, hit.WeaponUsageIndex);
            hostBroker.Publish(this, hit);
        });

        var harmony = new Harmony("coop.tests.melee-gate-hit");
        bool wasEnabled = BattleSpawnConfig.Enabled;
        bool wasLocalAuthority = SiegeMissionAuthorityGate.IsLocalAuthority;
        var previousObjectManager = MBObjectManager.Instance;
        IntPtr controllers = Marshal.AllocHGlobal(2 * sizeof(int));
        BattleSpawnConfig.Enabled = true;
        BattleSpawnGate.BeginBattle("melee-gate-hit");
        try
        {
            PatchGateEngineCalls(harmony);
            harmony.CreateClassProcessor(typeof(CastleGateMeleeHitPatch)).Patch();
            var hitter = CreateAgent(AgentControllerType.Player, controllers);
            var puppet = CreateAgent(AgentControllerType.None, controllers + sizeof(int));
            registry.Setup(x => x.IsLocallyControlled(hitter)).Returns(true);
            var weapon = new MissionWeapon(RegisterTestAxe(), null, null) { CurrentUsageIndex = 1 };
            var hostGate = CreateGate(mission.Instance, gateId, initialHitPoints, HostGateEntityPointer);
            var peerGate = CreateGate(mission.Instance, gateId, initialHitPoints, PeerGateEntityPointer);

            SiegeMissionAuthorityGate.IsLocalAuthority = true;
            hostGate.DestructionComponent.TriggerOnHit(puppet, damage, Vec3.Zero, Vec3.Forward, in weapon, 0, null);
            Assert.Equal(initialHitPoints, hostGate.DestructionComponent.HitPoint);

            SiegeMissionAuthorityGate.IsLocalAuthority = false;
            peerGate.DestructionComponent.TriggerOnHit(hitter, damage, Vec3.Zero, Vec3.Forward, in weapon, 0, null);
            Assert.Equal(initialHitPoints, peerGate.DestructionComponent.HitPoint);
            DrainGameThread();
            if (hitBeforeHostAssignment)
            {
                receiver.Tick(0f);
                DrainGameThread();
                Assert.Equal(initialHitPoints, hostGate.DestructionComponent.HitPoint);
                promoted = true;
            }

            receiver.Tick(0f);
            DrainGameThread();

            Assert.Equal(initialHitPoints - damage, hostGate.DestructionComponent.HitPoint);

            receiver.Tick(0f);
            DrainGameThread();
            Assert.Equal(initialHitPoints - damage, hostGate.DestructionComponent.HitPoint);

            // Promotion reaches the session one tick before the prefix sees local authority.
            peer.SetupGet(x => x.IsLocalHost).Returns(true);
            peer.SetupGet(x => x.HostControllerId).Returns("peer");
            peer.SetupGet(x => x.HostEpoch).Returns(hostEpoch + 1);
            var objects = (MBList<MissionObject>)AccessTools.Field(typeof(Mission), "_missionObjects").GetValue(mission.Instance);
            objects.Remove(hostGate);
            peerGate.DestructionComponent.TriggerOnHit(hitter, damage, Vec3.Zero, Vec3.Forward, in weapon, 0, null);
            Assert.Equal(initialHitPoints - damage, peerGate.DestructionComponent.HitPoint);
            network.Verify(x => x.Send(It.IsAny<string>(), It.IsAny<IMessage>()), Times.Once);
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            Marshal.FreeHGlobal(controllers);
            AccessTools.Property(typeof(MBObjectManager), nameof(MBObjectManager.Instance)).SetValue(null, previousObjectManager);
            BattleSpawnGate.EndBattle();
            BattleSpawnConfig.Enabled = wasEnabled;
            SiegeMissionAuthorityGate.IsLocalAuthority = wasLocalAuthority;
        }
    }

    private static void PatchGateEngineCalls(Harmony harmony)
    {
        harmony.Patch(AccessTools.Method(typeof(MBAnimation), nameof(MBAnimation.GetActionCodeWithName)),
            prefix: new HarmonyMethod(AccessTools.Method(typeof(SiegeWeaponFireReplicatorTests), nameof(UseMockActionCode))));
        harmony.Patch(AccessTools.Method(typeof(ScriptComponentBehavior), "CacheEditableFieldsForAllScriptComponents"),
            prefix: new HarmonyMethod(AccessTools.Method(typeof(SiegeWeaponFireReplicatorTests), nameof(SkipScriptComponentCache))));
        harmony.Patch(AccessTools.Method(typeof(WeakGameEntity), nameof(WeakGameEntity.GetGlobalFrame)),
            prefix: new HarmonyMethod(AccessTools.Method(typeof(SiegeWeaponFireReplicatorTests), nameof(UseIdentityFrame))));
        harmony.Patch(AccessTools.Method(typeof(WeakGameEntity), nameof(WeakGameEntity.GetScriptCount)),
            prefix: new HarmonyMethod(AccessTools.Method(typeof(SiegeWeaponFireReplicatorTests), nameof(GetGateScriptCount))));
        harmony.Patch(AccessTools.Method(typeof(WeakGameEntity), nameof(WeakGameEntity.GetScriptAtIndex)),
            prefix: new HarmonyMethod(AccessTools.Method(typeof(SiegeWeaponFireReplicatorTests), nameof(GetGateScript))));
    }

    private static Agent CreateAgent(AgentControllerType controller, IntPtr slot)
    {
#pragma warning disable SYSLIB0050
        var agent = (Agent)FormatterServices.GetUninitializedObject(typeof(Agent));
#pragma warning restore SYSLIB0050
        Marshal.WriteInt32(slot, (int)controller);
        AccessTools.Field(typeof(Agent), "_controllerTypePointer").SetValue(agent, new UIntPtr((ulong)slot.ToInt64()));
        return agent;
    }

    private static ItemObject RegisterTestAxe()
    {
        var item = new ItemObject("gate-test-axe");
        item.AddWeapon(new WeaponComponentData(item, WeaponClass.OneHandedAxe, WeaponFlags.MeleeWeapon), null);
        item.AddWeapon(new WeaponComponentData(item, WeaponClass.TwoHandedAxe, WeaponFlags.MeleeWeapon), null);
        var objectManager = MBObjectManager.Init();
        objectManager.RegisterType<ItemObject>("Item", "Items", 1, autoCreateInstance: false);
        objectManager.RegisterObject(item);
        return item;
    }

    private static CastleGate CreateGate(Mission mission, int gateId, float hitPoints, UIntPtr entityPointer)
    {
#pragma warning disable SYSLIB0050
        var gate = (CastleGate)FormatterServices.GetUninitializedObject(typeof(CastleGate));
        var destruction = (DestructableComponent)FormatterServices.GetUninitializedObject(typeof(DestructableComponent));
#pragma warning restore SYSLIB0050
        AccessTools.Property(typeof(MissionObject), nameof(MissionObject.Id)).SetValue(gate, new MissionObjectId(gateId, false));
        AccessTools.Field(typeof(UsableMachine), "<DestructionComponent>k__BackingField").SetValue(gate, destruction);
        destruction.HitPoint = hitPoints;
        destruction.HeavyHitParticlesThreshold = float.MaxValue;

        var entity = AccessTools.Constructor(typeof(WeakGameEntity), new[] { typeof(UIntPtr) })
            .Invoke(new object[] { entityPointer });
        AccessTools.Field(typeof(ScriptComponentBehavior), "_gameEntity").SetValue(destruction, entity);
        var missionObjects = (MBList<MissionObject>)AccessTools.Field(typeof(Mission), "_missionObjects").GetValue(mission);
        missionObjects.Add(gate);
        return gate;
    }

    private static bool UseIdentityFrame(ref MatrixFrame __result)
    {
        __result = MatrixFrame.Identity;
        return false;
    }

    private static bool UseMockActionCode(ref int __result)
    {
        __result = 0;
        return false;
    }

    private static bool GetGateScriptCount(WeakGameEntity __instance, ref int __result)
    {
        if (__instance.Pointer != HostGateEntityPointer && __instance.Pointer != PeerGateEntityPointer) return true;
        __result = 1;
        return false;
    }

    private static bool GetGateScript(WeakGameEntity __instance, ref ScriptComponentBehavior __result)
    {
        if (__instance.Pointer != HostGateEntityPointer && __instance.Pointer != PeerGateEntityPointer) return true;
        __result = Mission.Current.MissionObjects.OfType<CastleGate>()
            .Single(gate => gate.DestructionComponent.GameEntity.Pointer == __instance.Pointer);
        return false;
    }

    [Fact]
    public void FutureGateHit_WaitsForAuthorityAndObjectRegistration_AndDropsAfterHandback()
    {
        const int ramId = 43;
        using var missionScope = new MissionCurrentScope();
        SiegeMissionAuthorityGate.ResetClaimedMachines();
        var broker = new Mock<IMessageBroker>();
        Action<MessagePayload<NetworkGateHit>> receive = null;
        broker.Setup(b => b.Subscribe(It.IsAny<Action<MessagePayload<NetworkGateHit>>>()))
            .Callback<Action<MessagePayload<NetworkGateHit>>>(handler => receive = handler);
        var machineState = new Mock<ISiegeMachineStateReplicator>();
        ConfigureAuthority(machineState, "owner-a", 7, 3);
        using var sut = new SiegeWeaponFireReplicator(Mock.Of<IBattleNetwork>(), broker.Object,
            Mock.Of<INetworkAgentRegistry>(), Mock.Of<IBattleSession>(), machineState.Object, Mock.Of<ISiegeGateHitApplier>(), new HostEpochPolicy(), Mock.Of<IRangedSiegeWeaponPresentation>());

        receive(new MessagePayload<NetworkGateHit>(this,
            new NetworkGateHit(44, ramId, 250, "owner-b", 7, 4)));
        DrainGameThread();
        Assert.Equal(1, PendingGateHitCount(sut));

        ConfigureAuthority(machineState, "owner-b", 7, 4);
        machineState.Raise(state => state.AuthorityChanged += null, ramId);
        DrainGameThread();
        Assert.Equal(1, PendingGateHitCount(sut));
        sut.Tick(0f);
        DrainGameThread();
        Assert.Equal(1, PendingGateHitCount(sut));

        ConfigureAuthority(machineState, "owner-a", 7, 5);
        machineState.Raise(state => state.AuthorityChanged += null, ramId);
        DrainGameThread();
        Assert.Equal(0, PendingGateHitCount(sut));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void BufferedGateHit_AppliesOnceAfterRegistration_AndNeverRetriesNativeFailure(
        bool isHost, bool throwsAfterApplication)
    {
        const int ramId = 43;
        using var missionScope = new MissionCurrentScope();
        bool previousHost = SiegeMissionAuthorityGate.IsLocalAuthority;
        SiegeMissionAuthorityGate.IsLocalAuthority = false;
        SiegeMissionAuthorityGate.ResetClaimedMachines();
        try
        {
            var broker = new Mock<IMessageBroker>();
            Action<MessagePayload<NetworkGateHit>> receive = null;
            broker.Setup(b => b.Subscribe(It.IsAny<Action<MessagePayload<NetworkGateHit>>>()))
                .Callback<Action<MessagePayload<NetworkGateHit>>>(handler => receive = handler);
            var state = new Mock<ISiegeMachineStateReplicator>();
            ConfigureAuthority(state, "remote", 7, 4);
            var session = new Mock<IBattleSession>();
            session.SetupGet(x => x.IsLocalHost).Returns(isHost);
            var applier = new Mock<ISiegeGateHitApplier>();
            bool registered = false;
            int applications = 0;
            applier.Setup(x => x.TryApply(It.IsAny<NetworkGateHit>(), isHost))
                .Returns((NetworkGateHit message, bool damage) =>
                {
                    if (!registered) return false;
                    applications++;
                    if (throwsAfterApplication) throw new InvalidOperationException("after native apply");
                    return true;
                });
            using var sut = new SiegeWeaponFireReplicator(Mock.Of<IBattleNetwork>(), broker.Object,
                Mock.Of<INetworkAgentRegistry>(), session.Object, state.Object, applier.Object, new HostEpochPolicy(), Mock.Of<IRangedSiegeWeaponPresentation>());
            receive(new MessagePayload<NetworkGateHit>(this, new NetworkGateHit(44, ramId, 250, "remote", 7, 4)));
            DrainGameThread();
            Assert.Equal(1, PendingGateHitCount(sut));
            sut.Tick(0f);
            DrainGameThread();
            Assert.Equal(0, applications);
            Assert.Equal(1, PendingGateHitCount(sut));

            registered = true;
            state.Raise(x => x.AuthorityChanged += null, ramId);
            DrainGameThread();
            Assert.Equal(1, applications);
            Assert.Equal(0, PendingGateHitCount(sut));
            sut.Tick(0f);
            state.Raise(x => x.AuthorityChanged += null, ramId);
            DrainGameThread();
            Assert.Equal(1, applications);
            applier.Verify(x => x.TryApply(It.IsAny<NetworkGateHit>(), !isHost), Times.Never);
        }
        finally
        {
            SiegeMissionAuthorityGate.IsLocalAuthority = previousHost;
            SiegeMissionAuthorityGate.ResetClaimedMachines();
        }
    }

    [Fact]
    public void ProjectileReplay_WithLocallyControlledShooter_DoesNotEnterNativeMissileSpawn()
    {
#pragma warning disable SYSLIB0050
        var shooter = (Agent)FormatterServices.GetUninitializedObject(typeof(Agent));
#pragma warning restore SYSLIB0050
        var id = Guid.NewGuid();
        var info = new CoopAgentInfo("us", "us", "us", shooter, id, 1);
        var registry = new Mock<INetworkAgentRegistry>();
        registry.Setup(x => x.TryGetAgentInfo(id, out info)).Returns(true);
        registry.Setup(x => x.IsLocallyControlled(shooter)).Returns(true);
        using var sut = new SiegeWeaponFireReplicator(Mock.Of<IBattleNetwork>(), Mock.Of<IMessageBroker>(),
            registry.Object, Mock.Of<IBattleSession>(), Mock.Of<ISiegeMachineStateReplicator>(),
            Mock.Of<ISiegeGateHitApplier>(), new HostEpochPolicy(), Mock.Of<IRangedSiegeWeaponPresentation>());
        var message = new NetworkSiegeWeaponFired(42, id, default, default, default, 0f, 0f, "stone",
            "remote", 7, 4);
        var method = typeof(SiegeWeaponFireReplicator).GetMethod("TrySpawnProjectile",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);
        Assert.True((bool)method.Invoke(sut, new object[] { null, message }));
        registry.Verify(x => x.IsLocallyControlled(shooter), Times.Once);
    }

    private static int PendingGateHitCount(SiegeWeaponFireReplicator replicator)
    {
        var field = typeof(SiegeWeaponFireReplicator).GetField(
            "pendingGateHits", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        var pending = Assert.IsType<Dictionary<int, List<NetworkGateHit>>>(field!.GetValue(replicator));
        return pending.Values.Sum(messages => messages.Count);
    }

    private static NetworkSiegeWeaponFired Fire(
        int machineId,
        string controllerId,
        int hostEpoch,
        int authorityRevision)
        => new(machineId, Guid.Empty, default, default, default, 0f, 0f, "stone",
            controllerId, hostEpoch, authorityRevision);

    private static void ConfigureAuthority(
        Mock<ISiegeMachineStateReplicator> machineState,
        string controllerId,
        int hostEpoch,
        int authorityRevision)
    {
        machineState.Setup(state => state.TryGetMachineAuthority(
                It.IsAny<int>(),
                out controllerId,
                out hostEpoch,
                out authorityRevision))
            .Returns(true);
    }

    private static int PendingFireCount(SiegeWeaponFireReplicator replicator)
    {
        var field = typeof(SiegeWeaponFireReplicator).GetField(
            "pendingNetworkFires", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        var pending = Assert.IsType<Dictionary<int, List<NetworkSiegeWeaponFired>>>(field!.GetValue(replicator));
        return pending.Values.Sum(messages => messages.Count);
    }

    private static void DrainGameThread() => GameThread.Run(() => { }, blocking: true);
}
