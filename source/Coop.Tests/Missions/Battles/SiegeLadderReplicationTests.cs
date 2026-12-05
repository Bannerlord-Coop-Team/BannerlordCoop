using Autofac;
using Common;
using Common.Messaging;
using Common.Tests.Utils;
using GameInterface;
using GameInterface.Services.MapEvents;
using HarmonyLib;
using Missions;
using Missions.Battles;
using Missions.Messages;
using Moq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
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
    private readonly SiegeMachineStateReplicator sut;
    private readonly bool previousHost = SiegeMissionAuthorityGate.IsLocalAuthority;
    private readonly bool previousAuthorityKnown = SiegeMissionAuthorityGate.IsAuthorityKnown;

    private static Action<LadderState> entered;
    private static Action<PoseWrite> wrotePose;
    private static NetworkSiegeLadderAnimationState localMotion;

    public SiegeLadderReplicationTests()
    {
        mission.AsSiegeBattle();
        SiegeMissionAuthorityGate.IsLocalAuthority = false;
        SiegeMissionAuthorityGate.IsAuthorityKnown = true;
        var network = new Mock<IBattleNetwork>();
        network.Setup(n => n.SendAll(It.IsAny<IMessage>())).Callback<IMessage>(sent.Add);
        network.Setup(n => n.Send("joiner", It.IsAny<IMessage>())).Callback<string, IMessage>((_, packet) => sentToJoiner.Add(packet));
        sut = CreateReplicator(network.Object, broker, session.Object);
        localMotion = Motion(LadderAnimationState.Animated);
    }

    [Fact]
    public void NativeSetter_BroadcastsTheEnteredStatesBeforeTheNestedSetterAdvances()
    {
        BecomeHost();
        var ladder = AddLadder(LadderState.OnLand);
        Refresh(sut);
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
            Stub(typeof(SiegeLadder), "OnLadderStateChange", nameof(AdvanceNestedState), Priority.Last);
            Stub(typeof(SiegeLadder), "CalculateNavigationAndPhysics", nameof(SkipNative));

            ladder.State = LadderState.BeingRaisedStartFromGround;
            ladder.State = LadderState.BeingRaisedStopped;

            Assert.Equal(new[]
            {
                LadderState.BeingRaisedStartFromGround, LadderState.BeingRaised,
                LadderState.BeingRaisedStopped, LadderState.BeingPushedBack,
            }, sent.OfType<NetworkSiegeMachineState>().Select(packet => (LadderState)packet.LadderState));
        }
        finally
        {
            BattleSpawnGate.EndBattle();
            BattleSpawnConfig.Enabled = enabled;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Readiness_ReplaysTransitionsAndTheSpeedAnchorInArrivalOrder(bool registerAfterGrant)
    {
        StubLadder();
        if (!registerAfterGrant) AddLadder(LadderState.OnLand);
        var replay = new List<(LadderState State, float? Speed)>();
        entered = state => replay.Add((state, null));
        wrotePose = pose => replay.Add((pose.State, pose.Anchor.AnimationSpeed));

        broker.Publish(this, Transition(LadderState.BeingRaisedStartFromGround));
        broker.Publish(this, Transition(LadderState.BeingRaised));
        broker.Publish(this, Motion(LadderAnimationState.Animated, speed: TwoRaiserSpeed, sender: Claimant, revision: 1));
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
    public void CatchUp_UsesOneExactPoseBeforeReplayingTheNextTransition()
    {
        BecomeHost();
        StubLadder();
        localMotion = Motion(LadderAnimationState.PhysicallyDynamic, LadderState.BeingPushedBack);
        var ladder = AddLadder(LadderState.BeingPushedBack);
        sut.CatchUpJoiner("joiner");
        DrainGameThread();

        Assert.All(sentToJoiner.OfType<NetworkSiegeMachineState>(), packet => Assert.Equal(-1, packet.LadderState));
        var anchor = Assert.Single(sentToJoiner.OfType<NetworkSiegeLadderAnimationState>());
        Assert.Equal((int)LadderState.BeingPushedBack, anchor.LadderState);
        Assert.Equal(localMotion.AnimationProgress, anchor.AnimationProgress);

        Objects().Remove(ladder);
        SiegeMissionAuthorityGate.IsLocalAuthority = false;
        using var joinerBroker = new TestMessageBroker();
        using var joiner = CreateReplicator(Mock.Of<IBattleNetwork>(), joinerBroker, CreateSession("joiner").Object);
        var writes = new List<PoseWrite>();
        var transitions = new List<LadderState>();
        wrotePose = writes.Add;
        entered = transitions.Add;
        foreach (var packet in sentToJoiner)
        {
            if (packet is NetworkSiegeMachineAuthority decision) joinerBroker.Publish(this, decision);
            if (packet is NetworkSiegeMachineState state) joinerBroker.Publish(this, state);
            if (packet is NetworkSiegeLadderAnimationState motion) joinerBroker.Publish(this, motion);
        }
        joinerBroker.Publish(this, Transition(LadderState.FallToLand, Host, anchor.AuthorityRevision));
        DrainGameThread();
        Assert.Empty(writes);

        var replica = AddLadder(LadderState.OnLand);
        joiner.Tick(0.25f);

        AssertExactPose(anchor, Assert.Single(writes));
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
        localMotion = Motion(LadderAnimationState.PhysicallyDynamic, LadderState.BeingRaised);
        broker.Publish(this, new NetworkSiegeMachineClaim(LadderId, Claimant, isRelease: false));
        DrainGameThread();
        var grant = Assert.Single(sent.OfType<NetworkSiegeMachineAuthority>());
        Assert.Equal(Host, grant.LadderMotion.SenderControllerId);
        Assert.False(SiegeMissionAuthorityGate.IsMachineSimulatedLocally(LadderId));

        var claimantNetwork = new Mock<IBattleNetwork>();
        var outgoing = new List<IMessage>();
        claimantNetwork.Setup(n => n.SendAll(It.IsAny<IMessage>())).Callback<IMessage>(outgoing.Add);
        using var claimantBroker = new TestMessageBroker();
        using var claimant = CreateReplicator(claimantNetwork.Object, claimantBroker, CreateSession(Claimant).Object);
        SiegeMissionAuthorityGate.IsLocalAuthority = false;
        var applied = new List<PoseWrite>();
        wrotePose = applied.Add;
        claimantBroker.Publish(this, grant);
        DrainGameThread();
        AssertExactPose(grant.LadderMotion, Assert.Single(applied));
        Assert.True(SiegeMissionAuthorityGate.IsMachineSimulatedLocally(LadderId));

        ladder.State = LadderState.BeingPushedBack;
        localMotion = Motion(LadderAnimationState.PhysicallyDynamic, speed: TwoRaiserSpeed);
        // This fixture delivers the grant without a local mount request, so the existing grace applies.
        claimant.Tick(9.75f);
        claimant.Tick(2f);
        var release = Assert.Single(outgoing.OfType<NetworkSiegeMachineClaim>());
        Assert.True(release.IsRelease);
        Assert.Equal(grant.AuthorityRevision, release.LadderMotion.AuthorityRevision);
        Assert.Equal(Claimant, release.LadderMotion.SenderControllerId);
        Assert.Equal(TwoRaiserSpeed, release.LadderMotion.AnimationSpeed);
        Assert.False(SiegeMissionAuthorityGate.IsMachineSimulatedLocally(LadderId));

        SiegeMissionAuthorityGate.IsLocalAuthority = true;
        Assert.False(SiegeMissionAuthorityGate.IsMachineSimulatedLocally(LadderId));
        broker.Publish(this, release);
        DrainGameThread();
        Assert.Equal(2, applied.Count);
        AssertExactPose(release.LadderMotion, applied[1]);
        Assert.True(SiegeMissionAuthorityGate.IsMachineSimulatedLocally(LadderId));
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

    private static SiegeMachineStateReplicator CreateReplicator(IBattleNetwork network, IMessageBroker broker, IBattleSession session)
        => new(network, broker, session, Mock.Of<INetworkAgentRegistry>(), new HostEpochPolicy(), Mock.Of<IRangedSiegeWeaponPresentation>());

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

    private static NetworkSiegeLadderAnimationState Motion(LadderAnimationState mode, LadderState? state = null,
        float speed = 1f, string sender = Host, int revision = 0)
        => new(LadderId, speed, 0.45f, (int)mode, -0.53f, new MatrixFrame(Mat3.Identity, new Vec3(1f, 2f, 3f)),
            17, HostEpoch, sender, revision, state.HasValue ? (int)state.Value : -1, 2, 0.98f);

    private void StubLadder()
    {
        Stub(typeof(SiegeLadder), "OnLadderStateChange", nameof(ObserveState));
        Stub(typeof(SiegeLadder), "CalculateNavigationAndPhysics", nameof(SkipNative));
        Stub(typeof(SiegeMachineStateReplicator), "CaptureLadderAnimationState", nameof(ReadMotion));
        Stub(typeof(SiegeMachineStateReplicator), "ApplyLadderPose", nameof(ObservePose));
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

    private static bool ReadMotion(SiegeLadder ladder, bool includeState, ref NetworkSiegeLadderAnimationState __result)
    {
        __result = new NetworkSiegeLadderAnimationState(LadderId, localMotion.AnimationSpeed, localMotion.AnimationProgress,
            localMotion.AnimationState, localMotion.FallAngularSpeed, localMotion.Frame, localMotion.AnimationIndex,
            ladderState: includeState ? (int)ladder.State : -1, actionAgentCount: includeState ? localMotion.ActionAgentCount : 0,
            lastTargetDotProduct: localMotion.LastTargetDotProduct);
        return false;
    }

    private static bool ObservePose(SiegeLadder ladder, NetworkSiegeLadderAnimationState state,
        bool setFrame, bool setClip, bool setProgress)
    {
        wrotePose?.Invoke(new PoseWrite(ladder.State, state, ReadLadderField<float>(ladder, "_fallAngularSpeed"),
            ReadLadderField<int>(ladder, "_currentActionAgentCount"), setFrame && setClip && setProgress,
            SiegeMissionAuthorityGate.IsMachineSimulatedLocally(LadderId)));
        return false;
    }

    private static T ReadLadderField<T>(SiegeLadder ladder, string field)
        => (T)AccessTools.Field(typeof(SiegeLadder), field).GetValue(ladder);

    private static void AssertExactPose(NetworkSiegeLadderAnimationState anchor, PoseWrite write)
        => Assert.Equal(new PoseWrite((LadderState)anchor.LadderState, anchor, anchor.FallAngularSpeed,
            anchor.ActionAgentCount, Exact: true, SimulatedLocally: false), write);

    private static void Refresh(SiegeMachineStateReplicator replicator)
        => AccessTools.Method(typeof(SiegeMachineStateReplicator), "RefreshMachineCache").Invoke(replicator, null);

    private static bool SkipNative() => false;
    private static void DrainGameThread() => GameThread.Run(() => { }, blocking: true);

    public void Dispose()
    {
        harmony.UnpatchAll(harmony.Id);
        entered = null;
        wrotePose = null;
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

    /// <summary>The state captured immediately before the native pose write.</summary>
    private readonly record struct PoseWrite(LadderState State, NetworkSiegeLadderAnimationState Anchor, float FallSpeed,
        int UserCount, bool Exact, bool SimulatedLocally);
}
