using Common;
using Coop.Api.Messaging;
using Common.Tests.Utils;
using Missions;
using Moq;
using GameInterface.Services.MapEvents;
using HarmonyLib;
using TaleWorlds.Engine;
#if DEBUG
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade.View.Screens;
#endif
using Missions.Battles;
using Missions.Messages;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Serialization;
using TaleWorlds.MountAndBlade;
using Xunit;
using WeaponState = TaleWorlds.MountAndBlade.RangedSiegeWeapon.WeaponState;

namespace Coop.Tests.Missions.Battles;

[Collection("Mission.Current")]
public class SiegeMachineSimulationTests : IDisposable
{
    private static readonly List<SynchedMissionObject> PausedSkeletons = new();
    private readonly Harmony harmony = new("coop.tests.siege-machine-simulation");
    private static StandingPoint ramMovePoint;
    private static ScriptComponentBehavior ramEntityOwner;
    private static bool ramMovementArrived;
    private static int ramStrikeReads;
    private static int ramDisabledNavMesh;
    private static float ramTrackerDistance;
    private static float ramFrameDistance;
    private static int ramSnapCalls;
    private static int ramDestructionCalls;
    private static int ramDisableCalls;
    private static float ramDistanceError;
    private static bool ramSnappedBeforeDestruction;

    public SiegeMachineSimulationTests()
    {
        harmony.Patch(
            AccessTools.Method(typeof(ScriptComponentBehavior), "CacheEditableFieldsForAllScriptComponents"),
            prefix: new HarmonyMethod(AccessTools.Method(typeof(SiegeMachineSimulationTests), nameof(SkipScriptComponentCache))));
    }

    private static bool SkipScriptComponentCache() => false;
    private static bool ReturnFalse(ref bool __result) { __result = false; return false; }

