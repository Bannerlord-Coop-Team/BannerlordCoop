using Common.Messaging;
using E2E.Tests.Environment.Mock;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.Players;
using Missions;
using Missions.Battles;
using Missions.Messages;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>Exercises mounted command, damage routing and ownership changes on mission agents.</summary>
public class ArmyCommandTests : MissionTestEnvironment
{
    private const int A = 0;
    private const int Enemy = 1;
    private const int B = 2;
    private const int C = 3;

    public ArmyCommandTests(ITestOutputHelper output) : base(output, numClients: 4) { }

    [Theory]
    [InlineData(1, 80f)]
    [InlineData(50, 100f)]
    public void ForwardedBlowAppliesOnceOnlyIfTheTransferArrivesBeforeTimeout(int ticksBeforePlan, float expectedHealth)
    {
        using var fixture = new MissionEngineFixture();
        var (battleId, _) = SetupCoopBattle("A", "enemy", "B", "C");
        var clients = Clients.ToArray();
        var troopId = CreateRegisteredObject<CharacterObject>();
        var army = new BattleArmy("A", new[] { "A", "B", "C" }, new[] { "party-B" });
        var attackerId = Guid.NewGuid();
        var victimId = Guid.NewGuid();
        var controllers = new CoopBattleController[clients.Length];
        var victims = new Agent[clients.Length];
        var attackers = new Agent[clients.Length];
        foreach (var i in new[] { Enemy, B, C })
        {
            var client = clients[i];
            client.Call(() =>
            {
                var (mock, controller) = EnterArmyBattle(fixture, client, battleId, new[] { army },
                    new BattleHostAssignment("A", new[] { "B", "C" }, 1));
                controllers[i] = controller;
                Assert.True(client.ObjectManager.TryGetObject<CharacterObject>(troopId, out var troop));
                var origin = new CoopAgentOrigin(troop, null, -1, null, new UniqueTroopDescriptor(17), "party-B");
                victims[i] = mock.SpawnAgent(new AgentBuildData(troop).Team(mock.AttackerTeam.Shell).TroopOrigin(origin)
                    .Controller(i == B ? AgentControllerType.AI : AgentControllerType.None));
                attackers[i] = mock.SpawnAgent(new AgentBuildData(troop).Team(mock.DefenderTeam.Shell)
                    .Controller(i == Enemy ? AgentControllerType.AI : AgentControllerType.None));
                var registry = client.Resolve<INetworkAgentRegistry>();
                Assert.True(registry.TryRegisterAgent("B", victimId, victims[i]));
                Assert.True(registry.TryRegisterAgent("enemy", attackerId, attackers[i]));
            });
        }
        var sender = clients[Enemy].Resolve<MockBattleNetwork>();
        sender.RouteMessages = false;
        clients[Enemy].Call(() =>
        {
            var blow = new Blow(attackers[Enemy].Index) { InflictedDamage = 20, DamageType = DamageTypes.Pierce };
            clients[Enemy].Resolve<IMessageBroker>().Publish(this, new BattlePuppetHit(victims[Enemy], attackers[Enemy], blow,
                new AttackCollisionData { InflictedDamage = 20 }));
            controllers[Enemy].OnPreDisplayMissionTick(0.1f);
        });
        var hit = Assert.Single(sender.NetworkSentMessages.GetMessages<NetworkApplyBattleDamage>());
        Assert.Equal("B", hit.VictimControllerId);
        var layout = new NetworkArmyLayout(battleId, "A", 1, Array.Empty<ArmyFormation>());
        var plan = new NetworkArmyPlan(layout.InstanceId, layout.LeaderId, layout, 1, 4,
            new[] { new ArmyClaim("C", Guid.NewGuid(), slot: 1, generation: 0, captain: true) },
            ArmyPlanPhase.Active, transfers: new[] { new ArmyTransfer(victimId, 1, ArmyCommand.AuthorityRevision(1, 4), Guid.Empty) });
        clients[B].Call(() => clients[B].Resolve<IMessageBroker>().Publish(this, plan));
        sender.RouteMessages = true;
        clients[Enemy].Call(() => sender.Send("B", hit));
        clients[B].Call(() => Assert.Equal(100f, victims[B].Health));
        clients[C].Call(() =>
        {
            // Let mission time advance on the recipient while the host decision is in flight.
            for (int tick = 0; tick < ticksBeforePlan; tick++)
                controllers[C].OnPreDisplayMissionTick(0.1f);
            Assert.Equal(100f, victims[C].Health);
            clients[C].Resolve<IMessageBroker>().Publish(this, plan);
            controllers[C].OnPreDisplayMissionTick(0.1f);
            controllers[C].OnPreDisplayMissionTick(0.1f);
            Assert.Equal(expectedHealth, victims[C].Health);
        });
    }

