using Common.Util;
using E2E.Tests.Environment.MockEngine;
using HarmonyLib;
using Missions;
using Missions.Battles;
using Missions.Messages;
using Moq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.ViewModelCollection.OrderOfBattle;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>Applies shared hero assignments to the native Order of Battle heroes, without its screen.</summary>
public class ArmyDeploymentViewTests : MissionTestEnvironment
{
    public ArmyDeploymentViewTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void ReturnedPlayersClaimMovesItsNewHeroAndLeavesTheDepartedOneAlone()
    {
        using var fixture = new MissionEngineFixture();
        var client = Clients.First();
        var characterId = CreateRegisteredObject<CharacterObject>();
        // Both read unit frames from the engine.
        var nativeRefresh = AccessTools.Method(typeof(OrderOfBattleFormationExtensions), "Refresh");
        var nativeResize = AccessTools.Method(typeof(OrderOfBattleFormationItemVM), "OnSizeChanged");
        client.Call(() =>
        {
            var mission = fixture.CreateMission(client);
            var registry = client.Resolve<INetworkAgentRegistry>();
            Assert.True(client.ObjectManager.TryGetObject<CharacterObject>(characterId, out var character));
            var slots = new List<OrderOfBattleFormationItemVM> { CreateSlot(0), CreateSlot(1) };
            // The native screen lists its heroes once and keeps those that leave.
            var departed = CreateHero();
            var returned = CreateHero();
            var departedId = Guid.NewGuid();
            Assert.True(registry.TryRegisterAgent("B", departedId, departed.Agent));
            Assert.True(registry.RemoveAgent(departedId));
            Assert.True(registry.TryRegisterAgent("B", Guid.NewGuid(), returned.Agent));

            var screen = ObjectHelper.SkipConstructor<OrderOfBattleVM>();
            AccessTools.Field(typeof(OrderOfBattleVM), "_allHeroes").SetValue(screen, new List<OrderOfBattleHeroItemVM> { departed, returned });
            AccessTools.Field(typeof(OrderOfBattleVM), "_allFormations").SetValue(screen, slots);
            var deployment = new Mock<IArmyDeploymentControls>();
            deployment.Setup(d => d.PlayerController(It.IsAny<Agent>())).Returns("B");
            var view = ObjectHelper.SkipConstructor<ArmyDeploymentView>();
            AccessTools.Field(typeof(ArmyDeploymentView), "view").SetValue(view, screen);
            AccessTools.Field(typeof(ArmyDeploymentView), "deployment").SetValue(view, deployment.Object);
            AccessTools.Field(typeof(ArmyDeploymentView), "registry").SetValue(view, registry);

            // B claimed the slot with its departed hero agent.
            view.ApplyClaims(new[] { new ArmyClaim("B", departedId, slot: 1, generation: 0, captain: false) });

            Assert.Same(slots[1], returned.CurrentAssignedFormationItem);
            Assert.Same(slots[0], departed.CurrentAssignedFormationItem);

            OrderOfBattleFormationItemVM CreateSlot(int slot)
            {
                var item = ObjectHelper.SkipConstructor<OrderOfBattleFormationItemVM>();
                AccessTools.Field(typeof(OrderOfBattleFormationItemVM), "_heroTroops")
                    .SetValue(item, new MBBindingList<OrderOfBattleHeroItemVM>());
                AccessTools.Property(typeof(OrderOfBattleFormationItemVM), "Formation")
                    .SetValue(item, mission.AttackerTeam.GetFormation((FormationClass)slot).Shell);
                return item;
            }

            OrderOfBattleHeroItemVM CreateHero()
            {
                var hero = ObjectHelper.SkipConstructor<OrderOfBattleHeroItemVM>();
                var agent = mission.SpawnAgent(new AgentBuildData(character).Team(mission.AttackerTeam.Shell)
                    .Controller(AgentControllerType.None));
                AccessTools.Field(typeof(OrderOfBattleHeroItemVM), "Agent").SetValue(hero, agent);
                AccessTools.Property(typeof(OrderOfBattleHeroItemVM), "InitialFormation")
                    .SetValue(hero, mission.AttackerTeam.GetFormation(FormationClass.Infantry).Shell);
                AccessTools.Field(typeof(OrderOfBattleHeroItemVM), "_currentAssignedFormationItem").SetValue(hero, slots[0]);
                AccessTools.Field(typeof(OrderOfBattleHeroItemVM), "_isAssignedToAFormation").SetValue(hero, true);
                slots[0].HeroTroops.Add(hero);
                return hero;
            }
        }, new[] { nativeRefresh, nativeResize });
    }
}
