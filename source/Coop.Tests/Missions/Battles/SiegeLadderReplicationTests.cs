using Autofac;
using Common;
using Common.Messaging;
using Common.Tests.Utils;
using GameInterface;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages;
using HarmonyLib;
using Missions;
using Missions.Battles;
using Missions.Messages;
using Moq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Xunit;
using LadderState = TaleWorlds.MountAndBlade.SiegeLadder.LadderState;
using LadderAnimationState = TaleWorlds.MountAndBlade.SiegeLadder.LadderAnimationState;

namespace Coop.Tests.Missions.Battles;

/// <summary>Exercises native transition capture and the ladder receive paths around authority changes.</summary>
[Collection("Mission.Current")]
public sealed class SiegeLadderReplicationTests : IDisposable
{
    private const int LadderId = 31;
    private const int HostEpoch = 5;
    private const string Host = "host";
    private const string Claimant = "claimant";
    private const float TwoRaiserSpeed = 1.41421356f;

    private readonly MissionCurrentScope mission = new();
    private readonly TestMessageBroker broker = new();
    private readonly Mock<IBattleSession> session = CreateSession("observer");
    private readonly Harmony harmony = new("coop.tests.siege-ladder-replication");
    private readonly List<IMessage> sent = new();
    private readonly List<IMessage> sentToJoiner = new();
    private readonly Mock<ISiegeLadderPresentation> presentation = new();
    private readonly SiegeMachineStateReplicator sut;
    private readonly bool previousHost = SiegeMissionAuthorityGate.IsLocalAuthority;
    private readonly bool previousAuthorityKnown = SiegeMissionAuthorityGate.IsAuthorityKnown;

    private static Action<LadderState> entered;
    private SiegeLadderMotion localMotion = Motion(LadderAnimationState.Animated);

    public SiegeLadderReplicationTests()
    {
        Stub(typeof(ScriptComponentBehavior), "CacheEditableFieldsForAllScriptComponents", nameof(SkipNative));
        mission.AsSiegeBattle();
        SiegeMissionAuthorityGate.IsLocalAuthority = false;
        SiegeMissionAuthorityGate.IsAuthorityKnown = true;
        var network = new Mock<IBattleNetwork>();
        network.Setup(n => n.SendAll(It.IsAny<IMessage>())).Callback<IMessage>(sent.Add);
        network.Setup(n => n.Send("joiner", It.IsAny<IMessage>())).Callback<string, IMessage>((_, packet) => sentToJoiner.Add(packet));
        sut = CreateReplicator(network.Object, broker, session.Object);
        presentation.Setup(p => p.CaptureMotion(It.IsAny<SiegeLadder>())).Returns(() => localMotion);
        presentation.Setup(p => p.CapturePose(It.IsAny<SiegeLadder>()))
            .Returns((SiegeLadder ladder) => new SiegeLadderPose(localMotion, (int)ladder.State, 2));
    }

    [Fact]
    public void NativeSetter_BroadcastsTheEnteredStatesBeforeTheNestedSetterAdvances()
    {
        BecomeHost();
        var ladder = AddLadder(LadderState.OnLand);
        WithLadderAuthorityPatches(() =>
        {
            Stub(typeof(SiegeLadder), "OnLadderStateChange", nameof(AdvanceNestedState), Priority.Last);
            Stub(typeof(SiegeLadder), "CalculateNavigationAndPhysics", nameof(SkipNative));

            ladder.State = LadderState.BeingRaisedStartFromGround;
            ladder.State = LadderState.BeingRaisedStopped;

            Assert.Equal(new[]
            {
                LadderState.BeingRaisedStartFromGround, LadderState.BeingRaised,
                LadderState.BeingRaisedStopped, LadderState.BeingPushedBack,
            }, sent.OfType<NetworkSiegeMachineState>().Select(packet => (LadderState)packet.LadderState));
        });
    }