    public enum HorseArrival { Late, Removed, Deleted }

    [Theory]
    [InlineData(HorseArrival.Late)]
    [InlineData(HorseArrival.Removed)]
    [InlineData(HorseArrival.Deleted)]
    public void TransferWaitsForALateHorseButNeverForARemovedHorse(HorseArrival horseArrival)
    {
        WithAdoptedRider(scenario =>
        {
            var registry = scenario.Registry;
            var info = scenario.Rider;
            var rider = info.Agent;
            var mountId = Guid.NewGuid();
            rider.MountAgent = null;
            rider.IsRunningAway = true;
            var revision = ArmyCommand.AuthorityRevision(1, 2);
            var move = new ArmyTransfer(info.AgentId, 1, revision, mountId);
            if (horseArrival != HorseArrival.Late)
            {
                Assert.True(registry.TryRegisterAgent("A", mountId, scenario.Horse));
                Assert.True(registry.RemoveAgent(mountId));
                if (horseArrival == HorseArrival.Deleted) registry.ForgetCosmeticAgent(scenario.Horse);
            }

            scenario.BindActive(hostEpoch: 1, revision: 2, move);
            if (horseArrival == HorseArrival.Late)
            {
                Assert.Equal("A", info.CurrentAuthority);
                Assert.True(registry.TryRegisterAgent("A", mountId, scenario.Horse));
                Assert.True(registry.TryGetAgentInfo(mountId, out var lateMount));
                scenario.Command.ApplyPending(lateMount);
            }
            Assert.Equal(("C", revision), (info.CurrentAuthority, info.AuthorityRevision));
            Assert.Equal(1, (int)rider.Formation.FormationIndex);
            Assert.False(rider.IsRunningAway);

            if (horseArrival == HorseArrival.Late)
            {
                Assert.True(registry.TryGetAgentInfo(mountId, out var mount));
                Assert.Equal(("C", revision), (mount.CurrentAuthority, mount.AuthorityRevision));
            }
            else Assert.False(registry.TryGetAgentInfo(mountId, out _));
        });
    }

    [Fact]
    public void RiderOnlyTransferLeavesHorseBehindAndRecoveryPreservesLaterPanic()
    {
        WithAdoptedRider(scenario =>
        {
            var info = scenario.Rider;
            var rider = info.Agent;
            var mountId = Guid.NewGuid();
            Assert.True(scenario.Registry.TryRegisterAgent("A", mountId, scenario.Horse));
            var revision = ArmyCommand.AuthorityRevision(1, 2);
            var mounted = new ArmyTransfer(info.AgentId, 1, revision, mountId);
            scenario.BindActive(hostEpoch: 1, revision: 2, mounted);
            Assert.Equal("C", info.CurrentAuthority);
            Assert.True(scenario.Registry.TryGetAgentInfo(mountId, out var mount));
            Assert.Equal(("C", revision), (mount.CurrentAuthority, mount.AuthorityRevision));

            // The next decision explicitly moves only the rider, even on a still-mounted peer.
            rider.MountAgent = scenario.Horse;
            var dismounted = new ArmyTransfer(info.AgentId, 2, ArmyCommand.AuthorityRevision(1, 3), Guid.Empty);
            scenario.BindActive(hostEpoch: 1, revision: 3, dismounted);
            Assert.Equal("A", info.CurrentAuthority);
            Assert.Equal(("C", revision), (mount.CurrentAuthority, mount.AuthorityRevision));

            // Recovery advances movement authority without undoing a panic after that transfer.
            rider.Formation = null;
            rider.IsRunningAway = true;
            scenario.BindActive(hostEpoch: 2, revision: 4, dismounted);
            Assert.Equal(ArmyCommand.AuthorityRevision(2), info.AuthorityRevision);
            Assert.True(rider.IsRunningAway);
            Assert.Null(rider.Formation);
        });
    }

    private sealed record MountedTransfer(ArmyCommand Command, INetworkAgentRegistry Registry,
        CoopAgentInfo Rider, Agent Horse, NetworkArmyLayout Layout, ArmyClaim[] Claims)
    {
        public void BindActive(int hostEpoch, int revision, params ArmyTransfer[] transfers) =>
            Command.Bind(new NetworkArmyPlan(Layout.InstanceId, Layout.LeaderId, Layout, hostEpoch, revision,
                Claims, ArmyPlanPhase.Active, transfers: transfers));
    }

