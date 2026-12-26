using Common.Messaging;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Mock;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.MapEvents.Messages;
using Missions;
using Missions.Agents.Packets;
using Missions.Battles;
using Missions.Messages;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Xunit;
using Xunit.Abstractions;
using AgentData = Missions.Agents.Packets.AgentData;

namespace E2E.Tests.Services.Missions;

/// <summary>Compares charge damage with the visible rider position under independent movement and hit delays.</summary>
public class BattleChargeTimingTests : MissionTestEnvironment
{
    public BattleChargeTimingTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData(10, 0, 100, false)]
    [InlineData(20, 0, 100, false)]
    [InlineData(10, 1200, 100, true)]
    [InlineData(20, 1200, 100, true)]
    [InlineData(10, 0, 1400, true)]
    public void RoutedCharge_LandsOnceAtExpectedVisibleDistance(int hz, int gapMs, int damageMs, bool expectDistant)
    {
        const int frameMs = 25;
        const float dt = frameMs / 1000f;
        const float speed = 14f;
        using var fixture = new MissionEngineFixture();
        var source = Clients.First();
        var owner = Clients.Last();
        SetControllerId(source, "source");
        SetControllerId(owner, "owner");
        var clock = source.Resolve<IVirtualNetworkScheduler>();
        var victimId = Guid.NewGuid();
        var riderId = Guid.NewGuid();
        var horseId = Guid.NewGuid();
        Agent rider = null!, horse = null!, target = null!, victim = null!, puppet = null!;
        CoopBattleController sender = null!, receiver = null!;
        foreach (var peer in Clients)
        {
            peer.Call(() =>
            {
                bool sending = peer == source;
                var mission = CreateConnectedMission(fixture, peer, "sandbox");
                var controller = peer.Resolve<CoopBattleController>();
                peer.Resolve<IMessageBroker>().Publish(this,
                    new NetworkMissionPeerEntered(sending ? "owner" : "source", "sandbox"));
                var registry = peer.Resolve<INetworkAgentRegistry>();
                var cavalry = mission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop)
                    .Controller(sending ? AgentControllerType.AI : AgentControllerType.None));
                var mount = mission.SpawnMount(cavalry);
                var foot = mission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop)
                    .Controller(sending ? AgentControllerType.None : AgentControllerType.Player));
                foot.TeleportToPosition(new Vec3(100, 102, 0));
                Assert.True(registry.TryRegisterAgent("source", riderId, 1, cavalry, 3));
                Assert.True(registry.TryRegisterAgent("source", horseId, 2, mount, 7));
                Assert.True(registry.TryRegisterAgent("owner", victimId, foot));
                if (sending)
                {
                    rider = cavalry;
                    horse = mount;
                    target = foot;
                    sender = controller;
                }
                else
                {
                    mission.MainAgent = victim = foot;
                    receiver = controller;
                    puppet = cavalry;
                }
            });
        }

        var mesh = source.Resolve<IBattleNetwork>();
        var interpolator = owner.Resolve<ICoopMissionComponent>().AgentMovementHandler.Interpolator;
        clock.DefaultLatency = TimeSpan.FromMilliseconds(100);
        Assert.True(AgentMirror.TryGet(victim, out var health));
        var applyMs = frameMs + damageMs;
        for (int ms = -2000; ms <= applyMs; ms += frameMs)
        {
            source.Call(() =>
            {
                horse.TeleportToPosition(new Vec3(100 + (speed * ms / 1000f), 100, 0));
                if (ms % (1000 / hz) == 0 && (ms <= -gapMs || ms > 0))
                {
                    var data = new AgentData(rider, mountAgentId: horseId, mountAuthorityRevision: 7);
                    mesh.SendAll(new MovementPacket(new[] { riderId }, new[] { data },
                        "source", new[] { 3L }, sampleSequence: ms + 2001));
                }
                if (ms == 0)
                {
                    Assert.Equal(2f, rider.Position.Distance(target.Position));
                    var blow = new Blow(horse.Index)
                    {
                        InflictedDamage = 30,
                        GlobalPosition = target.Position,
                        AttackType = AgentAttackType.Collision,
                        DamageType = DamageTypes.Blunt
                    };
                    blow.WeaponRecord.AffectorWeaponSlotOrMissileIndex = -1;
                    source.Resolve<IMessageBroker>().Publish(this,
                        new BattlePuppetHit(target, horse, blow, new AttackCollisionData { InflictedDamage = 30 }));
                }
                // One guard frame elapses before the router emits the reliable message.
                if (ms == frameMs)
                {
                    clock.DefaultLatency = TimeSpan.FromMilliseconds(damageMs);
                    sender.OnPreDisplayMissionTick(dt);
                    clock.DefaultLatency = TimeSpan.FromMilliseconds(100);
                }
            });
            if (ms == -2000) clock.DrainReady();
            owner.Call(() =>
            {
                receiver.OnPreDisplayMissionTick(dt);
                if (ms < applyMs) interpolator.Tick(dt);
                if (ms >= -1500) Assert.Same(puppet, puppet.MountAgent?.RiderAgent);
                Assert.Equal(ms < applyMs ? 100f : 70f, health.Health);
            });
            if (ms < applyMs) clock.AdvanceBy(TimeSpan.FromMilliseconds(frameMs));
        }
        owner.Call(() =>
        {
            Assert.Equal(expectDistant, victim.Position.Distance(puppet.Position) > 8f);
            if (expectDistant) Assert.Equal(gapMs > 0, puppet.Position.X < victim.Position.X);
        });
        var routed = Assert.Single(source.Resolve<MockBattleNetwork>().NetworkSentMessages.OfType<NetworkApplyBattleDamage>());
        Assert.Equal(horseId, routed.AttackerAgentId);
        Assert.Equal(AgentAttackType.Collision, routed.DamageData.Blow.AttackType);
    }
}