    [Fact]
    public void SecondRaiser_SendsAMotionAnchorFromTheSameTick()
    {
        BecomeHost();
        var ladder = AddLadder(LadderState.BeingRaised);
        var raiserCount = AccessTools.Field(typeof(SiegeLadder), "_currentActionAgentCount");
        raiserCount.SetValue(ladder, 1);
        presentation.Setup(p => p.CaptureMotion(ladder)).Returns(() => localMotion with
        {
            AnimationSpeed = (int)raiserCount.GetValue(ladder) == 2 ? TwoRaiserSpeed : 1f,
        });

        WithLadderAuthorityPatches(() =>
        {
            Stub(typeof(SiegeLadder), "OnTick", nameof(AddSecondRaiser), Priority.Last);

            AccessTools.DeclaredMethod(typeof(SiegeLadder), "OnTick").Invoke(ladder, new object[] { 0.016f });

            var anchor = Assert.Single(sent.OfType<NetworkSiegeLadderAnimationState>());
            Assert.Equal(TwoRaiserSpeed, anchor.Motion.AnimationSpeed);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BufferedLadderUpdates_ReplayInArrivalOrderOnceGrantedAndRegistered(bool registerAfterGrant)
    {
        StubLadder();
        if (!registerAfterGrant) AddLadder(LadderState.OnLand);
        var replay = new List<(LadderState State, float? Speed)>();
        entered = state => replay.Add((state, null));
        presentation.Setup(p => p.CorrectMotion(It.IsAny<SiegeLadder>(), It.IsAny<SiegeLadderMotion>()))
            .Callback((SiegeLadder ladder, SiegeLadderMotion motion) => replay.Add((ladder.State, motion.AnimationSpeed)));

        broker.Publish(this, Transition(LadderState.BeingRaisedStartFromGround));
        broker.Publish(this, Transition(LadderState.BeingRaised));
        broker.Publish(this, Anchor(Motion(LadderAnimationState.Animated, TwoRaiserSpeed), Claimant, 1));
        broker.Publish(this, Transition(LadderState.BeingRaisedStopped));
        broker.Publish(this, Transition(LadderState.BeingPushedBack));
        broker.Publish(this, Transition(LadderState.FallToLand));
        broker.Publish(this, Transition(LadderState.OnLand));
        DrainGameThread();
        Assert.Empty(replay);

        broker.Publish(this, new NetworkSiegeMachineAuthority(LadderId, Claimant, HostEpoch, 1, Host));
        DrainGameThread();
        if (registerAfterGrant)
        {
            Assert.Empty(replay);
            AddLadder(LadderState.OnLand);
            sut.Tick(0.25f);
        }

        Assert.Equal(new (LadderState, float?)[]
        {
            (LadderState.BeingRaisedStartFromGround, null), (LadderState.BeingRaised, null),
            (LadderState.BeingRaised, TwoRaiserSpeed), (LadderState.BeingRaisedStopped, null),
            (LadderState.BeingPushedBack, null), (LadderState.FallToLand, null), (LadderState.OnLand, null),
        }, replay);
    }

    [Fact]
    [Trait("Requirement", "BR-102")]
    public void MotionAnchor_CarriesTheKnownAuthorityAndCapturedMotion()
    {
        var ladder = AddLadder(LadderState.BeingRaised);
        broker.Publish(this, new NetworkSiegeMachineAuthority(LadderId, "observer", HostEpoch + 1, 3, "next-host"));
        DrainGameThread();

        broker.Publish(this, new SiegeLadderMotionChanged(ladder));

        var anchor = Assert.Single(sent.OfType<NetworkSiegeLadderAnimationState>());
        Assert.Equal(localMotion, anchor.Motion);
        Assert.Equal(LadderId, anchor.LadderId);
        Assert.Equal(HostEpoch + 1, anchor.HostEpoch);
        Assert.Equal(3, anchor.AuthorityRevision);
        Assert.Equal("observer", anchor.SenderControllerId);
    }

    [Fact]
    public void MovingLadder_ResendsMotionAfterOneSecondOfMissionTicks()
    {
        AddLadder(LadderState.BeingRaised);
        broker.Publish(this, new NetworkSiegeMachineAuthority(LadderId, "observer", HostEpoch, 1, Host));
        DrainGameThread();

        sut.Tick(0.25f);
        var first = Assert.Single(sent.OfType<NetworkSiegeLadderAnimationState>());

        sut.Tick(0.75f);
        Assert.Same(first, Assert.Single(sent.OfType<NetworkSiegeLadderAnimationState>()));

        sut.Tick(0.25f);
        var resent = sent.OfType<NetworkSiegeLadderAnimationState>().Skip(1);
        Assert.Equal(first.Motion, Assert.Single(resent).Motion);
    }

    [Fact]
    public void InstallPose_FallingLadderUsesTheSimulatorsLocalTarget()
    {
        StubLadder();
        Stub(typeof(WeakGameEntity), nameof(WeakGameEntity.SetGlobalFrame), nameof(SkipNative));
        var setClip = AccessTools.Method(typeof(MBSkeletonExtensions), nameof(MBSkeletonExtensions.SetAnimationAtChannel),
            new[] { typeof(Skeleton), typeof(int), typeof(int), typeof(float), typeof(float), typeof(float) });
        harmony.Patch(setClip, prefix: new HarmonyMethod(typeof(SiegeLadderReplicationTests), nameof(SkipNative)));
        var ladder = AddLadder(LadderState.OnLand);
        var ladderObject = (SynchedMissionObject)FormatterServices.GetUninitializedObject(typeof(SynchedMissionObject));
        AccessTools.Field(typeof(SiegeLadder), "_ladderObject").SetValue(ladder, ladderObject);
        var motion = Motion(LadderAnimationState.PhysicallyDynamic) with { AnimationIndex = -1 };

        new SiegeLadderPresentation().InstallPose(ladder, new SiegeLadderPose(motion, (int)LadderState.BeingPushedBack, 0));

        var frame = AccessTools.Field(typeof(SynchedMissionObject), "_lastSynchedFrame").GetValue(ladderObject);
        Assert.Equal(motion.LocalSmoothStepTarget, Assert.IsType<MatrixFrame>(frame).origin);
        Assert.False(ladderObject.SynchronizeCompleted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CatchUp_UsesOneExactPoseBeforeReplayingTheNextTransition(bool registeredWhileLoading)
    {
        BecomeHost();
        StubLadder();
        localMotion = Motion(LadderAnimationState.PhysicallyDynamic);
        var ladder = AddLadder(LadderState.BeingPushedBack);
        sut.CatchUpJoiner("joiner");
        DrainGameThread();

        Assert.Empty(sentToJoiner.OfType<NetworkSiegeLadderAnimationState>());
        var snapshot = Assert.Single(sentToJoiner.OfType<NetworkSiegeMachineState>());
        Assert.Equal(-1, snapshot.LadderState);
        var pose = Assert.IsType<SiegeLadderPose>(snapshot.LadderPose);
        Assert.Equal((int)LadderState.BeingPushedBack, pose.State);
        Assert.Equal(localMotion, pose.Motion);

        Objects().Remove(ladder);
        if (registeredWhileLoading) mission.SetState(Mission.State.Initializing);
        var replica = registeredWhileLoading ? AddLadder(LadderState.OnLand) : null;
        SiegeMissionAuthorityGate.IsLocalAuthority = false;
        using var joinerBroker = new TestMessageBroker();
        using var joiner = CreateReplicator(Mock.Of<IBattleNetwork>(), joinerBroker, CreateSession("joiner").Object);
        var writes = new List<PoseWrite>();
        var transitions = new List<LadderState>();
        ObservePoseInstalls(writes);
        entered = transitions.Add;
        foreach (var packet in sentToJoiner)
        {
            if (packet is NetworkSiegeMachineAuthority decision) joinerBroker.Publish(this, decision);
            if (packet is NetworkSiegeMachineState state) joinerBroker.Publish(this, state);
            if (packet is NetworkSiegeLadderAnimationState motion) joinerBroker.Publish(this, motion);
        }
        joinerBroker.Publish(this, Transition(LadderState.FallToLand, Host, snapshot.AuthorityRevision));
        DrainGameThread();
        Assert.Empty(writes);
        Assert.Empty(transitions);

        replica ??= AddLadder(LadderState.OnLand);
        mission.SetState(Mission.State.Continuing);
        joiner.Tick(0.25f);

        Assert.Equal(new PoseWrite(pose, SimulatedLocally: false, CaptureSuppressed: true), Assert.Single(writes));
        Assert.Equal(new[] { LadderState.BeingPushedBack, LadderState.FallToLand }, transitions);
        Assert.Equal(LadderState.FallToLand, replica.State);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RegistrationBetweenSnapshots_AppliesBothHostDamageAndTheClaimantsTransition(bool hostFirst)
    {
        StubLadder();
        broker.Publish(this, new NetworkSiegeMachineAuthority(LadderId, Claimant, HostEpoch, 1, Host));
        var hostState = new NetworkSiegeMachineState(LadderId, 42.5f, -1, -1, -1, -1f, false,
            -1, -1000f, -1000f, HostEpoch, senderControllerId: Host, authorityRevision: 1);
        var claimantState = Transition(LadderState.BeingRaisedStartFromGround);
        broker.Publish(this, hostFirst ? hostState : claimantState);
        DrainGameThread();

        var ladder = AddLadder(LadderState.OnLand);
        var destruction = (DestructableComponent)FormatterServices.GetUninitializedObject(typeof(DestructableComponent));
        destruction.MaxHitPoint = 100f;
        AccessTools.Field(typeof(DestructableComponent), "_hitPoint").SetValue(destruction, 100f);
        AccessTools.Field(typeof(UsableMachine), "<DestructionComponent>k__BackingField").SetValue(ladder, destruction);
        AccessTools.Field(typeof(Mission), "<MissionBehaviors>k__BackingField").SetValue(mission.Instance, new List<MissionBehavior>());

        broker.Publish(this, hostFirst ? claimantState : hostState);
        DrainGameThread();

        Assert.Equal(42.5f, destruction.HitPoint);
        Assert.Equal(LadderState.BeingRaisedStartFromGround, ladder.State);
    }

    [Fact]
    public void GrantAndIdleRelease_RestoreTheirPosesBeforeEnablingEachSimulator()
    {
        BecomeHost();
        StubLadder();
        var ladder = AddLadder(LadderState.BeingRaised);
        localMotion = Motion(LadderAnimationState.PhysicallyDynamic);
        broker.Publish(this, new NetworkSiegeMachineClaim(LadderId, Claimant));
        DrainGameThread();
        var grant = Assert.Single(sent.OfType<NetworkSiegeMachineAuthority>());
        Assert.Equal(Host, grant.SenderControllerId);
        Assert.Equal((int)LadderState.BeingRaised, grant.LadderPose.State);
        Assert.Equal(localMotion, grant.LadderPose.Motion);
        Assert.False(SiegeMissionAuthorityGate.IsMachineSimulatedLocally(LadderId));

        var claimantNetwork = new Mock<IBattleNetwork>();
        var outgoing = new List<IMessage>();
        claimantNetwork.Setup(n => n.SendAll(It.IsAny<IMessage>())).Callback<IMessage>(outgoing.Add);
        using var claimantBroker = new TestMessageBroker();
        using var claimant = CreateReplicator(claimantNetwork.Object, claimantBroker, CreateSession(Claimant).Object);
        SiegeMissionAuthorityGate.IsLocalAuthority = false;
        var applied = new List<PoseWrite>();
        ObservePoseInstalls(applied);
        claimantBroker.Publish(this, grant);
        DrainGameThread();
        Assert.Equal(new PoseWrite(grant.LadderPose, SimulatedLocally: false, CaptureSuppressed: true), Assert.Single(applied));
        Assert.True(SiegeMissionAuthorityGate.IsMachineSimulatedLocally(LadderId));

        ladder.State = LadderState.BeingPushedBack;
        localMotion = Motion(LadderAnimationState.PhysicallyDynamic, TwoRaiserSpeed);
        // This fixture delivers the grant without a local mount request, so the existing grace applies.
        claimant.Tick(9.75f);
        claimant.Tick(2f);
        var release = Assert.Single(outgoing.OfType<NetworkSiegeMachineClaim>());
        Assert.True(release.IsRelease);
        Assert.Equal(grant.HostEpoch, release.HostEpoch);
        Assert.Equal(grant.AuthorityRevision, release.AuthorityRevision);
        Assert.Equal(Claimant, release.ControllerId);
        Assert.Equal(TwoRaiserSpeed, release.LadderPose.Motion.AnimationSpeed);
        Assert.False(SiegeMissionAuthorityGate.IsMachineSimulatedLocally(LadderId));

        SiegeMissionAuthorityGate.IsLocalAuthority = true;
        Assert.False(SiegeMissionAuthorityGate.IsMachineSimulatedLocally(LadderId));
        broker.Publish(this, release);
        DrainGameThread();
        Assert.Equal(2, applied.Count);
        Assert.Equal(new PoseWrite(release.LadderPose, SimulatedLocally: false, CaptureSuppressed: true), applied[1]);
        Assert.True(SiegeMissionAuthorityGate.IsMachineSimulatedLocally(LadderId));
    }

    [Fact]
    public void FailedLadderAnchor_DoesNotBlockTheNextBufferedTransition()
    {
        StubLadder();
        broker.Publish(this, new NetworkSiegeMachineAuthority(LadderId, Claimant, HostEpoch, 1, Host));
        var anchor = Anchor(Motion(LadderAnimationState.Animated), Claimant, 1);
        broker.Publish(this, anchor);
        broker.Publish(this, Transition(LadderState.FallToLand));
        DrainGameThread();

        presentation.Setup(p => p.CorrectMotion(It.IsAny<SiegeLadder>(), anchor.Motion))
            .Throws(new InvalidOperationException("Native animation unavailable"));
        var ladder = AddLadder(LadderState.BeingPushedBack);
        sut.Tick(0.25f);
        sut.Tick(0.25f);

        Assert.Equal(LadderState.FallToLand, ladder.State);
        presentation.Verify(p => p.CorrectMotion(ladder, anchor.Motion), Times.Once);
    }

    private void BecomeHost()
    {
        session.SetupGet(s => s.OwnControllerId).Returns(Host);
        session.SetupGet(s => s.IsLocalHost).Returns(true);
        SiegeMissionAuthorityGate.IsLocalAuthority = true;
    }

    private static Mock<IBattleSession> CreateSession(string controller)
    {
        var session = new Mock<IBattleSession>();
        session.SetupGet(s => s.InstanceId).Returns("ladder-battle");
        session.SetupGet(s => s.OwnControllerId).Returns(controller);
        session.SetupGet(s => s.HostEpoch).Returns(HostEpoch);
        session.Setup(s => s.IsHostController(Host)).Returns(true);
        return session;
    }

    private SiegeMachineStateReplicator CreateReplicator(IBattleNetwork network, IMessageBroker broker, IBattleSession session)
        => new(network, broker, session, Mock.Of<INetworkAgentRegistry>(), new HostEpochPolicy(),
            Mock.Of<IRangedSiegeWeaponPresentation>(), presentation.Object);

    private SiegeLadder AddLadder(LadderState state)
    {
        var ladder = (SiegeLadder)FormatterServices.GetUninitializedObject(typeof(ActiveLadder));
        AccessTools.Property(typeof(MissionObject), nameof(MissionObject.Id)).SetValue(ladder, new MissionObjectId(LadderId, false));
        AccessTools.Property(typeof(UsableMachine), nameof(UsableMachine.StandingPoints)).SetValue(ladder, new MBList<StandingPoint>());
        AccessTools.Field(typeof(SiegeLadder), "_state").SetValue(ladder, state);
        Objects().Add(ladder);
        return ladder;
    }

    private MBList<MissionObject> Objects()
        => (MBList<MissionObject>)AccessTools.Field(typeof(Mission), "_missionObjects").GetValue(mission.Instance);

    private static NetworkSiegeMachineState Transition(LadderState state, string sender = Claimant, int revision = 1)
        => new(LadderId, -1f, -1, -1, (int)state, -1f, false, -1, -1000f, -1000f,
            HostEpoch, senderControllerId: sender, authorityRevision: revision);

    private static SiegeLadderMotion Motion(LadderAnimationState mode, float speed = 1f)
        => new(speed, 0.45f, (int)mode, -0.53f, new MatrixFrame(Mat3.Identity, new Vec3(1f, 2f, 3f)),
            17, 0.98f, new Vec3(-2f, 0.5f, 4f));

    private static NetworkSiegeLadderAnimationState Anchor(SiegeLadderMotion motion, string sender, int revision)
        => new(LadderId, motion, HostEpoch, sender, revision);

    private void ObservePoseInstalls(List<PoseWrite> writes)
    {
        presentation.Setup(p => p.InstallPose(It.IsAny<SiegeLadder>(), It.IsAny<SiegeLadderPose>()))
            .Callback((SiegeLadder ladder, SiegeLadderPose pose) =>
            {
                ladder.State = (LadderState)pose.State;
                writes.Add(new PoseWrite(pose, SiegeMissionAuthorityGate.IsMachineSimulatedLocally(LadderId),
                    SiegeMissionAuthorityGate.SuppressCapture));
            });
    }

    private void StubLadder()
    {
        Stub(typeof(SiegeLadder), "OnLadderStateChange", nameof(ObserveState));
        Stub(typeof(SiegeLadder), "CalculateNavigationAndPhysics", nameof(SkipNative));
    }

    private void WithLadderAuthorityPatches(Action run)
    {
        bool enabled = BattleSpawnConfig.Enabled;
        try
        {
            BattleSpawnConfig.Enabled = true;
            BattleSpawnGate.BeginBattle(session.Object.InstanceId);
            var builder = new ContainerBuilder();
            builder.RegisterInstance(broker).As<IMessageBroker>().ExternallyOwned();
            using var scope = builder.Build();
            using var active = ContainerProvider.UseContainerThreadSafe(scope);
            var patchType = typeof(BattleSpawnGate).Assembly
                .GetType("GameInterface.Services.MapEvents.Patches.SiegeLadderAuthorityPatches");
            harmony.CreateClassProcessor(patchType).Patch();
            run();
        }
        finally
        {
            BattleSpawnGate.EndBattle();
            BattleSpawnConfig.Enabled = enabled;
        }
    }

    private void Stub(Type type, string method, string prefix, int priority = Priority.Normal)
        => harmony.Patch(AccessTools.Method(type, method), prefix: new HarmonyMethod(typeof(SiegeLadderReplicationTests), prefix)
        {
            priority = priority,
        });

    private static bool AdvanceNestedState(SiegeLadder __instance)
    {
        if (__instance.State == LadderState.BeingRaisedStartFromGround) __instance.State = LadderState.BeingRaised;
        else if (__instance.State == LadderState.BeingRaisedStopped) __instance.State = LadderState.BeingPushedBack;
        return false;
    }

    private static bool ObserveState(SiegeLadder __instance)
    {
        entered?.Invoke(__instance.State);
        return false;
    }

    private static bool AddSecondRaiser(SiegeLadder __instance)
    {
        AccessTools.Field(typeof(SiegeLadder), "_currentActionAgentCount").SetValue(__instance, 2);
        return false;
    }

    private static bool SkipNative() => false;
    private static void DrainGameThread() => GameThread.Run(() => { }, blocking: true);

    public void Dispose()
    {
        harmony.UnpatchAll(harmony.Id);
        entered = null;
        sut.Dispose();
        broker.Dispose();
        mission.Dispose();
        SiegeMissionAuthorityGate.IsLocalAuthority = previousHost;
        SiegeMissionAuthorityGate.IsAuthorityKnown = previousAuthorityKnown;
        SiegeMissionAuthorityGate.ResetClaimedMachines();
    }

    /// <summary>A managed ladder that can advance the release timer without a native entity.</summary>
    private sealed class ActiveLadder : SiegeLadder
    {
        public override bool IsDeactivated => false;
    }

    /// <summary>The pose and authority observed when the presenter is asked to install it.</summary>
    private readonly record struct PoseWrite(SiegeLadderPose Pose, bool SimulatedLocally, bool CaptureSuppressed);
}