    private void WithAdoptedRider(Action<MountedTransfer> exercise)
    {
        using var fixture = new MissionEngineFixture();
        var (battleId, _) = SetupCoopBattle("A", "enemy", "B", "C");
        var client = Clients.Last();
        var characterId = CreateRegisteredObject<CharacterObject>();
        client.Call(() =>
        {
            var mock = fixture.CreateMission(client);
            var battle = client.Resolve<CoopBattleController>();
            battle.Session.TryBegin(battleId);
            client.Resolve<IBattleHostRegistry>().Set(battleId, new BattleHostAssignment("A", new[] { "B", "C" }, 1));
            var registry = client.Resolve<INetworkAgentRegistry>();
            var army = new BattleArmy("A", new[] { "A", "B", "C" }, new[] { "party-B" });
            var members = new ArmyMembership(battle.Session, client.Resolve<IPlayerManager>());
            members.Enter(new[] { army });
            var command = new ArmyCommand(battle.Session, client.Resolve<ICoopMissionComponent>(),
                client.Resolve<IAgentFormationAssigner>(), members, army);
            Assert.True(client.ObjectManager.TryGetObject<CharacterObject>(characterId, out var troop));
            var origin = new CoopAgentOrigin(troop, null, -1, null, new UniqueTroopDescriptor(17), "party-B");
            var rider = mock.SpawnAgent(new AgentBuildData(troop).Team(mock.AttackerTeam.Shell).TroopOrigin(origin)
                .Controller(AgentControllerType.None));
            var horse = mock.SpawnMount(rider);
            rider.Formation = mock.AttackerTeam.GetFormation(FormationClass.Infantry).Shell;
            var riderId = Guid.NewGuid();
            Assert.True(registry.TryRegisterAgent("B", riderId, rider));
            Assert.True(registry.TryGetAgentInfo(riderId, out var info));
            var layout = new NetworkArmyLayout(battleId, "A", 1, Array.Empty<ArmyFormation>());
            var claims = new[]
            {
                new ArmyClaim("B", Guid.NewGuid(), slot: 0, generation: 0, captain: true),
                new ArmyClaim("C", Guid.NewGuid(), slot: 1, generation: 0, captain: true),
            };
            var scenario = new MountedTransfer(command, registry, info, horse, layout, claims);
            scenario.BindActive(hostEpoch: 1, revision: 1);

            // B disconnected after A accepted the move. Only C heard the disconnect before the decision.
            members.Depart("B", ArmyDeparture.Disconnected);
            Assert.True(registry.TryTransferAuthority("A", riderId));
            exercise(scenario);
        });
    }