    public void Dispose()
    {
        harmony.UnpatchAll(harmony.Id);
        PausedSkeletons.Clear();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DestructionTransitionStopsAndSnapsRamBeforeApplyingBrokenState(bool localSimulator)
    {
        using var mission = new MissionCurrentScope();
        var ram = CreateDestructibleRam();
        const float trackerDistance = 12.5f;
        const float hostDistance = 12.4f;
        ResetRamStubState();
        ramTrackerDistance = trackerDistance;
        StubRamSnap();
        AccessTools.Property(typeof(SiegeWeaponMovementComponent), nameof(SiegeWeaponMovementComponent.CurrentSpeed))
            .SetValue(ram.MovementComponent, 1.5f);

        var destructionState = new NetworkSiegeMachineState(ram.Id.Id, 0f, 1, -1, -1, hostDistance,
            false, -1, -1000f, -1000f);
        var apply = AccessTools.Method(typeof(SiegeMachineStateReplicator), "Apply");
        bool previousHost = SiegeMissionAuthorityGate.IsLocalAuthority;
        SiegeMissionAuthorityGate.IsLocalAuthority = false;
        SiegeMissionAuthorityGate.SetClaimedMachines(
            localSimulator ? new HashSet<int> { ram.Id.Id } : new HashSet<int>(), new HashSet<int>());
        try
        {
            apply.Invoke(null, new object[] { ram, destructionState });

            Assert.Equal(1, ramSnapCalls);
            Assert.Equal(hostDistance, ramTrackerDistance);
            Assert.Equal(0f, ramDistanceError);
            Assert.Equal(0f, ram.MovementComponent.CurrentSpeed);
            Assert.Equal(hostDistance, ramFrameDistance);
            Assert.Equal(1, ramDestructionCalls);
            Assert.Equal(1, ramDisableCalls);
            Assert.True(ramSnappedBeforeDestruction);
        }
        finally
        {
            SiegeMissionAuthorityGate.IsLocalAuthority = previousHost;
            SiegeMissionAuthorityGate.ResetClaimedMachines();
        }
    }

    [Theory]
    // The host uses -1f to omit movement while the peer still holds the claim.
    [InlineData(false, "peer", 0, 0, -1f)]
    [InlineData(true, "", 1, 1, 12.4f)]
    public void JoinCatchUpCarriesHostTrackerDistanceAfterRevokingDestroyedClaim(bool destroyed,
        string expectedController, int revisionBump, int expectedDestructionState, float expectedDistance)
    {
        using var mission = new MissionCurrentScope().AsSiegeBattle();
        var ram = CreateDestructibleRam();
        var broker = new TestMessageBroker();
        var hostMessages = new List<IMessage>();
        var joinerMessages = new List<IMessage>();
        using var host = CreateReplica("host", true, 5, broker, hostMessages, joinerMessages);
        ramTrackerDistance = 12.4f;
        StubRamSnap();

        bool previousHost = SiegeMissionAuthorityGate.IsLocalAuthority;
        try
        {
            SiegeMissionAuthorityGate.IsLocalAuthority = true;
            OnGameThread(host, "RefreshMachineCache");
            RegisterRam(host, ram);
            broker.Publish(this, new NetworkSiegeMachineClaim(ram.Id.Id, "peer"));
            GameThread.Run(() => { }, blocking: true);
            var grant = Assert.IsType<NetworkSiegeMachineAuthority>(Assert.Single(hostMessages));
            if (destroyed) MarkRamDestroyed(ram);

            host.CatchUpJoiner("joiner");
            GameThread.Run(() => { }, blocking: true);

            Assert.Equal(2, joinerMessages.Count);
            var replay = Assert.IsType<NetworkSiegeMachineAuthority>(joinerMessages[0]);
            var state = Assert.IsType<NetworkSiegeMachineState>(joinerMessages[1]);
            Assert.Equal(expectedController, replay.ControllerId);
            Assert.Equal(grant.AuthorityRevision + revisionBump, replay.AuthorityRevision);
            Assert.Equal(replay.AuthorityRevision, state.AuthorityRevision);
            Assert.Equal(expectedDestructionState, state.DestructionState);
            Assert.Equal(expectedDistance, state.MoveDistance);
        }
        finally
        {
            SiegeMissionAuthorityGate.IsLocalAuthority = previousHost;
            SiegeMissionAuthorityGate.ResetClaimedMachines();
        }
    }

    [Fact]
    public void DestroyedClaimedRamUsesHostFrameAcrossAuthorityRevisions()
    {
        using var mission = new MissionCurrentScope().AsSiegeBattle();
        const int hostEpoch = 5;
        const float hostDistance = 12.4f;
        const float peerTrackerDistance = 12.5f;
        const float claimantLead = 5f;
        var hostRam = CreateDestructibleRam();
        var peerRam = CreateDestructibleRam();
        int id = hostRam.Id.Id;
        var hostBroker = new TestMessageBroker();
        var peerBroker = new TestMessageBroker();
        var hostMessages = new List<IMessage>();
        using var host = CreateReplica("host", true, hostEpoch, hostBroker, hostMessages);
        using var peer = CreateReplica("peer", false, hostEpoch, peerBroker, new List<IMessage>());
        ResetRamStubState();
        StubRamSnap();

        bool previousHost = SiegeMissionAuthorityGate.IsLocalAuthority;
        bool previousKnown = SiegeMissionAuthorityGate.IsAuthorityKnown;
        try
        {
            SiegeMissionAuthorityGate.IsLocalAuthority = true;
            SiegeMissionAuthorityGate.IsAuthorityKnown = true;
            SiegeMissionAuthorityGate.ResetClaimedMachines();
            OnGameThread(host, "RefreshMachineCache");
            RegisterRam(host, hostRam);
            hostBroker.Publish(this, new NetworkSiegeMachineClaim(id, "peer"));
            GameThread.Run(() => { }, blocking: true);
            var grant = Assert.IsType<NetworkSiegeMachineAuthority>(Assert.Single(hostMessages));
            Assert.Equal("peer", grant.ControllerId);
            hostMessages.Clear();

            // Deliver the claimant's movement after the hit while its revision is still current.
            var claimantMovement = new NetworkSiegeMachineState(id, -1f, -1, -1, -1, hostDistance + claimantLead,
                false, -1, -1000f, -1000f, hostEpoch: grant.HostEpoch, senderControllerId: "peer",
                authorityRevision: grant.AuthorityRevision);
            MarkRamDestroyed(hostRam);
            ramTrackerDistance = hostDistance;
            hostBroker.Publish(this, claimantMovement);
            GameThread.Run(() => { }, blocking: true);
            Assert.Equal(hostDistance, ramTrackerDistance);

            // Let the host revoke the claim, then retry the claim on the wreck.
            GameThread.Run(() => host.Tick(0.25f), blocking: true);
            hostBroker.Publish(this, new NetworkSiegeMachineClaim(id, "peer"));
            GameThread.Run(() => { }, blocking: true);

            // Give the peer its original claim and a tracker that has drifted from the host's.
            SiegeMissionAuthorityGate.IsLocalAuthority = false;
            SiegeMissionAuthorityGate.ResetClaimedMachines();
            ramTrackerDistance = peerTrackerDistance;
            peerBroker.Publish(this, grant);
            GameThread.Run(() => { }, blocking: true);
            Assert.True(SiegeMissionAuthorityGate.IsMachineSimulatedLocally(id));
            RegisterRam(peer, peerRam);

            // Replay the host's packets.
            foreach (var message in hostMessages)
            {
                if (message is NetworkSiegeMachineAuthority authority) peerBroker.Publish(this, authority);
                if (message is NetworkSiegeMachineState state) peerBroker.Publish(this, state);
            }
            GameThread.Run(() => { }, blocking: true);

            Assert.True(peerRam.DestructionComponent.IsDestroyed);
            Assert.Equal(1, ramDestructionCalls);
            Assert.Equal(hostDistance, ramTrackerDistance);
            Assert.Equal(hostDistance, ramFrameDistance);
            Assert.False(SiegeMissionAuthorityGate.IsMachineSimulatedLocally(id));
            Assert.Collection(hostMessages,
                message =>
                {
                    var revoke = Assert.IsType<NetworkSiegeMachineAuthority>(message);
                    Assert.Empty(revoke.ControllerId);
                    Assert.Equal(grant.AuthorityRevision + 1, revoke.AuthorityRevision);
                },
                message =>
                {
                    var destruction = Assert.IsType<NetworkSiegeMachineState>(message);
                    Assert.Equal(grant.AuthorityRevision + 1, destruction.AuthorityRevision);
                    Assert.Equal(hostDistance, destruction.MoveDistance);
                },
                message =>
                {
                    var reply = Assert.IsType<NetworkSiegeMachineAuthority>(message);
                    Assert.Equal(id, reply.MachineId);
                    Assert.Empty(reply.ControllerId);
                    Assert.Equal(grant.HostEpoch, reply.HostEpoch);
                    Assert.Equal(grant.AuthorityRevision + 1, reply.AuthorityRevision);
                    Assert.Equal("host", reply.SenderControllerId);
                });
        }
        finally
        {
            SiegeMissionAuthorityGate.IsLocalAuthority = previousHost;
            SiegeMissionAuthorityGate.IsAuthorityKnown = previousKnown;
            SiegeMissionAuthorityGate.ResetClaimedMachines();
        }
    }

    private static void RegisterRam(SiegeMachineStateReplicator replicator, BatteringRam ram)
    {
        ReadField<List<UsableMachine>>(replicator, "machines").Add(ram);
        ReadField<Dictionary<int, UsableMachine>>(replicator, "machinesById")[ram.Id.Id] = ram;
    }

    private static void MarkRamDestroyed(BatteringRam ram)
    {
        ram.DestructionComponent.HitPoint = 0f;
        AccessTools.Field(typeof(DestructableComponent), "_currentStateIndex").SetValue(ram.DestructionComponent, 1);
    }

    private static void OnGameThread(SiegeMachineStateReplicator replicator, string method)
        => GameThread.Run(() => AccessTools.Method(typeof(SiegeMachineStateReplicator), method)
            .Invoke(replicator, Array.Empty<object>()), blocking: true);

    private static bool RecordPause(SynchedMissionObject __instance)
    {
        PausedSkeletons.Add(__instance);
        return false;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RegisteredMachine_DrainsBufferedStateAndRemotePresentation(bool ranged)
    {
        using var mission = new MissionCurrentScope();
        var broker = new TestMessageBroker();
        var session = new Mock<IBattleSession>();
        session.SetupGet(value => value.OwnControllerId).Returns("us");
        session.SetupGet(value => value.HostEpoch).Returns(5);
        session.Setup(value => value.IsHostController(It.IsAny<string>()))
            .Returns((string controller) => controller == "host");
        using var replicator = new SiegeMachineStateReplicator(Mock.Of<IBattleNetwork>(), broker,
            session.Object, Mock.Of<INetworkAgentRegistry>(), new HostEpochPolicy(), new RangedSiegeWeaponPresentation(),
            Mock.Of<ISiegeLadderPresentation>());
#pragma warning disable SYSLIB0050
        var machine = (UsableMachine)FormatterServices.GetUninitializedObject(
            ranged ? typeof(Ballista) : typeof(ManagedStonePile));
#pragma warning restore SYSLIB0050
        SynchedMissionObject skeleton = null;
        if (ranged)
        {
#pragma warning disable SYSLIB0050
            skeleton = (SynchedMissionObject)FormatterServices.GetUninitializedObject(typeof(SynchedMissionObject));
#pragma warning restore SYSLIB0050
            AccessTools.Field(typeof(RangedSiegeWeapon), "SkeletonOwnerObjects")
                .SetValue(machine, new[] { skeleton });
            harmony.Patch(AccessTools.Method(typeof(SynchedMissionObject), nameof(SynchedMissionObject.PauseSkeletonAnimationSynched)),
                prefix: new HarmonyMethod(AccessTools.Method(typeof(SiegeMachineSimulationTests), nameof(RecordPause))));
        }
        int weaponState = (int)RangedSiegeWeapon.WeaponState.ReloadingPaused;
        int id = machine.Id.Id;
        if (machine is ManagedStonePile initialPile) initialPile.SetAmmo(6);
        bool previousHost = SiegeMissionAuthorityGate.IsLocalAuthority;
        SiegeMissionAuthorityGate.IsLocalAuthority = false;
        SiegeMissionAuthorityGate.ResetClaimedMachines();
        try
        {
            broker.Publish(this, new NetworkSiegeMachineAuthority(id, "claimant", hostEpoch: 5,
                authorityRevision: 4, senderControllerId: "host"));
            broker.Publish(this, new NetworkSiegeMachineState(id, -1f, -1, -1, -1, -1f,
                false, ranged ? weaponState : -1, 0.75f, 0.25f, hostEpoch: 5,
                stoneAmmo: ranged ? -1 : 7, senderControllerId: "claimant", authorityRevision: 4));
            GameThread.Run(() => { }, blocking: true);
            var pending = ReadField<Dictionary<int, NetworkSiegeMachineState>>(replicator, "pendingByMachineId");
            Assert.Single(pending);
            Assert.False(SiegeMissionAuthorityGate.TryGetRemoteAim(id, out _, out _));
            var animations = ReadField<Dictionary<int, int>>(replicator, "remoteWeaponState");
            Assert.Empty(animations);

            ReadField<Dictionary<int, UsableMachine>>(replicator, "machinesById")[id] = machine;
            var drain = typeof(SiegeMachineStateReplicator).GetMethod("DrainPendingMachineStates",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(drain);
            GameThread.Run(() => drain.Invoke(replicator, Array.Empty<object>()), blocking: true);

            Assert.Empty(pending);
            Assert.False(SiegeMissionAuthorityGate.SuppressCapture);
            Assert.True(SiegeMissionAuthorityGate.TryGetRemoteAim(id, out float direction, out float releaseAngle));
            Assert.Equal(0.75f, direction);
            Assert.Equal(0.25f, releaseAngle);
            if (machine is ManagedStonePile pile) Assert.Equal(7, pile.AmmoCount);
            else
            {
                Assert.Equal(weaponState, animations[id]);
                Assert.Same(skeleton, Assert.Single(PausedSkeletons));
            }
            SiegeMissionAuthorityGate.SetRemoteAim(id, 0.5f, 0.1f);
            GameThread.Run(() => drain.Invoke(replicator, Array.Empty<object>()), blocking: true);
            Assert.True(SiegeMissionAuthorityGate.TryGetRemoteAim(id, out direction, out _));
            Assert.Equal(0.5f, direction);
            if (ranged) Assert.Same(skeleton, Assert.Single(PausedSkeletons));
        }
        finally
        {
            SiegeMissionAuthorityGate.IsLocalAuthority = previousHost;
            SiegeMissionAuthorityGate.ResetClaimedMachines();
        }
    }

    [Fact]
    public void HostPromotion_ResumesSpentBallistaWithoutApplyingOldQueuedIdle()
    {
        using var mission = new MissionCurrentScope().AsSiegeBattle();
        using var broker = new TestMessageBroker();
        var messages = new List<IMessage>();
        using var successor = CreateReplica("us", false, 5, broker, messages,
            weaponPresentation: new RangedSiegeWeaponPresentation());
        var weapon = AddWeapon<Ballista>(mission);
        Stub(AccessTools.Method(typeof(Ballista), "UpdateAmmoMesh"), nameof(SkipScriptComponentCache));
        AccessTools.Field(typeof(Ballista), "_changeToState").SetValue(weapon, WeaponState.Idle);
        bool wasHost = SiegeMissionAuthorityGate.IsLocalAuthority;
        bool wasKnown = SiegeMissionAuthorityGate.IsAuthorityKnown;
        try
        {
            SiegeMissionAuthorityGate.IsAuthorityKnown = true;
            SiegeMissionAuthorityGate.IsLocalAuthority = false;
            SiegeMissionAuthorityGate.ResetClaimedMachines();
            broker.Publish(this, new NetworkSiegeMachineState(22, -1f, -1, -1, -1, -1f, false,
                (int)WeaponState.Shooting, -1000f, -1000f, hostEpoch: 5, stoneAmmo: 2, senderControllerId: "host"));
            GameThread.Run(() => { }, blocking: true);
            var session = Mock.Get(ReadField<IBattleSession>(successor, "session"));
            session.SetupGet(s => s.IsLocalHost).Returns(true);
            session.SetupGet(s => s.HostEpoch).Returns(6);
            SiegeMissionAuthorityGate.IsLocalAuthority = true;
            GameThread.Run(() => successor.Tick(0.01f), blocking: true);

            Assert.Equal(WeaponState.WaitingAfterShooting, weapon.State);
            Assert.Equal(WeaponState.Invalid, AccessTools.Field(typeof(Ballista), "_changeToState").GetValue(weapon));
            Assert.Equal(2, Assert.Single(messages.OfType<NetworkSiegeMachineAuthority>()).StoneAmmo);
            Assert.Equal((int)WeaponState.WaitingAfterShooting, Assert.Single(messages.OfType<NetworkSiegeMachineState>()).WeaponState);
            Assert.False(weapon.Shoot());
            weapon.ManualReload();
            Assert.Equal(WeaponState.WaitingBeforeReloading, weapon.State);
            Assert.Equal(2, weapon.AmmoCount);
        }
        finally
        {
            SiegeMissionAuthorityGate.IsAuthorityKnown = wasKnown;
            SiegeMissionAuthorityGate.IsLocalAuthority = wasHost;
            SiegeMissionAuthorityGate.ResetClaimedMachines();
        }
    }

    [Theory]
    [InlineData(WeaponState.Idle)]
    [InlineData(WeaponState.WaitingBeforeIdle)]
    public void BallistaGrant_KeepsTheLoadedBoltAndTheReserve(WeaponState state)
    {
        using var mission = new MissionCurrentScope().AsSiegeBattle();
        using var broker = new TestMessageBroker();
        using var crew = CreateReplica("crew", false, 5, broker, new List<IMessage>(),
            weaponPresentation: new RangedSiegeWeaponPresentation());
        var weapon = AddWeapon<Ballista>(mission);
        int id = weapon.Id.Id;
        Stub(AccessTools.Method(typeof(Ballista), "UpdateAmmoMesh"), nameof(SkipScriptComponentCache));
        AccessTools.Field(typeof(RangedSiegeWeapon), "_state").SetValue(weapon, WeaponState.Reloading);
        bool wasHost = SiegeMissionAuthorityGate.IsLocalAuthority;
        try
        {
            SiegeMissionAuthorityGate.IsLocalAuthority = false;
            SiegeMissionAuthorityGate.ResetClaimedMachines();
            broker.Publish(this, new NetworkSiegeMachineAuthority(id, "crew", 5, 1, "host",
                stoneAmmo: 2, weaponState: (int)state));
            GameThread.Run(() => { }, blocking: true);

            Assert.True(SiegeMissionAuthorityGate.IsMachineSimulatedLocally(id));
            Assert.Equal(state, weapon.State);
            Assert.Equal(2, weapon.AmmoCount);
        }
        finally
        {
            SiegeMissionAuthorityGate.IsLocalAuthority = wasHost;
            SiegeMissionAuthorityGate.ResetClaimedMachines();
        }
    }

    private T AddWeapon<T>(MissionCurrentScope mission) where T : RangedSiegeWeapon
    {
        var weapon = Uninitialized<T>();
        AccessTools.Property(typeof(MissionObject), nameof(MissionObject.Id)).SetValue(weapon, new MissionObjectId(22, false));
        AccessTools.Property(typeof(UsableMachine), nameof(UsableMachine.StandingPoints))
            .SetValue(weapon, new TaleWorlds.Library.MBList<StandingPoint>());
        if (weapon is Trebuchet)
            AccessTools.Field(typeof(Trebuchet), "_ammoLoadPoints").SetValue(weapon, new List<StandingPointWithWeaponRequirement>());
        // The crew scan otherwise reads visibility from a native game entity.
        Stub(AccessTools.PropertyGetter(typeof(SiegeWeapon), nameof(SiegeWeapon.IsDeactivated)), nameof(ReturnFalse));
        ((ICollection<MissionObject>)mission.Instance.MissionObjects).Add(weapon);
        return weapon;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("other")]
    public void RemoteCrewShot_FollowsTheWeaponToItsNextSimulator(string? next)
    {
        using var mission = new MissionCurrentScope().AsSiegeBattle();
        using var broker = new TestMessageBroker();
        var messages = new List<IMessage>();
        using var host = CreateReplica("host", true, 5, broker, messages,
            weaponPresentation: new RangedSiegeWeaponPresentation());
        var weapon = AddWeapon<Trebuchet>(mission);
        int id = weapon.Id.Id;
        bool wasHost = SiegeMissionAuthorityGate.IsLocalAuthority;
        try
        {
            SiegeMissionAuthorityGate.IsLocalAuthority = true;
            SiegeMissionAuthorityGate.ResetClaimedMachines();
            broker.Publish(this, new NetworkSiegeMachineClaim(id, "crew"));
            GameThread.Run(() => { }, blocking: true);
            var grant = Assert.Single(messages.OfType<NetworkSiegeMachineAuthority>());
            Assert.Equal("crew", grant.ControllerId);
            messages.Clear();

            broker.Publish(this, new NetworkSiegeMachineState(id, -1f, -1, -1, -1, -1f, false,
                (int)WeaponState.Shooting, -1000f, -1000f, hostEpoch: grant.HostEpoch,
                senderControllerId: "crew", authorityRevision: grant.AuthorityRevision));
            GameThread.Run(() => { }, blocking: true);
            Assert.Equal(WeaponState.Idle, weapon.State);

            // A mounted player can take over from a proximity crew, but not from another mounted player.
            if (next != null) ReadField<HashSet<int>>(host, "proximityGrants").Add(id);
            broker.Publish(this, next == null
                ? NetworkSiegeMachineClaim.Release(id, "crew", grant.HostEpoch, grant.AuthorityRevision)
                : new NetworkSiegeMachineClaim(id, next));
            GameThread.Run(() => { }, blocking: true);

            var handoff = Assert.Single(messages.OfType<NetworkSiegeMachineAuthority>());
            Assert.Equal(next ?? string.Empty, handoff.ControllerId);
            Assert.Equal((int)WeaponState.Shooting, handoff.WeaponState);
            if (next == null) Assert.Equal(WeaponState.WaitingBeforeReloading, weapon.State);
        }
        finally
        {
            SiegeMissionAuthorityGate.IsLocalAuthority = wasHost;
            SiegeMissionAuthorityGate.ResetClaimedMachines();
        }
    }

    [Fact]
    public void LocalShot_IsSentOnceBeforeTheNextPoll()
    {
        using var mission = new MissionCurrentScope().AsSiegeBattle();
        using var broker = new TestMessageBroker();
        var messages = new List<IMessage>();
        using var host = CreateReplica("host", true, 5, broker, messages);
        var weapon = AddWeapon<Ballista>(mission);
        bool wasHost = SiegeMissionAuthorityGate.IsLocalAuthority;
        bool wasKnown = SiegeMissionAuthorityGate.IsAuthorityKnown;
        try
        {
            SiegeMissionAuthorityGate.IsLocalAuthority = true;
            SiegeMissionAuthorityGate.IsAuthorityKnown = true;
            SiegeMissionAuthorityGate.ResetClaimedMachines();
            GameThread.Run(() => host.Tick(0.25f), blocking: true);
            Assert.Equal((int)WeaponState.Idle, Assert.Single(messages.OfType<NetworkSiegeMachineState>()).WeaponState);
            messages.Clear();

            GameThread.Run(() =>
            {
                AccessTools.Field(typeof(RangedSiegeWeapon), "_state").SetValue(weapon, WeaponState.Shooting);
                host.Tick(0.01f);
                host.Tick(0.01f);
            }, blocking: true);
            Assert.Equal((int)WeaponState.Shooting, Assert.Single(messages.OfType<NetworkSiegeMachineState>()).WeaponState);
        }
        finally
        {
            SiegeMissionAuthorityGate.IsAuthorityKnown = wasKnown;
            SiegeMissionAuthorityGate.IsLocalAuthority = wasHost;
            SiegeMissionAuthorityGate.ResetClaimedMachines();
        }
    }

    [Fact]
    public void NewHostReannouncingOurClaim_DoesNotRestartTheReload()
    {
        using var mission = new MissionCurrentScope().AsSiegeBattle();
        using var broker = new TestMessageBroker();
        using var crew = CreateReplica("crew", false, 5, broker, new List<IMessage>(),
            weaponPresentation: new RangedSiegeWeaponPresentation());
        var weapon = AddWeapon<Trebuchet>(mission);
        int id = weapon.Id.Id;
        bool wasHost = SiegeMissionAuthorityGate.IsLocalAuthority;
        try
        {
            SiegeMissionAuthorityGate.IsLocalAuthority = false;
            SiegeMissionAuthorityGate.ResetClaimedMachines();
            broker.Publish(this, new NetworkSiegeMachineAuthority(id, "crew", 5, 1, "host",
                weaponState: (int)WeaponState.Shooting));
            GameThread.Run(() => { }, blocking: true);
            Assert.True(SiegeMissionAuthorityGate.IsMachineSimulatedLocally(id));
            Assert.Equal(WeaponState.WaitingBeforeReloading, weapon.State);

            AccessTools.Field(typeof(RangedSiegeWeapon), "_state").SetValue(weapon, WeaponState.Reloading);
            var session = Mock.Get(ReadField<IBattleSession>(crew, "session"));
            session.SetupGet(s => s.HostEpoch).Returns(6);
            session.Setup(s => s.IsHostController("successor")).Returns(true);
            WeaponState? atGrant = null;
            crew.AuthorityChanged += _ => atGrant = weapon.State;
            broker.Publish(this, new NetworkSiegeMachineAuthority(id, "crew", 6, 0, "successor",
                weaponState: (int)WeaponState.Reloading));
            GameThread.Run(() => { }, blocking: true);

            Assert.Equal(WeaponState.Reloading, atGrant);
            Assert.True(SiegeMissionAuthorityGate.IsMachineSimulatedLocally(id));
        }
        finally
        {
            SiegeMissionAuthorityGate.IsLocalAuthority = wasHost;
            SiegeMissionAuthorityGate.ResetClaimedMachines();
        }
    }

    [Fact]
    public void SnapshotsReceivedWhileLoading_ApplyOnceAfterStartup_EvenWhenOneMachineFails()
    {
        using var mission = new MissionCurrentScope().AsSiegeBattle();
        mission.SetState(Mission.State.Initializing);
        using var broker = new TestMessageBroker();
        var weaponPresentation = new Mock<IRangedSiegeWeaponPresentation>();
        using var replicator = CreateReplica("us", false, 5, broker, new List<IMessage>(),
            weaponPresentation: weaponPresentation.Object);
        var first = AddMachine<ManagedStonePile>(21);
        var weapon = AddMachine<Ballista>(22);
        var last = AddMachine<ManagedStonePile>(23);
        const RangedSiegeWeapon.WeaponState reloading = RangedSiegeWeapon.WeaponState.Reloading;
        weaponPresentation.Setup(p => p.PlayWeaponStateAnimation(weapon, reloading))
            .Throws(new InvalidOperationException("Native animation unavailable"));

        bool previousKnown = SiegeMissionAuthorityGate.IsAuthorityKnown;
        bool previousHost = SiegeMissionAuthorityGate.IsLocalAuthority;
        SiegeMissionAuthorityGate.IsAuthorityKnown = false;
        SiegeMissionAuthorityGate.IsLocalAuthority = false;
        try
        {
            broker.Publish(this, Snapshot(first, ammo: 4));
            broker.Publish(this, Snapshot(weapon, weaponState: (int)reloading));
            broker.Publish(this, Snapshot(last, ammo: 7));
            GameThread.Run(() => { }, blocking: true);
            Assert.Equal(0, first.AmmoCount);
            Assert.Equal(0, last.AmmoCount);

            mission.SetState(Mission.State.Continuing);
            GameThread.RunSafe(() => replicator.Tick(0.25f), blocking: true);
            Assert.Equal(4, first.AmmoCount);
            Assert.Equal(7, last.AmmoCount);

            GameThread.Run(() =>
            {
                first.SetAmmo(2);
                replicator.Tick(0.25f);
            }, blocking: true);
            Assert.Equal(2, first.AmmoCount);
            weaponPresentation.Verify(p => p.PlayWeaponStateAnimation(weapon, reloading), Times.Once);
        }
        finally
        {
            SiegeMissionAuthorityGate.IsAuthorityKnown = previousKnown;
            SiegeMissionAuthorityGate.IsLocalAuthority = previousHost;
            SiegeMissionAuthorityGate.ResetClaimedMachines();
        }

        T AddMachine<T>(int id) where T : UsableMachine
        {
            var machine = Uninitialized<T>();
            AccessTools.Property(typeof(MissionObject), nameof(MissionObject.Id)).SetValue(machine, new MissionObjectId(id, false));
            ((ICollection<MissionObject>)mission.Instance.MissionObjects).Add(machine);
            return machine;
        }

        NetworkSiegeMachineState Snapshot(UsableMachine machine, int ammo = -1, int weaponState = -1) =>
            new(machine.Id.Id, -1f, -1, -1, -1, -1f, false, weaponState, -1000f, -1000f,
                hostEpoch: 5, stoneAmmo: ammo, senderControllerId: "host");
    }

    private static T ReadField<T>(SiegeMachineStateReplicator replicator, string name) =>
        (T)typeof(SiegeMachineStateReplicator).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(replicator);

    [Theory]
    [InlineData(typeof(RangedSiegeWeapon), "OnTick", "RangedPilotTickTranspiler", 1, 0)]
    [InlineData(typeof(Ballista), "OnTickParallel", "BallistaPilotTickTranspiler", 1, 0)]
    [InlineData(typeof(Mangonel), "OnTickParallel", "MangonelPilotTickTranspiler", 2, 0)]
    [InlineData(typeof(Trebuchet), "OnTickParallel", "TrebuchetPilotTickTranspiler", 2, 0)]
    [InlineData(typeof(Mangonel), "OnTick", "MangonelLoadTickTranspiler", 1, 1)]
    public void RangedTicks_ReplaceOnlyMachineSimulationChecks(
        Type type, string methodName, string patchName, int expectedChecks, int keptChecks)
    {
        var original = AccessTools.DeclaredMethod(type, methodName);
        var patchType = typeof(BattleSpawnGate).Assembly
            .GetType("GameInterface.Services.MapEvents.Patches.SiegeMachineAuthorityPatches");
        var transpiler = AccessTools.Method(patchType, patchName);
        var nativeCheck = AccessTools.PropertyGetter(typeof(GameNetwork), nameof(GameNetwork.IsClientOrReplay));
        var authorityCheck = AccessTools.Method(patchType, "IsClientForMachine");
        var instructions = PatchProcessor.GetOriginalInstructions(original);
        Assert.Equal(expectedChecks + keptChecks, instructions.Count(x => x.Calls(nativeCheck)));
        int originalCount = instructions.Count;

        var patched = ((IEnumerable<CodeInstruction>)transpiler.Invoke(null,
            new object[] { instructions, original })).ToArray();

        Assert.Equal(keptChecks, patched.Count(x => x.Calls(nativeCheck)));
        Assert.Equal(expectedChecks, patched.Count(x => x.Calls(authorityCheck)));
        Assert.Equal(originalCount + expectedChecks, patched.Length);
        var repeated = ((IEnumerable<CodeInstruction>)transpiler.Invoke(null,
            new object[] { patched, original })).ToArray();
        Assert.Equal(patched.Length, repeated.Length);
        Assert.Equal(expectedChecks, repeated.Count(x => x.Calls(authorityCheck)));
        Assert.Equal(keptChecks, repeated.Count(x => x.Calls(nativeCheck)));
        if (keptChecks > 0)
            Assert.True(Array.FindIndex(patched, x => x.Calls(nativeCheck))
                < Array.FindIndex(patched, x => x.Calls(authorityCheck)));
    }

    [Theory]
    [InlineData(true, true, 6)]
    [InlineData(true, false, -1)]
    [InlineData(false, true, 6)]
    [InlineData(false, false, -1)]
    public void OutgoingStoneSnapshot_OnlyTheSimulatorPublishesAmmo(bool isHost, bool localSimulator, int expectedAmmo)
    {
#pragma warning disable SYSLIB0050
        var pile = (ManagedStonePile)FormatterServices.GetUninitializedObject(typeof(ManagedStonePile));
#pragma warning restore SYSLIB0050
        pile.SetAmmo(6);

        var snapshot = Capture(pile, isHost, localSimulator);

        Assert.Equal(pile.Id.Id, snapshot.MachineId);
        Assert.Equal(expectedAmmo, snapshot.StoneAmmo);
        Assert.Equal(localSimulator, snapshot.HasStoneAmmo);
        Assert.Equal(6, pile.AmmoCount);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void OutgoingWeaponSnapshot_SeparatesHostDamageFromSimulatorAim(bool isHost, bool localSimulator)
    {
#pragma warning disable SYSLIB0050
        var weapon = (Ballista)FormatterServices.GetUninitializedObject(typeof(Ballista));
        var damage = (DestructableComponent)FormatterServices.GetUninitializedObject(typeof(DestructableComponent));
#pragma warning restore SYSLIB0050
        // These game members are not publicized by the test project; avoid native state-change setters.
        AccessTools.Field(typeof(RangedSiegeWeapon), "_state").SetValue(weapon, RangedSiegeWeapon.WeaponState.ReloadingPaused);
        AccessTools.Field(typeof(RangedSiegeWeapon), "TargetDirection").SetValue(weapon, 0.75f);
        AccessTools.Field(typeof(RangedSiegeWeapon), "TargetReleaseAngle").SetValue(weapon, 0.25f);
        AccessTools.Field(typeof(DestructableComponent), "_hitPoint").SetValue(damage, 37.5f);
        AccessTools.Field(typeof(DestructableComponent), "_currentStateIndex").SetValue(damage, 2);
        AccessTools.Property(typeof(UsableMachine), nameof(UsableMachine.DestructionComponent)).SetValue(weapon, damage);

        var snapshot = Capture(weapon, isHost, localSimulator);

        Assert.Equal(isHost ? 37.5f : -1f, snapshot.HitPoints);
        Assert.Equal(isHost ? 2 : -1, snapshot.DestructionState);
        Assert.Equal(localSimulator ? (int)RangedSiegeWeapon.WeaponState.ReloadingPaused : -1, snapshot.WeaponState);
        Assert.Equal(localSimulator ? 0.75f : -1000f, snapshot.AimDirection);
        Assert.Equal(localSimulator ? 0.25f : -1000f, snapshot.AimReleaseAngle);
        Assert.Equal(37.5f, damage.HitPoint);
        Assert.Equal(RangedSiegeWeapon.WeaponState.ReloadingPaused, weapon.State);
    }

    private static NetworkSiegeMachineState Capture(UsableMachine machine, bool isHost, bool localSimulator)
    {
        var capture = typeof(SiegeMachineStateReplicator).GetMethod("CaptureState", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(capture);
        return (NetworkSiegeMachineState)capture.Invoke(null, new object[] { machine, isHost, localSimulator, null });
    }

    [Theory]
    [InlineData(true, 6)]
    [InlineData(false, 7)]
    public void SnapshotAfterPickup_OnlyChangesAmmoOnTheRemoteSimulator(bool localSimulator, int expectedAmmo)
    {
#pragma warning disable SYSLIB0050
        var pile = (ManagedStonePile)FormatterServices.GetUninitializedObject(typeof(ManagedStonePile));
#pragma warning restore SYSLIB0050
        pile.SetAmmo(6);
        int machineId = pile.Id.Id;
        bool previousHost = SiegeMissionAuthorityGate.IsLocalAuthority;
        SiegeMissionAuthorityGate.IsLocalAuthority = false;
        SiegeMissionAuthorityGate.SetClaimedMachines(
            localSimulator ? new HashSet<int> { machineId } : new HashSet<int>(), new HashSet<int>());
        try
        {
            var snapshot = new NetworkSiegeMachineState(machineId, -1f, -1, -1, -1, -1f,
                false, -1, -1000f, -1000f, stoneAmmo: 7);
            var apply = AccessTools.Method(typeof(SiegeMachineStateReplicator), "Apply");
            Assert.NotNull(apply);
            apply.Invoke(null, new object[] { pile, snapshot });
            Assert.Equal(expectedAmmo, pile.AmmoCount);
        }
        finally
        {
            SiegeMissionAuthorityGate.IsLocalAuthority = previousHost;
            SiegeMissionAuthorityGate.ResetClaimedMachines();
        }
    }

    [Theory]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    public void RamTick_UsesReplicaBranchUntilItsLocalAuthorityIsKnown(
        bool authorityKnown, bool localSimulator, bool replicaBranch)
    {
#pragma warning disable SYSLIB0050
        var ram = (BatteringRam)FormatterServices.GetUninitializedObject(typeof(BatteringRam));
#pragma warning restore SYSLIB0050
        bool previousKnown = SiegeMissionAuthorityGate.IsAuthorityKnown;
        bool previousHost = SiegeMissionAuthorityGate.IsLocalAuthority;
        bool previousEnabled = BattleSpawnConfig.Enabled;
        BattleSpawnConfig.Enabled = true;
        BattleSpawnGate.BeginBattle("ram-authority-test");
        SiegeMissionAuthorityGate.IsAuthorityKnown = authorityKnown;
        SiegeMissionAuthorityGate.IsLocalAuthority = false;
        SiegeMissionAuthorityGate.SetClaimedMachines(
            localSimulator ? new HashSet<int> { ram.Id.Id } : new HashSet<int>(), new HashSet<int>());
        try
        {
            Assert.False(GameNetwork.IsClientOrReplay);
            var patchType = typeof(BattleSpawnGate).Assembly
                .GetType("GameInterface.Services.MapEvents.Patches.SiegeMachineAuthorityPatches");
            var check = patchType.GetMethod("IsClientForMachine", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.NotNull(check);
            Assert.Equal(replicaBranch, (bool)check.Invoke(null, new object[] { ram }));
            BattleSpawnGate.EndBattle();
            Assert.False((bool)check.Invoke(null, new object[] { ram }));
        }
        finally
        {
            BattleSpawnGate.EndBattle();
            BattleSpawnConfig.Enabled = previousEnabled;
            SiegeMissionAuthorityGate.IsAuthorityKnown = previousKnown;
            SiegeMissionAuthorityGate.IsLocalAuthority = previousHost;
            SiegeMissionAuthorityGate.ResetClaimedMachines();
        }
    }

#if DEBUG
    [Fact]
    public void ManRam_RecordsAuthorityBeforeSeatingAndUsesTheNormalClaimScan()
    {
        using var mission = new MissionCurrentScope().AsSiegeBattle();
        var objects = (MBList<MissionObject>)mission.Instance.MissionObjects;
        var ram = CreateDestructibleRam();
        var id = AccessTools.Property(typeof(MissionObject), nameof(MissionObject.Id));
        id.SetValue(ram, new MissionObjectId(337, false));
        var point = Uninitialized<StandingPoint>();
        AccessTools.Field(typeof(StandingPoint), nameof(StandingPoint.TranslateUser)).SetValue(point, true);
        point.SetUsableByPlayerOrAI();
        ram.StandingPoints.Add(Uninitialized<StandingPoint>());
        ram.StandingPoints.Add(point);
        objects.Add(ram);
        var player = Uninitialized<Agent>();
        AccessTools.Property(typeof(Agent), nameof(Agent.Mission)).SetValue(player, mission.Instance);
        mission.Instance.IsMainAgentItemInteractionEnabled = true;
        mission.Instance.IsMainAgentObjectInteractionEnabled = true;
        var screen = Uninitialized<MissionScreen>();
        Stub(AccessTools.PropertyGetter(typeof(MissionScreen), nameof(MissionScreen.IsRadialMenuActive)), nameof(ReturnFalse));
        var broker = new TestMessageBroker();
        var behavior = new SiegeInteractionDebugBehavior(broker);
        AccessTools.Property(typeof(MissionBehavior), "Mission").SetValue(behavior, mission.Instance);
        AccessTools.Field(typeof(SiegeInteractionDebugBehavior), "capturedAgent").SetValue(behavior, player);
        AccessTools.Field(typeof(SiegeInteractionDebugBehavior), "capturedScreen").SetValue(behavior, screen);

        Stub(AccessTools.Method(typeof(Agent), nameof(Agent.IsActive)), nameof(ReturnTrue));
        Stub(AccessTools.PropertyGetter(typeof(Agent), nameof(Agent.IsMine)), nameof(ReturnTrue));
        Stub(AccessTools.PropertyGetter(typeof(Agent), nameof(Agent.IsAIControlled)), nameof(ReturnFalse));
        Stub(AccessTools.PropertyGetter(typeof(Agent), nameof(Agent.MountAgent)), nameof(SkipOriginal));
        Stub(AccessTools.Method(typeof(Agent), nameof(Agent.IsAbleToUseMachine)), nameof(ReturnTrue));
        Stub(AccessTools.PropertyGetter(typeof(BatteringRam), nameof(BatteringRam.IsDeactivated)), nameof(ReturnFalse));
        Stub(AccessTools.Method(typeof(WorldPosition), nameof(WorldPosition.GetGroundVec3)), nameof(RamUserPosition));
        Stub(AccessTools.Method(typeof(Agent), nameof(Agent.TeleportToPosition)), nameof(MoveRamPlayer));
        Stub(AccessTools.Method(typeof(StandingPoint), nameof(StandingPoint.GetUserFrameForAgent)), nameof(SkipOriginal));
        Stub(AccessTools.PropertyGetter(typeof(Agent), nameof(Agent.Position)), nameof(RamPlayerPosition));
        Stub(AccessTools.Method(typeof(Agent), nameof(Agent.CanReachAndUseObject)), nameof(RamPlayerInReach));
        Stub(AccessTools.Method(typeof(Agent), nameof(Agent.UseGameObject)), nameof(SeatRamPlayer));
        Stub(AccessTools.Method(typeof(UsableMachine), nameof(UsableMachine.IsDisabledForBattleSideAI)), nameof(ReturnFalse));
        ramPlayerPosition = default;
        var sent = new List<IMessage>();
        using var peer = CreateReplica("peer", false, 5, broker, sent);
        bool wasHost = SiegeMissionAuthorityGate.IsLocalAuthority;
        try
        {
            SiegeMissionAuthorityGate.IsLocalAuthority = false;
            OnGameThread(peer, "RefreshMachineCache");
            var request = new NetworkSiegeInteractionDebugRequest("assault", "peer", "ram-use", ram.Id.Id, "man", 1);
            var authority = new Mock<ISiegeMachineStateReplicator>();
            authority.Setup(value => value.ObserveMachineAuthority(ram))
                .Returns(() => new { localUser = ReferenceEquals(point.UserAgent, player) });
            AccessTools.Method(typeof(SiegeInteractionDebugBehavior), "ApplyFunctionalAction")
                .Invoke(behavior, new object[] { request, screen, player, authority.Object });
            Assert.Same(player, point.UserAgent);
            Assert.Equal("fixture_man_invoked", AccessTools.Field(typeof(SiegeInteractionDebugBehavior), "status").GetValue(behavior));
            var action = AccessTools.Field(typeof(SiegeInteractionDebugBehavior), "functionalAction").GetValue(behavior);
            var beforeUse = Newtonsoft.Json.Linq.JObject.FromObject(action)["authorityBeforeUse"];
            Assert.False(beforeUse.Value<bool?>("localUser"));
            Assert.Empty(sent);
            AccessTools.Method(typeof(SiegeMachineStateReplicator), "ScanMachineClaims").Invoke(peer, new object[] { 0.25f });
            var claim = Assert.IsType<NetworkSiegeMachineClaim>(Assert.Single(sent));
            Assert.Equal("peer", claim.ControllerId);
            Assert.Equal(ram.Id.Id, claim.MachineId);
        }
        finally
        {
            SiegeMissionAuthorityGate.IsLocalAuthority = wasHost;
            SiegeMissionAuthorityGate.ResetClaimedMachines();
        }
    }

    [Fact]
    public void ObserveMachineAuthority_ReportsUnknownGrantOriginUntilSuccessorSeesAMountClaim()
    {
        using var mission = new MissionCurrentScope().AsSiegeBattle();
        var ram = CreateDestructibleRam();
        AccessTools.Property(typeof(MissionObject), nameof(MissionObject.Id)).SetValue(ram, new MissionObjectId(337, false));
        ((MBList<MissionObject>)mission.Instance.MissionObjects).Add(ram);
        Stub(AccessTools.Method(typeof(UsableMachine), nameof(UsableMachine.IsDisabledForBattleSideAI)), nameof(ReturnFalse));
        var broker = new TestMessageBroker();
        var replies = new List<IMessage>();
        using var successor = CreateReplica("successor", false, 5, broker, replies);
        bool wasHost = SiegeMissionAuthorityGate.IsLocalAuthority;
        try
        {
            SiegeMissionAuthorityGate.IsLocalAuthority = false;
            broker.Publish(this, new NetworkSiegeMachineAuthority(ram.Id.Id, "peer", 5, 1, "host"));
            GameThread.Run(() => { }, blocking: true);
            var session = Mock.Get(ReadField<IBattleSession>(successor, "session"));
            session.SetupGet(s => s.IsLocalHost).Returns(true);
            session.SetupGet(s => s.HostEpoch).Returns(6);
            SiegeMissionAuthorityGate.IsLocalAuthority = true;
            var inherited = Newtonsoft.Json.Linq.JObject.FromObject(successor.ObserveMachineAuthority(ram));
            Assert.Equal("peer", inherited.Value<string>("simulator"));
            Assert.Null(inherited.Value<bool?>("proximityGrant"));

            OnGameThread(successor, "ReannounceAuthorityAfterPromotion");
            var announcement = Assert.IsType<NetworkSiegeMachineAuthority>(Assert.Single(replies));
            var reannounced = Newtonsoft.Json.Linq.JObject.FromObject(successor.ObserveMachineAuthority(ram));
            Assert.Equal("peer", reannounced.Value<string>("simulator"));
            Assert.Equal(6, reannounced.Value<int>("authorityEpoch"));
            Assert.Null(reannounced.Value<bool?>("proximityGrant"));

            broker.Publish(this, new NetworkSiegeMachineClaim(ram.Id.Id, "peer"));
            GameThread.Run(() => { }, blocking: true);
            var mounted = Newtonsoft.Json.Linq.JObject.FromObject(successor.ObserveMachineAuthority(ram));
            Assert.False(mounted.Value<bool?>("proximityGrant"));
            Assert.Equal(announcement.AuthorityRevision, mounted.Value<int>("authorityRevision"));
            Assert.Single(replies);

            replies.Clear();
            broker.Publish(this, NetworkSiegeMachineClaim.Release(ram.Id.Id, "peer", 6, announcement.AuthorityRevision));
            broker.Publish(this, new NetworkSiegeMachineClaim(ram.Id.Id, "next-peer"));
            GameThread.Run(() => { }, blocking: true);
            var regranted = Newtonsoft.Json.Linq.JObject.FromObject(successor.ObserveMachineAuthority(ram));
            Assert.Equal("next-peer", regranted.Value<string>("simulator"));
            Assert.False(regranted.Value<bool?>("proximityGrant"));
        }
        finally
        {
            SiegeMissionAuthorityGate.IsLocalAuthority = wasHost;
            SiegeMissionAuthorityGate.ResetClaimedMachines();
        }
    }

    private static Vec3 ramPlayerPosition;
    private static bool ReturnTrue(ref bool __result) { __result = true; return false; }
    private static bool SkipOriginal() => false;
    private static bool RamUserPosition(ref Vec3 __result) { __result = new(5f, 8f, 1f); return false; }
    private static bool RamPlayerPosition(ref Vec3 __result) { __result = ramPlayerPosition; return false; }
    private static bool MoveRamPlayer(Vec3 __0) { ramPlayerPosition = __0; return false; }
    private static bool RamPlayerInReach(ref bool __result) { __result = ramPlayerPosition != default; return false; }
    private static bool SeatRamPlayer(Agent __instance, UsableMissionObject __0)
    {
        AccessTools.Property(typeof(Agent), nameof(Agent.CurrentlyUsedGameObject)).SetValue(__instance, __0);
        AccessTools.Field(typeof(UsableMissionObject), "_userAgent").SetValue(__0, __instance);
        return false;
    }
#endif

    [Fact]
    public void ReplicatedRamArrival_EnablesPullPointsBeforeClaimingWithoutReplicaStrikes()
    {
        using var mission = new MissionCurrentScope();
        var ram = Uninitialized<BatteringRam>();
        var movement = Uninitialized<SiegeWeaponMovementComponent>();
        var gate = Uninitialized<CastleGate>();
        var pull = Uninitialized<StandingPoint>();
        ramMovePoint = Uninitialized<StandingPoint>();
        ramMovementArrived = false;
        ramStrikeReads = 0;
        ramDisabledNavMesh = 0;
        AccessTools.Field(typeof(UsableMissionObject), "_isDeactivated").SetValue(pull, true);
        AccessTools.Property(typeof(UsableMachine), nameof(UsableMachine.StandingPoints)).SetValue(ram,
            new TaleWorlds.Library.MBList<StandingPoint> { pull, ramMovePoint });
        AccessTools.Property(typeof(BatteringRam), nameof(BatteringRam.MovementComponent)).SetValue(ram, movement);
        AccessTools.Field(typeof(BatteringRam), "_gate").SetValue(ram, gate);
        ram.DisabledNavMeshID = 8;
        var tick = AccessTools.DeclaredMethod(typeof(BatteringRam), "OnTick");
        Stub(AccessTools.Method(typeof(SiegeWeapon), "OnTick"), nameof(SkipScriptComponentCache));
        Stub(AccessTools.PropertyGetter(typeof(ScriptComponentBehavior), "GameEntity"), nameof(RamEntity));
        Stub(AccessTools.Method(typeof(WeakGameEntity), "IsVisibleIncludeParents"), nameof(RamVisible));
        Stub(AccessTools.Method(typeof(WeakGameEntity), "HasTag"), nameof(RamTag));
        Stub(AccessTools.PropertyGetter(typeof(WeakGameEntity), "Scene"), nameof(RamScene));
        Stub(AccessTools.PropertySetter(typeof(UsableMissionObject), "IsDeactivated"), nameof(RamPointActivation));
        Stub(AccessTools.PropertyGetter(typeof(UsableMachine), "IsDestroyed"), nameof(RamGateIntact));
        Stub(AccessTools.PropertyGetter(typeof(CastleGate), "IsGateOpen"), nameof(RamGateIntact));
        Stub(AccessTools.PropertyGetter(typeof(UsableMachine), "UserCountNotInStruckAction"), nameof(RamStrikeCount));
        Stub(AccessTools.PropertyGetter(typeof(SiegeWeaponMovementComponent), "HasArrivedAtTarget"), nameof(RamMovementArrived));
        Stub(AccessTools.Method(typeof(SiegeWeaponMovementComponent), "GetTotalDistanceTraveledForPathTracker"), nameof(RamDistance));
        Stub(AccessTools.Method(typeof(SiegeWeaponMovementComponent), "SetDestinationNavMeshIdState"), nameof(SkipScriptComponentCache));
        Stub(AccessTools.Method(typeof(SiegeWeaponMovementComponent), "MoveToTargetAsClient"), nameof(RamMoveToTarget));
        harmony.Patch(tick, transpiler: new HarmonyMethod(AccessTools.Method(
            typeof(SiegeMachineSimulationTests), nameof(RamTickWithoutNativeNavigation))));

        bool oldHost = SiegeMissionAuthorityGate.IsLocalAuthority;
        bool oldKnown = SiegeMissionAuthorityGate.IsAuthorityKnown;
        bool oldEnabled = BattleSpawnConfig.Enabled;
        BattleSpawnConfig.Enabled = true;
        BattleSpawnGate.BeginBattle("ram-arrival-test");
        SiegeMissionAuthorityGate.IsLocalAuthority = false;
        SiegeMissionAuthorityGate.IsAuthorityKnown = true;
        SiegeMissionAuthorityGate.ResetClaimedMachines();
        try
        {
            var broker = new TestMessageBroker();
            var sent = new List<IMessage>();
            var network = new Mock<IBattleNetwork>();
            network.Setup(value => value.SendAll(It.IsAny<IMessage>())).Callback<IMessage>(sent.Add);
            var session = new Mock<IBattleSession>();
            session.SetupGet(value => value.OwnControllerId).Returns("peer");
            session.SetupGet(value => value.HostEpoch).Returns(5);
            session.Setup(value => value.IsHostController("host")).Returns(true);
            using var replicator = new SiegeMachineStateReplicator(network.Object, broker, session.Object,
                Mock.Of<INetworkAgentRegistry>(), new HostEpochPolicy(), Mock.Of<IRangedSiegeWeaponPresentation>(),
                Mock.Of<ISiegeLadderPresentation>());
            GameThread.Run(() => AccessTools.Method(typeof(SiegeMachineStateReplicator), "RefreshMachineCache")
                .Invoke(replicator, Array.Empty<object>()), blocking: true);
            ReadField<Dictionary<int, UsableMachine>>(replicator, "machinesById")[ram.Id.Id] = ram;
            ReadField<List<UsableMachine>>(replicator, "machines").Add(ram);
            broker.Publish(this, new NetworkSiegeMachineState(ram.Id.Id, -1f, -1, -1, -1, 0f,
                true, -1, -1000f, -1000f, hostEpoch: 5, senderControllerId: "host"));
            GameThread.Run(() => { }, blocking: true);
            Assert.True(ramMovementArrived);
            Assert.False(ram.HasArrivedAtTarget);
            Assert.True(pull.IsDeactivated);
            tick.Invoke(ram, new object[] { 0.1f });
            Assert.True(ram.HasArrivedAtTarget);
            Assert.False(pull.IsDeactivated);
            Assert.True(ramMovePoint.IsDeactivated);
            Assert.Equal(8, ramDisabledNavMesh);
            Assert.Equal(0, ramStrikeReads);

            // The native seat is now usable; model the local player's completed mount, then run the real claim scan.
            var player = Uninitialized<Agent>();
            Stub(AccessTools.PropertyGetter(typeof(Agent), "IsMine"), nameof(RamVisible));
            AccessTools.Field(typeof(UsableMissionObject), "_userAgent").SetValue(pull, player);
            AccessTools.Method(typeof(SiegeMachineStateReplicator), "ScanMachineClaims").Invoke(replicator, new object[] { 0.1f });
            var claim = Assert.IsType<NetworkSiegeMachineClaim>(Assert.Single(sent));
            Assert.Equal(ram.Id.Id, claim.MachineId);
            tick.Invoke(ram, new object[] { 0.1f });
            Assert.Equal(0, ramStrikeReads);

            broker.Publish(this, new NetworkSiegeMachineAuthority(ram.Id.Id, "peer", hostEpoch: 5,
                authorityRevision: 1, senderControllerId: "host"));
            GameThread.Run(() => { }, blocking: true);
            Assert.True(SiegeMissionAuthorityGate.IsMachineSimulatedLocally(ram.Id.Id));
            tick.Invoke(ram, new object[] { 0.1f });
            Assert.Equal(1, ramStrikeReads);
            Assert.False(pull.IsDeactivated);
            Assert.True(ramMovePoint.IsDeactivated);
        }
        finally
        {
            BattleSpawnGate.EndBattle();
            BattleSpawnConfig.Enabled = oldEnabled;
            SiegeMissionAuthorityGate.IsLocalAuthority = oldHost;
            SiegeMissionAuthorityGate.IsAuthorityKnown = oldKnown;
            SiegeMissionAuthorityGate.ResetClaimedMachines();
            ramMovePoint = null;
            ramEntityOwner = null;
        }
    }

    private void Stub(MethodInfo method, string prefix)
    {
        Assert.NotNull(method);
        harmony.Patch(method, prefix: new HarmonyMethod(AccessTools.Method(typeof(SiegeMachineSimulationTests), prefix)));
    }

    private static BatteringRam CreateDestructibleRam()
    {
        var ram = Uninitialized<BatteringRam>();
        var movement = Uninitialized<SiegeWeaponMovementComponent>();
        var destruction = Uninitialized<DestructableComponent>();
        AccessTools.Property(typeof(BatteringRam), nameof(BatteringRam.MovementComponent)).SetValue(ram, movement);
        AccessTools.Property(typeof(UsableMachine), nameof(UsableMachine.StandingPoints)).SetValue(ram,
            new TaleWorlds.Library.MBList<StandingPoint>());
        AccessTools.Field(typeof(UsableMachine), "_components").SetValue(ram,
            new List<UsableMissionObjectComponent>());
        AccessTools.Field(typeof(UsableMachine), "<DestructionComponent>k__BackingField").SetValue(ram, destruction);
        destruction.HitPoint = 100f;
        return ram;
    }

    private void StubRamSnap()
    {
        Stub(AccessTools.Method(typeof(SiegeWeaponMovementComponent), "GetTotalDistanceTraveledForPathTracker"), nameof(RamTrackerDistance));
        Stub(AccessTools.Method(typeof(SiegeWeaponMovementComponent), "SetTotalDistanceTraveledForPathTracker"), nameof(RamSetDistance));
        Stub(AccessTools.Method(typeof(SiegeWeaponMovementComponent), "SetDistanceTraveledAsClient"), nameof(RamResetDistanceError));
        Stub(AccessTools.Method(typeof(SiegeWeaponMovementComponent), "SetTargetFrameForPathTracker"), nameof(RamSetTargetFrame));
        Stub(AccessTools.Method(typeof(BatteringRam), "Disable"), nameof(RamDisable));
        Stub(AccessTools.Method(typeof(DestructableComponent), "SetDestructionLevel"), nameof(RamSetDestructionLevel));
        Stub(AccessTools.Method(typeof(SiegeMachineStateReplicator), "SyncMissionSiegeWeaponHealth"), nameof(SkipSyncHealth));
    }

    private static void ResetRamStubState()
    {
        ramTrackerDistance = 0f;
        ramFrameDistance = 0f;
        ramSnapCalls = 0;
        ramDestructionCalls = 0;
        ramDisableCalls = 0;
        ramDistanceError = float.NaN;
        ramSnappedBeforeDestruction = false;
    }

#pragma warning disable SYSLIB0050
    private static T Uninitialized<T>() => (T)FormatterServices.GetUninitializedObject(typeof(T));
#pragma warning restore SYSLIB0050
    private static bool RamEntity(ScriptComponentBehavior __instance, ref WeakGameEntity __result)
    {
        ramEntityOwner = __instance;
        __result = default;
        return false;
    }
    private static bool RamVisible(ref bool __result) { __result = true; return false; }
    private static bool RamGateIntact(ref bool __result) { __result = false; return false; }
    private static bool RamTag(string __0, ref bool __result)
    {
        __result = __0 == "move" && ReferenceEquals(ramEntityOwner, ramMovePoint);
        return false;
    }
    private static bool RamScene(ref Scene __result) { __result = null; return false; }
    private static IEnumerable<CodeInstruction> RamTickWithoutNativeNavigation(
        IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var patchType = typeof(BattleSpawnGate).Assembly
            .GetType("GameInterface.Services.MapEvents.Patches.SiegeMachineAuthorityPatches");
        var patched = (IEnumerable<CodeInstruction>)AccessTools.Method(patchType, "RamOnTickTranspiler")
            .Invoke(null, new object[] { instructions, generator });
        var navigation = AccessTools.Method(typeof(Scene), "SetAbilityOfFacesWithId");
        var observer = AccessTools.Method(typeof(SiegeMachineSimulationTests), nameof(RamNavigation));
        Assert.Equal(navigation.ReturnType, observer.ReturnType);
        int replacements = 0;
        foreach (var instruction in patched)
        {
            if (instruction.Calls(navigation))
            {
                // Observe the native boundary without constructing an engine-owned Scene.
                instruction.opcode = OpCodes.Call;
                instruction.operand = observer;
                replacements++;
            }
            yield return instruction;
        }
        Assert.Equal(1, replacements);
    }
    private static int RamNavigation(Scene scene, int navMeshId, bool enabled)
    {
        Assert.Null(scene);
        Assert.False(enabled);
        ramDisabledNavMesh = navMeshId;
        return 0;
    }
    private static bool RamPointActivation(UsableMissionObject __instance, bool __0)
    {
        AccessTools.Field(typeof(UsableMissionObject), "_isDeactivated").SetValue(__instance, __0);
        return false;
    }
    private static bool RamStrikeCount(ref int __result) { ramStrikeReads++; __result = 0; return false; }
    private static bool RamMovementArrived(ref bool __result) { __result = ramMovementArrived; return false; }
    private static bool RamDistance(ref float __result) { __result = 0f; return false; }
    private static bool RamTrackerDistance(ref float __result) { __result = ramTrackerDistance; return false; }
    private static bool RamSetDistance(float __0) { ramTrackerDistance = __0; return false; }
    private static bool RamResetDistanceError(float __0)
    {
        ramDistanceError = __0 - ramTrackerDistance;
        return false;
    }
    private static bool RamSetTargetFrame()
    {
        ramFrameDistance = ramTrackerDistance;
        ramSnapCalls++;
        return false;
    }
    private static bool RamDisable() { ramDisableCalls++; return false; }
    private static bool RamSetDestructionLevel()
    {
        ramDestructionCalls++;
        ramSnappedBeforeDestruction = ramSnapCalls > 0;
        return false;
    }
    private static bool SkipSyncHealth() => false;
    private static bool RamMoveToTarget() { ramMovementArrived = true; return false; }

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(5, false, false)]
    [InlineData(0, true, false)]
    [InlineData(5, true, false)]
    [InlineData(0, true, true)]
    [InlineData(5, true, true)]
    public void HostPickupBeforePeerClaim_TransfersAmmoBeforeTheClaimantSimulates(
        int hostEpoch, bool loading, bool liveStateCompletesLoading)
    {
        using var mission = new MissionCurrentScope();
        var hostBroker = new TestMessageBroker();
        var peerBroker = new TestMessageBroker();
        var observerBroker = new TestMessageBroker();
        var hostMessages = new List<IMessage>();
        var peerMessages = new List<IMessage>();
        using var host = CreateReplica("host", true, hostEpoch, hostBroker, hostMessages);
        using var peer = CreateReplica("peer", false, hostEpoch, peerBroker, peerMessages);
        using var observer = CreateReplica("observer", false, hostEpoch, observerBroker, new List<IMessage>());
        var hostPile = RegisterPile(host);
        var peerPile = RegisterPile(peer);
        var observerPile = RegisterPile(observer);
        int id = hostPile.Id.Id;
        if (loading)
        {
            ReadField<Dictionary<int, UsableMachine>>(peer, "machinesById").Clear();
            ReadField<Dictionary<int, UsableMachine>>(observer, "machinesById").Clear();
        }
        bool previousHost = SiegeMissionAuthorityGate.IsLocalAuthority;
        try
        {
            SiegeMissionAuthorityGate.IsLocalAuthority = true;
            SiegeMissionAuthorityGate.ResetClaimedMachines();
            Broadcast(host, hostPile, true, true);
            var staleTen = Assert.IsType<NetworkSiegeMachineState>(Assert.Single(hostMessages));
            Assert.Equal(10, staleTen.StoneAmmo);
            hostMessages.Clear();

            GameThread.Run(() => hostPile.PickUpStone(), blocking: true);
            Assert.Equal(9, hostPile.AmmoCount);
            hostBroker.Publish(this, new NetworkSiegeMachineClaim(id, "peer"));
            GameThread.Run(() => { }, blocking: true);

            var grant = ProtoBuf.Serializer.DeepClone(
                Assert.IsType<NetworkSiegeMachineAuthority>(Assert.Single(hostMessages)));
            Assert.True(grant.HasStoneAmmo);
            Assert.Equal(9, grant.StoneAmmo);
            Assert.Equal(1, grant.AuthorityRevision);
            Assert.False(Capture(hostPile, true, false).HasStoneAmmo);

            ReceiveHandoff(peer, peerBroker, peerPile, true);

            SiegeMissionAuthorityGate.IsLocalAuthority = false;
            SiegeMissionAuthorityGate.SetClaimedMachines(new HashSet<int> { id }, new HashSet<int>());
            Broadcast(peer, peerPile, false, true);
            var firstPeerState = Assert.IsType<NetworkSiegeMachineState>(Assert.Single(peerMessages));
            Assert.Equal(9, firstPeerState.StoneAmmo);
            Assert.Equal(grant.AuthorityRevision, firstPeerState.AuthorityRevision);
            ReceivePeerState(firstPeerState, 9, includeObserver: false);
            peerMessages.Clear();

            SiegeMissionAuthorityGate.IsLocalAuthority = false;
            SiegeMissionAuthorityGate.SetClaimedMachines(new HashSet<int> { id }, new HashSet<int>());
            GameThread.Run(() => peerPile.PickUpStone(), blocking: true);
            Broadcast(peer, peerPile, false, true);
            var nextPeerState = Assert.IsType<NetworkSiegeMachineState>(Assert.Single(peerMessages));
            Assert.Equal(8, peerPile.AmmoCount);
            ReceivePeerState(nextPeerState, 8, includeObserver: false);

            // The observer can receive the claimant's pickup before the host's grant on another connection.
            SiegeMissionAuthorityGate.IsLocalAuthority = false;
            SiegeMissionAuthorityGate.ResetClaimedMachines();
            observerBroker.Publish(this, nextPeerState);
            GameThread.Run(() => { }, blocking: true);
            Assert.Equal(10, observerPile.AmmoCount);
            ReceiveHandoff(observer, observerBroker, observerPile, false, expectedAmmo: 8);
            ReceivePeerState(nextPeerState, 8);
            peerBroker.Publish(this, grant);
            GameThread.Run(() => { }, blocking: true);
            Assert.Equal(8, peerPile.AmmoCount);

            void ReceiveHandoff(SiegeMachineStateReplicator replicator, TestMessageBroker target,
                ManagedStonePile pile, bool ownsPile, int expectedAmmo = 9)
            {
                SiegeMissionAuthorityGate.IsLocalAuthority = false;
                SiegeMissionAuthorityGate.ResetClaimedMachines();
                target.Publish(this, grant);
                GameThread.Run(() => { }, blocking: true);
                if (loading)
                {
                    Assert.Equal(10, pile.AmmoCount);
                    Assert.False(SiegeMissionAuthorityGate.IsMachineSimulatedLocally(id));
                    ReadField<Dictionary<int, UsableMachine>>(replicator, "machinesById")[id] = pile;
                    if (liveStateCompletesLoading)
                    {
                        target.Publish(this, new NetworkSiegeMachineState(id, -1f, -1, -1, -1, -1f,
                            false, -1, -1000f, -1000f, hostEpoch: hostEpoch,
                            senderControllerId: "host", authorityRevision: grant.AuthorityRevision));
                        GameThread.Run(() => { }, blocking: true);
                    }
                    else
                    {
                        GameThread.Run(() => AccessTools.Method(typeof(SiegeMachineStateReplicator), "DrainPendingMachineStates")
                            .Invoke(replicator, Array.Empty<object>()), blocking: true);
                    }
                }
                Assert.Equal(expectedAmmo, pile.AmmoCount);
                Assert.Equal(ownsPile, SiegeMissionAuthorityGate.IsMachineSimulatedLocally(id));
                target.Publish(this, staleTen);
                GameThread.Run(() => { }, blocking: true);
                Assert.Equal(expectedAmmo, pile.AmmoCount);
            }

            void ReceivePeerState(NetworkSiegeMachineState state, int expected, bool includeObserver = true)
            {
                SiegeMissionAuthorityGate.IsLocalAuthority = true;
                SiegeMissionAuthorityGate.SetClaimedMachines(new HashSet<int>(), new HashSet<int> { id });
                hostBroker.Publish(this, state);
                GameThread.Run(() => { }, blocking: true);
                Assert.Equal(expected, hostPile.AmmoCount);
                if (!includeObserver) return;
                SiegeMissionAuthorityGate.IsLocalAuthority = false;
                SiegeMissionAuthorityGate.ResetClaimedMachines();
                observerBroker.Publish(this, state);
                GameThread.Run(() => { }, blocking: true);
                Assert.Equal(expected, observerPile.AmmoCount);
            }
        }
        finally
        {
            SiegeMissionAuthorityGate.IsLocalAuthority = previousHost;
            SiegeMissionAuthorityGate.ResetClaimedMachines();
        }

        void Broadcast(SiegeMachineStateReplicator replicator, ManagedStonePile pile, bool isHost, bool local)
        {
            GameThread.Run(() => AccessTools.Method(typeof(SiegeMachineStateReplicator), "BroadcastMachineStateIfChanged")
                .Invoke(replicator, new object[] { Capture(pile, isHost, local) }), blocking: true);
        }
    }

    [Fact]
    public void StonePileHandoff_EnablesTheNewSimulatorWhenTheAmmoMeshWriteFails()
    {
        using var mission = new MissionCurrentScope();
        using var broker = new TestMessageBroker();
        using var peer = CreateReplica("peer", false, 5, broker, new List<IMessage>());
        var pile = RegisterPile(peer);
        int updates = 0;
        pile.OnAmmoMeshUpdate = () =>
        {
            updates++;
            throw new InvalidOperationException("Native ammo mesh unavailable");
        };

        bool previousHost = SiegeMissionAuthorityGate.IsLocalAuthority;
        try
        {
            SiegeMissionAuthorityGate.IsLocalAuthority = false;
            SiegeMissionAuthorityGate.ResetClaimedMachines();
            broker.Publish(this, new NetworkSiegeMachineAuthority(pile.Id.Id, "peer", 5, 1, "host", stoneAmmo: 9));
            GameThread.Run(() => { }, blocking: true);

            Assert.Equal(1, updates);
            Assert.True(SiegeMissionAuthorityGate.IsMachineSimulatedLocally(pile.Id.Id));
        }
        finally
        {
            SiegeMissionAuthorityGate.IsLocalAuthority = previousHost;
            SiegeMissionAuthorityGate.ResetClaimedMachines();
        }
    }

    private static ManagedStonePile RegisterPile(SiegeMachineStateReplicator replicator)
    {
#pragma warning disable SYSLIB0050
        var pile = (ManagedStonePile)FormatterServices.GetUninitializedObject(typeof(ManagedStonePile));
#pragma warning restore SYSLIB0050
        AccessTools.Property(typeof(UsableMachine), nameof(UsableMachine.StandingPoints))
            .SetValue(pile, new TaleWorlds.Library.MBList<StandingPoint>());
        pile.SetAmmo(10);
        GameThread.Run(() => AccessTools.Method(typeof(SiegeMachineStateReplicator), "RefreshMachineCache")
            .Invoke(replicator, Array.Empty<object>()), blocking: true);
        ReadField<Dictionary<int, UsableMachine>>(replicator, "machinesById")[pile.Id.Id] = pile;
        return pile;
    }

    private static SiegeMachineStateReplicator CreateReplica(string controller, bool isHost, int hostEpoch,
        TestMessageBroker broker, List<IMessage> messages, List<IMessage> joinerMessages = null,
        IRangedSiegeWeaponPresentation? weaponPresentation = null)
    {
        var session = new Mock<IBattleSession>();
        session.SetupGet(value => value.OwnControllerId).Returns(controller);
        session.SetupGet(value => value.IsLocalHost).Returns(isHost);
        session.SetupGet(value => value.HostEpoch).Returns(hostEpoch);
        session.Setup(value => value.IsHostController(It.IsAny<string>()))
            .Returns((string value) => value == "host");
        var network = new Mock<IBattleNetwork>();
        network.Setup(value => value.SendAll(It.IsAny<IMessage>())).Callback<IMessage>(messages.Add);
        if (joinerMessages != null)
            network.Setup(value => value.Send("joiner", It.IsAny<IMessage>()))
                .Callback<string, IMessage>((_, message) => joinerMessages.Add(message));
        return new SiegeMachineStateReplicator(network.Object, broker, session.Object,
            Mock.Of<INetworkAgentRegistry>(), new HostEpochPolicy(), weaponPresentation ?? Mock.Of<IRangedSiegeWeaponPresentation>(),
            Mock.Of<ISiegeLadderPresentation>());
    }

    private sealed class ManagedStonePile : StonePile
    {
        public Action OnAmmoMeshUpdate { get; set; }
        public void PickUpStone() => ConsumeAmmo();
        protected override void UpdateAmmoMesh() => OnAmmoMeshUpdate?.Invoke();
        protected override void CheckAmmo() { }
    }
}
