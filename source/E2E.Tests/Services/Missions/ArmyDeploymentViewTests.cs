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

/// <summary>Applies player claims on a native Order of Battle that opened before a player left the battle.</summary>
public class ArmyDeploymentViewTests : MissionTestEnvironment
{
    public ArmyDeploymentViewTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void ReturnedPlayersNewHeroReplacesTheDepartedOneOnAnOpenScreen() => OnOpenScreen((screen, mission, registry, character) =>
    {
        var returned = mission.SpawnAgent(new AgentBuildData(character).Team(mission.AttackerTeam.Shell).Controller(AgentControllerType.None));
        returned.Formation = screen.Slots[0].Formation;
        Assert.True(registry.TryRegisterAgent("B", Guid.NewGuid(), returned));
        screen.Players[returned] = "B";

        // B claimed this slot with its departed hero.
        screen.View.ApplyClaims(new[] { new ArmyClaim("B", Guid.NewGuid(), slot: 1, generation: 0, captain: false) });

        var hero = Assert.Single(screen.Heroes, h => h.Agent == returned);
        Assert.Same(screen.Slots[1], hero.CurrentAssignedFormationItem);
        Assert.True(hero.IsDisabled);
        Assert.DoesNotContain(screen.Departed, screen.Heroes);
        Assert.DoesNotContain(screen.Departed, screen.Pool);
        Assert.False(screen.Slots[0].HasCaptain);
        Assert.Null(screen.Departed.Agent.Formation);
    });

    [Fact]
    public void AnotherPlayerTakesADepartedCaptainsSeatWithoutMovingItsRemovedAgent() => OnOpenScreen((screen, _, _, _) =>
    {
        screen.View.ApplyClaims(new[] { new ArmyClaim("C", Guid.NewGuid(), slot: 0, generation: 0, captain: true) });

        Assert.Same(screen.Other, screen.Slots[0].Captain);
        Assert.Null(screen.Departed.Agent.Formation);
    });

    private sealed record OpenScreen(ArmyDeploymentView View, List<OrderOfBattleHeroItemVM> Heroes, OrderOfBattleFormationItemVM[] Slots,
        Dictionary<Agent, string> Players, MBBindingList<OrderOfBattleHeroItemVM> Pool, OrderOfBattleHeroItemVM Departed, OrderOfBattleHeroItemVM Other);

    // B captains slot 0 and C is unassigned. B then leaves, which removes its agent while the native list keeps its hero.
    private void OnOpenScreen(Action<OpenScreen, MockMission, INetworkAgentRegistry, CharacterObject> exercise)
    {
        using var fixture = new MissionEngineFixture();
        var client = Clients.First();
        var characterId = CreateRegisteredObject<CharacterObject>();
        var heroId = CreateRegisteredObject<Hero>();
        // These need engine units or the rest of the screen.
        var engineCalls = new[]
        {
            AccessTools.Method(typeof(OrderOfBattleFormationExtensions), "Refresh"),
            AccessTools.Method(typeof(OrderOfBattleFormationItemVM), "OnSizeChanged"),
            AccessTools.Method(typeof(Formation), "OnCaptainChanged"),
            AccessTools.Method(typeof(OrderOfBattleHeroItemVM), "RefreshAssignmentInfo"),
        };
        client.Call(() =>
        {
            var mission = fixture.CreateMission(client);
            mission.PlayerTeam = mission.AttackerTeam;
            var registry = client.Resolve<INetworkAgentRegistry>();
            Assert.True(client.ObjectManager.TryGetObject<CharacterObject>(characterId, out var character));
            Assert.True(client.ObjectManager.TryGetObject<Hero>(heroId, out var player));
            character.HeroObject = player;
            var slots = new[] { CreateSlot(0), CreateSlot(1) };
            var departed = CreateHero();
            var other = CreateHero();
            AccessTools.Field(typeof(OrderOfBattleHeroItemVM), "_currentAssignedFormationItem").SetValue(departed, slots[0]);
            AccessTools.Field(typeof(OrderOfBattleHeroItemVM), "_isAssignedToAFormation").SetValue(departed, true);
            AccessTools.Field(typeof(OrderOfBattleHeroItemVM), "_isLeadingAFormation").SetValue(departed, true);
            AccessTools.Field(typeof(OrderOfBattleFormationItemVM), "_captain").SetValue(slots[0], departed);
            AccessTools.Field(typeof(OrderOfBattleFormationItemVM), "_hasCaptain").SetValue(slots[0], true);

            var heroes = new List<OrderOfBattleHeroItemVM> { departed, other };
            var pool = new MBBindingList<OrderOfBattleHeroItemVM>();
            var native = ObjectHelper.SkipConstructor<OrderOfBattleVM>();
            AccessTools.Field(typeof(OrderOfBattleVM), "_allHeroes").SetValue(native, heroes);
            AccessTools.Field(typeof(OrderOfBattleVM), "_selectedHeroes").SetValue(native, new List<OrderOfBattleHeroItemVM>());
            AccessTools.Field(typeof(OrderOfBattleVM), "_allFormations").SetValue(native, slots.ToList());
            AccessTools.Field(typeof(OrderOfBattleVM), "_unassignedHeroes").SetValue(native, pool);
            // The native handler returns an unassigned hero to the pool on the leader's screen.
            AccessTools.Field(typeof(OrderOfBattleVM), "_isPlayerGeneral").SetValue(native, true);
            OrderOfBattleHeroItemVM.OnHeroAssignedFormationChanged = AccessTools.MethodDelegate<Action<OrderOfBattleHeroItemVM>>(
                AccessTools.Method(typeof(OrderOfBattleVM), "OnHeroAssignedFormationChanged"), native);
            var players = new Dictionary<Agent, string> { [departed.Agent] = "B", [other.Agent] = "C" };
            var deployment = new Mock<IArmyDeploymentControls>();
            deployment.Setup(d => d.IsOwnArmyAgent(It.IsAny<Agent>())).Returns(true);
            deployment.Setup(d => d.PlayerController(It.IsAny<Agent>()))
                .Returns((Agent agent) => agent != null && players.TryGetValue(agent, out var controller) ? controller : null);
            var view = ObjectHelper.SkipConstructor<ArmyDeploymentView>();
            AccessTools.Field(typeof(ArmyDeploymentView), "view").SetValue(view, native);
            AccessTools.Field(typeof(ArmyDeploymentView), "deployment").SetValue(view, deployment.Object);
            AccessTools.Field(typeof(ArmyDeploymentView), "registry").SetValue(view, registry);

            Assert.True(registry.TryRegisterAgent("C", Guid.NewGuid(), other.Agent));
            departed.Agent.Formation = null;
            departed.Agent.FadeOut(hideInstantly: true, hideMount: true);
            try { exercise(new OpenScreen(view, heroes, slots, players, pool, departed, other), mission, registry, character); }
            finally { OrderOfBattleHeroItemVM.OnHeroAssignedFormationChanged = null; }

            OrderOfBattleFormationItemVM CreateSlot(int slot)
            {
                var item = ObjectHelper.SkipConstructor<OrderOfBattleFormationItemVM>();
                var empty = ObjectHelper.SkipConstructor<OrderOfBattleHeroItemVM>();
                AccessTools.Field(typeof(OrderOfBattleFormationItemVM), "_unassignedCaptain").SetValue(item, empty);
                AccessTools.Field(typeof(OrderOfBattleFormationItemVM), "_captain").SetValue(item, empty);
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
                return hero;
            }
        }, engineCalls);
    }
}
