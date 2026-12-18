using Common.Messaging;
using E2E.Tests.Environment.Mock;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.MapEvents.Messages;
using TaleWorlds.CampaignSystem.MapEvents;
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
    public ArmyCommandTests(ITestOutputHelper output) : base(output, numClients: 4) { }

    [Fact]
    public void InFlightBlowFollowsTransferOnceEvenWhenItBeatsTheHostDecision()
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
        foreach (var i in new[] { 1, 2, 3 })
        {
            var client = clients[i];
            client.Call(() =>
            {
                var mock = CreateConnectedMission(fixture, client, battleId);
                controllers[i] = client.Resolve<CoopBattleController>();
                Assert.True(client.ObjectManager.TryGetObject<MapEvent>(battleId, out var battle));
                client.Resolve<IMessageBroker>().Publish(this, new PlayerEnteredBattle(battle, new[] { army }));
                client.Resolve<IBattleHostRegistry>().Set(battleId, new BattleHostAssignment("A", new[] { "B", "C" }, 1));
                Assert.True(client.ObjectManager.TryGetObject<CharacterObject>(troopId, out var troop));
                var origin = new CoopAgentOrigin(troop, null, -1, null, new UniqueTroopDescriptor(17), "party-B");
                victims[i] = mock.SpawnAgent(new AgentBuildData(troop).Team(mock.AttackerTeam.Shell).TroopOrigin(origin)
                    .Controller(i == 2 ? AgentControllerType.AI : AgentControllerType.None));
                attackers[i] = mock.SpawnAgent(new AgentBuildData(troop).Team(mock.DefenderTeam.Shell)
                    .Controller(i == 1 ? AgentControllerType.AI : AgentControllerType.None));
                var registry = client.Resolve<INetworkAgentRegistry>();
                Assert.True(registry.TryRegisterAgent("B", victimId, victims[i]));
                Assert.True(registry.TryRegisterAgent("enemy", attackerId, attackers[i]));
            });
        }
        var sender = clients[1].Resolve<MockBattleNetwork>();
        sender.RouteMessages = false;
        clients[1].Call(() =>
        {
            var blow = new Blow(attackers[1].Index) { InflictedDamage = 20, DamageType = DamageTypes.Pierce };
            clients[1].Resolve<IMessageBroker>().Publish(this, new BattlePuppetHit(victims[1], attackers[1], blow,
                new AttackCollisionData { InflictedDamage = 20 }));
            controllers[1].OnPreDisplayMissionTick(0.1f);
        });
        var hit = Assert.Single(sender.NetworkSentMessages.GetMessages<NetworkApplyBattleDamage>());
        Assert.Equal("B", hit.VictimControllerId);
        var layout = new NetworkArmyDeployment(battleId, "A", 1, Array.Empty<ArmyFormation>());
        var plan = new NetworkArmyPlan(layout, 1, 4, new[] { new ArmyClaim("C", Guid.NewGuid(), 1, 0, true) },
            ArmyPlanPhase.Active, transfers: new[] { new ArmyTransfer(victimId, 1, (1L << 32) + (4 << 8), Guid.Empty) });
        clients[2].Call(() => clients[2].Resolve<IMessageBroker>().Publish(this, plan));
        sender.RouteMessages = true;
        clients[1].Call(() => sender.Send("B", hit));
        clients[2].Call(() => Assert.Equal(100f, victims[2].Health));
        clients[3].Call(() =>
        {
            controllers[3].OnPreDisplayMissionTick(0.1f);
            Assert.Equal(100f, victims[3].Health);
            clients[3].Resolve<IMessageBroker>().Publish(this, plan);
            controllers[3].OnPreDisplayMissionTick(0.1f);
            controllers[3].OnPreDisplayMissionTick(0.1f);
            Assert.Equal(80f, victims[3].Health);
        });
    }

    [Fact]
    public void HostMoveSupersedesAdoptionAndWaitsForTheConfirmedHorseDespiteLocalDismount()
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
            var command = new ArmyCommand(battle.Session, client.Resolve<ICoopMissionComponent>(),
                client.Resolve<IAgentFormationAssigner>(), client.Resolve<IPlayerManager>(), army);
            Assert.True(client.ObjectManager.TryGetObject<CharacterObject>(characterId, out var troop));
            var origin = new CoopAgentOrigin(troop, null, -1, null, new UniqueTroopDescriptor(17), "party-B");
            var rider = mock.SpawnAgent(new AgentBuildData(troop).Team(mock.AttackerTeam.Shell).TroopOrigin(origin)
                .Controller(AgentControllerType.None));
            var horse = mock.SpawnMount(rider);
            rider.Formation = mock.AttackerTeam.GetFormation(FormationClass.Infantry).Shell;
            var riderId = Guid.NewGuid();
            var mountId = Guid.NewGuid();
            Assert.True(registry.TryRegisterAgent("B", riderId, rider));
            Assert.True(registry.TryGetAgentInfo(riderId, out var info));
            var layout = new NetworkArmyDeployment(battleId, "A", 1, Array.Empty<ArmyFormation>());
            var claims = new[] { new ArmyClaim("B", Guid.NewGuid(), 0, 0, true), new ArmyClaim("C", Guid.NewGuid(), 1, 0, true) };
            var unavailable = new HashSet<string>();
            command.Bind(new NetworkArmyPlan(layout, 1, 1, claims, ArmyPlanPhase.Active), unavailable);

            // B disconnected after A accepted the move. Only C heard the disconnect before the decision.
            unavailable.Add("B");
            Assert.True(registry.TryTransferAuthority("A", riderId));
            rider.MountAgent = null;
            rider.IsRunningAway = true;
            const long revision = (1L << 32) + (2 << 8);
            var move = new ArmyTransfer(riderId, 1, revision, mountId);
            command.Bind(new NetworkArmyPlan(layout, 1, 2, claims, ArmyPlanPhase.Active, transfers: new[] { move }), unavailable);
            Assert.Equal("A", info.CurrentAuthority);
            Assert.True(registry.TryRegisterAgent("A", mountId, horse));
            Assert.True(registry.TryGetAgentInfo(mountId, out var mount));
            command.ApplyPending(mount);
            Assert.Equal(("C", revision), (info.CurrentAuthority, info.AuthorityRevision));
            Assert.Equal(("C", revision), (mount.CurrentAuthority, mount.AuthorityRevision));
            Assert.Equal(1, (int)rider.Formation.FormationIndex);
            Assert.False(rider.IsRunningAway);

            // The next decision explicitly moves only the rider, even on a still-mounted peer.
            rider.MountAgent = horse;
            var dismounted = new ArmyTransfer(riderId, 2, revision + 256, Guid.Empty);
            command.Bind(new NetworkArmyPlan(layout, 1, 3, claims, ArmyPlanPhase.Active, transfers: new[] { dismounted }), unavailable);
            Assert.Equal("A", info.CurrentAuthority);
            Assert.Equal(("C", revision), (mount.CurrentAuthority, mount.AuthorityRevision));

            // Recovery advances movement authority without undoing a panic after that transfer.
            rider.Formation = null;
            rider.IsRunningAway = true;
            command.Bind(new NetworkArmyPlan(layout, 2, 4, claims, ArmyPlanPhase.Active, transfers: new[] { dismounted }), unavailable);
            Assert.Equal(2L << 32, info.AuthorityRevision);
            Assert.True(rider.IsRunningAway);
            Assert.Null(rider.Formation);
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
        var layout = new NetworkArmyDeployment(battleId, "A", 1, new[]
        {
            new ArmyFormation(0, new[] { riderId, heroId }, DeploymentFormationClass.Cavalry, 0),
        });
        var plan = new NetworkArmyPlan(layout, 1, 2, new[]
        {
            new ArmyClaim("B", Guid.NewGuid(), 0, 0, true),
            new ArmyClaim("C", heroId, 0, 0, false),
        }, ArmyPlanPhase.Frozen);

        foreach (int index in new[] { 0, 2, 3 })
        {
            var client = clients[index];
            client.Call(() =>
            {
                var mock = fixture.CreateMission(client);
                var battle = client.Resolve<CoopBattleController>();
                battle.Session.TryBegin(battleId);
                client.Resolve<IBattleHostRegistry>().Set(battleId, new BattleHostAssignment("B", new[] { "A", "C" }, 1));
                var registry = client.Resolve<INetworkAgentRegistry>();
                var command = new ArmyCommand(battle.Session, client.Resolve<ICoopMissionComponent>(),
                    client.Resolve<IAgentFormationAssigner>(), client.Resolve<IPlayerManager>(), army);
                var unavailable = new HashSet<string>();
                Assert.True(client.ObjectManager.TryGetObject<CharacterObject>(soldier, out var troop));
                var origin = new CoopAgentOrigin(troop, null, -1, null, new UniqueTroopDescriptor(17), "party-C");
                var rider = mock.SpawnAgent(new AgentBuildData(troop).Team(mock.AttackerTeam.Shell).TroopOrigin(origin)
                    .Controller(index == 3 ? AgentControllerType.AI : AgentControllerType.None));
                var horse = mock.SpawnMount(rider);
                Assert.True(client.ObjectManager.TryGetObject<CharacterObject>(support, out var character));
                Assert.True(client.ObjectManager.TryGetObject<Hero>(heroes[3], out var hero));
                character.HeroObject = hero;
                var player = mock.SpawnAgent(new AgentBuildData(character).Team(mock.AttackerTeam.Shell)
                    .Controller(index == 3 ? AgentControllerType.Player : AgentControllerType.None));
                Assert.True(registry.TryRegisterAgent("C", heroId, player));
                Assert.True(registry.TryRegisterAgent("C", riderId, rider));
                Assert.True(registry.TryRegisterAgent("C", horseId, horse));
                Assert.True(registry.TryGetAgentInfo(riderId, out var info));
                Assert.True(registry.TryGetAgentInfo(horseId, out var mount));
                Assert.True(AgentMirror.TryGet(rider, out var mirror));

                command.Apply(plan, unavailable);
                Assert.Equal(index == 2, command.CanOrder(0));
                Assert.Equal(index == 0, command.CanOrder(1));
                Assert.Equal("B", info.CurrentAuthority);
                Assert.Equal("B", mount.CurrentAuthority);
                Assert.Equal(index == 2 ? AgentControllerType.AI : AgentControllerType.None, rider.Controller);
                if (index == 2) Assert.True(mirror.IsAiPaused);
                Assert.Equal(index == 3 ? AgentControllerType.Player : AgentControllerType.None, player.Controller);
                Assert.True(registry.TryGetAgentInfo(heroId, out var playerInfo));
                Assert.Equal("C", playerInfo.CurrentAuthority);

                Assert.True(command.Assign(info, 1, active: true));
                Assert.True(command.Assign(info, 2, active: true));
                Assert.Equal(2, info.AuthorityRevision);
                Assert.Equal(2, mount.AuthorityRevision);
                Assert.Equal("A", info.CurrentAuthority);
                Assert.Equal("A", mount.CurrentAuthority);
                Assert.Equal(index == 0 ? AgentControllerType.AI : AgentControllerType.None, rider.Controller);
                if (index == 0)
                {
                    Assert.False(mirror.IsAiPaused);
                    Assert.Equal(1, mirror.ClearTargetFrameCalls);
                    Assert.True(AgentMirror.TryGet(horse, out var mountMirror));
                    Assert.Equal(1, mountMirror.ClearTargetFrameCalls);
                }

                unavailable.Add("A");
                command.RefreshAuthority();
                Assert.Null(command.Commander(2));
                Assert.False(command.CanOrder(2));
                Assert.Equal(index == 2, command.CanOrder(0));
                Assert.Same(mock.AttackerTeam.GetFormation((FormationClass)2).Shell, rider.Formation);
                Assert.Equal("B", info.CurrentAuthority);
                Assert.Equal("B", mount.CurrentAuthority);
                Assert.Equal("C", info.OriginalOwner);
                Assert.Same(origin, rider.Origin);
                Assert.Equal(17, origin.UniqueSeed);
                Assert.Equal("party-C", origin.MapEventPartyId);
                if (index == 2)
                    Assert.Equal(MovementOrder.MovementOrderEnum.Charge, mock.AttackerTeam.GetFormation((FormationClass)2).Order);
            });
        }
    }
}
