using E2E.Tests.Environment.MockEngine;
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

public class ArmyCommandTests : MissionTestEnvironment
{
    public ArmyCommandTests(ITestOutputHelper output) : base(output, numClients: 4) { }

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
