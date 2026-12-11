using Common;
using Common.Messaging;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.Mock;
using E2E.Tests.Environment.MockEngine;
using Missions;
using Missions.Agents.Packets;
using Missions.Messages;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>Exercises crouch changes through the serialized battle action stream.</summary>
public class BattleCrouchSyncTests : MissionTestEnvironment
{
    public BattleCrouchSyncTests(ITestOutputHelper output) : base(output) { }

    private const Agent.EventControlFlag Walk = Agent.EventControlFlag.Walk;

    private EnvironmentInstance owner = null!;
    private EnvironmentInstance observer = null!;
    private ICoopMissionComponent ownerComponent = null!;
    private ICoopMissionComponent observerComponent = null!;
    private MirrorAgent ownerMirror = null!;
    private MirrorAgent puppetMirror = null!;

    [Fact]
    public void CrouchAndStandWithoutAnActionChangeReachTheObserver()
    {
        using var fixture = new MissionEngineFixture();
        ConnectBattle(fixture);

        PublishStance(crouching: true, Walk | Agent.EventControlFlag.Crouch);
        AssertPuppetStance(crouching: true, Walk | Agent.EventControlFlag.Crouch);
        observer.Call(() => puppetMirror.EventControlFlags &= ~Agent.EventControlFlag.Crouch);
        AssertPuppetStance(crouching: true, Walk);

        PublishStance(crouching: false);
        AssertPuppetStance(crouching: false, Walk);
        observer.Call(() =>
        {
            observerComponent.AgentMovementHandler.Interpolator.Tick(1f / 60f);
            Assert.Equal(AgentMovementLockedState.FrameLocked, puppetMirror.MovementLockedState);
        });
    }

    [Fact]
    public void CrouchWaitsForTheReplicatedDismount()
    {
        using var fixture = new MissionEngineFixture();
        ConnectBattle(fixture, (mission, puppet, _) => mission.SpawnMount(puppet));

        PublishStance(crouching: true, Walk | Agent.EventControlFlag.Crouch);
        AssertPuppetStance(crouching: false, Walk);
        owner.Call(() =>
        {
            ownerComponent.AgentMovementHandler.PollMovement(0f);
            Assert.Single(owner.Resolve<MockBattleNetwork>().NetworkSentPackets.GetPackets<MovementPacket>());
        });

        AssertPuppetStance(crouching: true, Walk | Agent.EventControlFlag.Crouch);
        observer.Call(() => Assert.Null(puppetMirror.MountAgent));
    }

    [Fact]
    public void CrouchWaitsForThePuppetToLeaveWater()
    {
        using var fixture = new MissionEngineFixture();
        ConnectBattle(fixture, (_, _, mirror) => mirror.IsInWater = true);

        PublishStance(crouching: true, Walk | Agent.EventControlFlag.Crouch);
        AssertPuppetStance(crouching: false, Walk);
        observer.Call(() => puppetMirror.IsInWater = false);

        AssertPuppetStance(crouching: true, Walk | Agent.EventControlFlag.Crouch);
    }

    [Fact]
    public void CrouchedPuppetFollowsMovementWithoutFrameSeek()
    {
        using var fixture = new MissionEngineFixture();
        ConnectBattle(fixture);

        PublishStance(crouching: true);
        AssertPuppetStance(crouching: true, Agent.EventControlFlag.Crouch);
        observer.Call(() =>
        {
            // The headless agent does not run the native tick that consumes this event.
            puppetMirror.CrouchMode = true;
            puppetMirror.EventControlFlags = Agent.EventControlFlag.None;
        });

        WalkThreeMeters();

        PublishStance(crouching: false);
        AssertPuppetStance(crouching: false, Agent.EventControlFlag.Stand);
    }