    [Fact]
    public void MountedTroopFollowsCaptainThenLeaderAndHostWithoutMovingItsPlayerOrChangingItsParty()
    {
        using var fixture = new MissionEngineFixture();
        var (battleId, _, heroes) = SetupCoopBattleWithHeroes("A", "enemy", "B", "C");
        var clients = Clients.ToArray();
        var soldier = CreateRegisteredObject<CharacterObject>();
        var support = CreateRegisteredObject<CharacterObject>();
        var army = new BattleArmy("A", new[] { "A", "B", "C" }, new[] { "party-C" });
        var riderId = Guid.NewGuid();
        var horseId = Guid.NewGuid();
        var heroId = Guid.NewGuid();
        var layout = new NetworkArmyLayout(battleId, "A", 1, new[]
        {
            new ArmyFormation(0, new[] { riderId, heroId }, DeploymentFormationClass.Cavalry, 0),
        });
        var plan = new NetworkArmyPlan(layout.InstanceId, layout.LeaderId, layout, 1, 2, new[]
        {
            new ArmyClaim("B", Guid.NewGuid(), slot: 0, generation: 0, captain: true),
            new ArmyClaim("C", heroId, slot: 0, generation: 0, captain: false),
        }, ArmyPlanPhase.Frozen);

        foreach (int index in new[] { A, B, C })
        {
            var client = clients[index];
            client.Call(() =>
            {
                var mock = fixture.CreateMission(client);
                var battle = client.Resolve<CoopBattleController>();
                battle.Session.TryBegin(battleId);
                client.Resolve<IBattleHostRegistry>().Set(battleId, new BattleHostAssignment("B", new[] { "A", "C" }, 1));
                var registry = client.Resolve<INetworkAgentRegistry>();
                var members = new ArmyMembership(battle.Session, client.Resolve<IPlayerManager>());
                members.Enter(new[] { army });
                var command = new ArmyCommand(battle.Session, client.Resolve<ICoopMissionComponent>(),
                    client.Resolve<IAgentFormationAssigner>(), members, army);
                var (rider, player, origin) = SpawnParty(index == C);
                Assert.True(registry.TryGetAgentInfo(riderId, out var info));
                Assert.True(registry.TryGetAgentInfo(horseId, out var mount));
                Assert.True(AgentMirror.TryGet(rider, out var mirror));

                // B captains the mounted troops. C keeps control of the support hero.
                command.Apply(plan);
                Assert.Equal(index == B, command.CanOrder(0));
                Assert.Equal(index == A, command.CanOrder(1));
                AssertSimulatedBy("B");
                if (index == B) Assert.True(mirror.IsAiPaused);
                Assert.Equal(index == C ? AgentControllerType.Player : AgentControllerType.None, player.Controller);
                Assert.True(registry.TryGetAgentInfo(heroId, out var playerInfo));
                Assert.Equal("C", playerInfo.CurrentAuthority);

                // Both uncaptained slots belong to A. Only the first move changes authority.
                command.Bind(new NetworkArmyPlan(layout.InstanceId, layout.LeaderId, layout, 1, 3, plan.Claims, ArmyPlanPhase.Active));
                Assert.True(command.Assign(info, 1));
                Assert.True(command.Assign(info, 2));
                Assert.Equal(2, info.AuthorityRevision);
                Assert.Equal(2, mount.AuthorityRevision);
                AssertSimulatedBy("A");
                if (index == A)
                {
                    Assert.False(mirror.IsAiPaused);
                    Assert.Equal(1, mirror.ClearTargetFrameCalls);
                    Assert.True(AgentMirror.TryGet(mount.Agent, out var mountMirror));
                    Assert.Equal(1, mountMirror.ClearTargetFrameCalls);
                }

                // Host B simulates the orphan without gaining command.
                members.Depart("A", ArmyDeparture.Disconnected);
                command.RefreshAuthority();
                Assert.Null(command.Commander(2));
                Assert.False(command.CanOrder(2));
                Assert.Equal(index == B, command.CanOrder(0));
                Assert.Same(mock.AttackerTeam.GetFormation((FormationClass)2).Shell, rider.Formation);
                AssertSimulatedBy("B");
                Assert.Equal("C", info.OriginalOwner);
                Assert.Same(origin, rider.Origin);
                Assert.Equal(17, origin.UniqueSeed);
                Assert.Equal("party-C", origin.MapEventPartyId);
                if (index == B)
                    Assert.Equal(MovementOrder.MovementOrderEnum.Charge, mock.AttackerTeam.GetFormation((FormationClass)2).Order);

                void AssertSimulatedBy(string controllerId)
                {
                    Assert.Equal(controllerId, info.CurrentAuthority);
                    Assert.Equal(controllerId, mount.CurrentAuthority);
                    var control = battle.Session.IsOwn(controllerId) ? AgentControllerType.AI : AgentControllerType.None;
                    Assert.True(control == rider.Controller,
                        $"Peer {battle.Session.OwnControllerId} expected {control} for rider simulated by {controllerId}");
                }

                (Agent Rider, Agent Player, CoopAgentOrigin Origin) SpawnParty(bool localPlayer)
                {
                    Assert.True(client.ObjectManager.TryGetObject<CharacterObject>(soldier, out var troop));
                    var origin = new CoopAgentOrigin(troop, null, -1, null, new UniqueTroopDescriptor(17), "party-C");
                    var rider = mock.SpawnAgent(new AgentBuildData(troop).Team(mock.AttackerTeam.Shell).TroopOrigin(origin)
                        .Controller(localPlayer ? AgentControllerType.AI : AgentControllerType.None));
                    var horse = mock.SpawnMount(rider);
                    Assert.True(client.ObjectManager.TryGetObject<CharacterObject>(support, out var character));
                    Assert.True(client.ObjectManager.TryGetObject<Hero>(heroes[C], out var hero));
                    character.HeroObject = hero;
                    var player = mock.SpawnAgent(new AgentBuildData(character).Team(mock.AttackerTeam.Shell)
                        .Controller(localPlayer ? AgentControllerType.Player : AgentControllerType.None));
                    Assert.True(registry.TryRegisterAgent("C", heroId, player));
                    Assert.True(registry.TryRegisterAgent("C", riderId, rider));
                    Assert.True(registry.TryRegisterAgent("C", horseId, horse));
                    return (rider, player, origin);
                }
            });
        }
    }
}