    private void ConnectBattle(MissionEngineFixture fixture, Action<MockMission, Agent, MirrorAgent>? configurePuppet = null)
    {
        owner = Clients.First();
        observer = Clients.Skip(1).First();
        SetControllerId(owner, "owner");
        SetControllerId(observer, "observer");
        var agentId = Guid.NewGuid();
        const string battleId = "crouch-test";

        observer.Call(() =>
        {
            var mission = CreateConnectedMission(fixture, observer, battleId);
            observerComponent = observer.Resolve<ICoopMissionComponent>();
            observer.Resolve<IMessageBroker>().Publish(this, new NetworkMissionPeerEntered("owner", battleId));
            Agent puppet = mission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop)
                .Controller(AgentControllerType.None));
            Assert.True(observerComponent.AgentRegistry.TryRegisterAgent("owner", agentId, puppet));
            Assert.True(AgentMirror.TryGet(puppet, out puppetMirror));
            puppetMirror.ScriptedFlags = Agent.AIScriptedFrameFlags.NoAttack;
            configurePuppet?.Invoke(mission, puppet, puppetMirror);
            if (!puppet.HasMount)
                observerComponent.AgentMovementHandler.Interpolator.SetRiderTarget(
                    puppet, new global::Missions.Agents.Packets.AgentData(puppet));
        });
        owner.Call(() =>
        {
            var mission = CreateConnectedMission(fixture, owner, battleId);
            ownerComponent = owner.Resolve<ICoopMissionComponent>();
            owner.Resolve<IMessageBroker>().Publish(this, new NetworkMissionPeerEntered("observer", battleId));
            Agent player = mission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop)
                .Controller(AgentControllerType.Player));
            Assert.True(ownerComponent.AgentRegistry.TryRegisterAgent("owner", agentId, player));
            Assert.True(AgentMirror.TryGet(player, out ownerMirror));
            ownerComponent.AgentActionHandler.PollActionsAfterNativeTick();
        });
    }

    private void WalkThreeMeters()
    {
        const float stepSeconds = 0.25f;
        const int steps = 8;
        var velocity = new Vec3(1.5f, 0f, 0f);
        Vec3 start = default;
        int teleports = 0;
        observer.Call(() =>
        {
            start = puppetMirror.Position;
            teleports = puppetMirror.TeleportToPositionCalls;
        });

        for (int step = 0; step < steps; step++)
        {
            owner.Call(() =>
            {
                ownerMirror.MovementDirection = velocity.AsVec2.Normalized();
                ownerMirror.RealGlobalVelocity = velocity;
                ownerMirror.InputVector = new Vec2(0f, 1f);
                ownerMirror.MovementFlags = Agent.MovementControlFlag.Forward;
                ownerMirror.Position += velocity * stepSeconds;
                ownerComponent.AgentMovementHandler.PollMovement(stepSeconds);
            });
            observer.Call(() =>
            {
                GameThread.Run(() => { }, blocking: true);
                observerComponent.AgentMovementHandler.Interpolator.Tick(stepSeconds);
                observerComponent.AgentActionHandler.RefreshRemoteGuardStatesAfterMovement();

                Assert.True(puppetMirror.CrouchMode);
                Assert.Equal(AgentMovementLockedState.None, puppetMirror.MovementLockedState);
                Assert.True(puppetMirror.MovementFlags.HasFlag(Agent.MovementControlFlag.Forward));
                // Advance the headless puppet using the replicated direction and throttle.
                float speed = puppetMirror.InputVector.y * puppetMirror.MaximumForwardUnlimitedSpeed;
                Vec2 direction = puppetMirror.MovementDirection;
                puppetMirror.Position += new Vec3(direction.x, direction.y, 0f) * (speed * stepSeconds);
            });
        }

        observer.Call(() =>
        {
            Vec3 expected = start + velocity * (stepSeconds * steps);
            Assert.InRange(puppetMirror.Position.Distance(expected), 0f, 0.1f);
            Assert.Equal(teleports, puppetMirror.TeleportToPositionCalls);
        });
    }

    private void PublishStance(bool crouching, Agent.EventControlFlag inputs = Agent.EventControlFlag.None)
    {
        owner.Call(() =>
        {
            var sent = owner.Resolve<MockBattleNetwork>().NetworkSentPackets;
            sent.Packets.Clear();
            ownerMirror.CrouchMode = crouching;
            ownerMirror.EventControlFlags = inputs;
            var actions = ownerComponent.AgentActionHandler;
            actions.PollActionsAfterNativeTick();
            actions.PollActionsAfterNativeTick();
            AgentActionData snapshot = Assert.Single(Assert.Single(sent.GetPackets<AgentActionPacket>()).Actions);
            Assert.Equal(crouching, snapshot.CrouchMode);
            Assert.Equal(0u, snapshot.EventFlag & (uint)(Agent.EventControlFlag.Crouch | Agent.EventControlFlag.Stand));
        });
    }

    private void AssertPuppetStance(bool crouching, Agent.EventControlFlag expectedEvents) =>
        observer.Call(() =>
        {
            GameThread.Run(() => { }, blocking: true);
            observerComponent.AgentMovementHandler.Interpolator.Tick(1f / 60f);
            observerComponent.AgentActionHandler.RefreshRemoteGuardStatesAfterMovement();

            if (crouching)
                Assert.Equal(AgentMovementLockedState.None, puppetMirror.MovementLockedState);
            Agent.AIScriptedFrameFlags expectedScriptedFlags = Agent.AIScriptedFrameFlags.NoAttack;
            if (crouching) expectedScriptedFlags |= Agent.AIScriptedFrameFlags.Crouch;
            Assert.Equal(expectedScriptedFlags, puppetMirror.ScriptedFlags);
            Assert.Equal(expectedEvents, puppetMirror.EventControlFlags);
        });
}
