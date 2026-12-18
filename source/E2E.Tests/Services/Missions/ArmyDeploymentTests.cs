using Common.Messaging;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.Mock;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.Entity;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.TroopSupply;
using Missions;
using Missions.Battles;
using Missions.Messages;
using Moq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using Vec2 = TaleWorlds.Library.Vec2;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>Exercises private rosters, deployment decisions and combat transfers over the mission mesh.</summary>
public class ArmyDeploymentTests : MissionTestEnvironment
{
    public ArmyDeploymentTests(ITestOutputHelper output) : base(output, numClients: 5) { }

    [Fact]
    public void BattleStartsOnceOnlyAfterBothOpposingArmiesAreReady()
    {
        using var fixture = new MissionEngineFixture();
        var (battleId, attackers, clients) = SetupArmy();
        var defenders = new BattleArmy("enemy", new[] { "enemy" }, Array.Empty<string>());
        var armies = new[] { attackers, defenders };
        var roles = new BattleHostAssignment("B", new[] { "A", "C", "enemy" }, 1);
        var controllers = new Dictionary<string, CoopBattleController>();
        foreach (var id in armies.SelectMany(army => army.Controllers))
        {
            var client = clients[id];
            client.Call(() => controllers[id] = EnterArmyBattle(fixture, client, battleId, armies, roles,
                id == "enemy" ? BattleSideEnum.Defender : BattleSideEnum.Attacker, openLayout: true).Controller);
        }

        foreach (var leader in new[] { "A", "enemy" })
            clients[leader].Call(() => controllers[leader].ArmyDeployment.Flush(0));
        clients["A"].Call(controllers["A"].ArmyDeployment.RequestReady);
        Assert.Equal(ArmyPlanPhase.Frozen, controllers["A"].ArmyDeployment.LocalPlan.Phase);
        Assert.All(controllers.Values, controller => Assert.True(controller.ArmyDeployment.WaitingForArmies));
        foreach (var id in new[] { "A", "C", "enemy" })
            Assert.All(clients[id].InternalMessages.GetMessages<NetworkArmyPlan>(), plan =>
            {
                Assert.NotEqual(ArmyPlanPhase.Active, plan.Phase);
                Assert.Equal(id == "enemy" ? "enemy" : "A", plan.LeaderId);
            });

        // An ally's deployment marker may arrive while the defending army is still placing troops.
        var host = clients["B"];
        void AllyFinishes()
        {
            host.Call(() => host.Resolve<IMessageBroker>().Publish(this, new NetworkBattleDeploymentFinished("ally")));
            host.PumpGameThread();
        }
        AllyFinishes();
        Assert.False(controllers["B"].Deployment.IsActivated);

        clients["enemy"].Call(controllers["enemy"].ArmyDeployment.RequestReady);
        host.PumpGameThread();
        AllyFinishes();
        Assert.True(controllers["B"].Deployment.IsActivated);
        Assert.Single(host.Resolve<MockBattleNetwork>().NetworkSentMessages.GetMessages<NetworkBattleActivated>());
        foreach (var id in controllers.Keys)
        {
            clients[id].PumpGameThread();
            Assert.True(controllers[id].ArmyDeployment.IsActive);
            if (id == "B") continue; // The host applies its own broadcasts directly.
            var active = clients[id].InternalMessages.GetMessages<NetworkArmyPlan>()
                .Where(plan => plan.Phase == ArmyPlanPhase.Active);
            Assert.Equal(new[] { "A", "enemy" }, active.Select(plan => plan.LeaderId).OrderBy(leader => leader));
        }
    }

    [Theory]
    [InlineData("B", "C")]
    [InlineData("C", "B")]
    public void HostOrdersClaimsAcrossFilterChangesAndRejectsMovesFromBeforeReset(string first, string last)
    {
        using var fixture = new MissionEngineFixture();
        var (battleId, army, clients) = SetupArmy();
        var ids = army.Controllers.ToDictionary(id => id, _ => Guid.NewGuid());
        var assignment = new BattleHostAssignment("B", new[] { "A", "C" }, 1);
        foreach (var id in army.Controllers)
        {
            var client = clients[id];
            client.Call(() => EnterArmyBattle(fixture, client, battleId, new[] { army }, id == "B" ? null : assignment));
        }

        void Send<T>(string sender, T message) where T : IMessage
        {
            var peer = clients[sender];
            peer.Call(() =>
            {
                if (sender == "B") peer.Resolve<IMessageBroker>().Publish(this, message);
                else peer.Resolve<MockBattleNetwork>().Send("B", message);
            });
        }

        var npc = Guid.NewGuid();
        void Layout(int revision, int generation, params FormationFilterType[] filters) =>
            Send("A", new NetworkArmyLayout(battleId, "A", revision, new[]
            {
                new ArmyFormation(0, Array.Empty<Guid>(), DeploymentFormationClass.Infantry, generation, filters, npc),
                new ArmyFormation(1, Array.Empty<Guid>(), DeploymentFormationClass.Infantry, generation),
            }));

        void Claim(string who, int slot, int generation = 0) =>
            Send(who, new NetworkArmyClaimRequest(battleId, "A", 1,
                new ArmyClaim(who, ids[who], slot, generation, captain: true)));

        NetworkArmyPlan Latest() => clients["A"].InternalMessages.GetMessages<NetworkArmyPlan>().Last();

        // The first leader edit reaches B before the server confirms B as host.
        Layout(1, 0);
        clients["B"].Call(() => clients["B"].Resolve<IMessageBroker>().Publish(this,
            new NetworkBattleHostAssigned(battleId, "B", new[] { "A", "C" }, 1)));
        Assert.Equal(1, Latest().Layout.Revision);

        // A filter change leaves the slot intact and must preserve its player captain.
        Claim(first, 0);
        Assert.Equal(Guid.Empty, Latest().Layout.Formations[0].Captain);
        Layout(2, 0, FormationFilterType.HighTier);
        Assert.Equal(ids[first], Assert.Single(Latest().Claims).AgentId);
        Assert.Equal(FormationFilterType.HighTier, Assert.Single(Latest().Layout.Formations[0].Filters));

        // The winner keeps the slot even when the displaced player releases it late.
        Claim(last, 0);
        Claim(first, -1);
        Assert.Equal(ids[last], Assert.Single(Latest().Claims).AgentId);
        Claim(first, 1);
        Assert.Equal(2, Latest().Claims.Length);

        // Reset clears both claims. A drag begun before Reset cannot displace the new captain.
        Layout(3, 1);
        Assert.Empty(Latest().Claims ?? Array.Empty<ArmyClaim>());
        Claim(last, 0, 1);
        int revision = Latest().Revision;
        Claim(first, 0);
        Assert.Equal(revision, Latest().Revision);
        Assert.Equal(ids[last], Assert.Single(Latest().Claims).AgentId);
        foreach (var id in army.Controllers) clients[id].PumpGameThread();
    }

    [Fact]
    public void HostFreezesTheAcceptedClaimAndStartsOnceAfterTheLastMemberAppliesReady()
    {
        using var fixture = new MissionEngineFixture();
        var (battleId, clients, controllers) = OpenArmyLayouts(fixture, new BattleHostAssignment("B", new[] { "A", "C" }, 1));
        var leader = clients["A"].Resolve<MockBattleNetwork>();
        var captain = new ArmyClaim("B", Guid.NewGuid(), slot: 0, generation: 0, captain: true);
        var slots = new[] { new ArmyFormation(0, Array.Empty<Guid>(), DeploymentFormationClass.Infantry, 0) };
        clients["A"].Call(() => leader.Send("B", new NetworkArmyLayout(battleId, "A", 1, slots)));
        clients["B"].Call(() => clients["B"].Resolve<IMessageBroker>().Publish(this,
            new NetworkArmyClaimRequest(battleId, "A", 1, captain)));

        // C's competing claim crosses Ready. Hold its acknowledgment on the same link behind the claim.
        var follower = clients["C"].Resolve<MockBattleNetwork>();
        var lateClaim = new NetworkArmyClaimRequest(battleId, "A", 1,
            new ArmyClaim("C", Guid.NewGuid(), slot: 0, generation: 0, captain: true));
        follower.RouteMessages = false;
        clients["C"].Call(() => follower.Send("B", lateClaim));
        var ready = new NetworkArmyLayout(battleId, "A", 2, slots, ready: true);
        clients["A"].Call(() => leader.Send("B", ready));
        var applied = Assert.Single(follower.NetworkSentMessages.GetMessages<NetworkArmyPlanApplied>());
        follower.RouteMessages = true;
        clients["C"].Call(() => follower.Send("B", lateClaim));
        clients["A"].Call(() => leader.Send("B", ready));
        var frozen = Assert.Single(clients["A"].InternalMessages.GetMessages<NetworkArmyPlan>(),
            plan => plan.Phase == ArmyPlanPhase.Frozen);
        Assert.Equal(captain.AgentId, Assert.Single(frozen.Claims).AgentId);
        Assert.Equal(ArmyPlanPhase.Frozen, controllers["B"].ArmyDeployment.LocalPlan.Phase);

        clients["C"].Call(() => follower.Send("B", applied));
        var active = Assert.Single(clients["A"].InternalMessages.GetMessages<NetworkArmyPlan>(),
            plan => plan.Phase == ArmyPlanPhase.Active);
        Assert.Equal(captain.AgentId, Assert.Single(active.Claims).AgentId);
        Assert.Equal(ready.Revision, active.Layout.Revision);
        foreach (var id in controllers.Keys) clients[id].PumpGameThread();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyConfirmedHostCanReplaceDepartedLeaderUntilLeaderReturns(bool leaderHosted)
    {
        using var fixture = new MissionEngineFixture();
        var (battleId, clients, controllers) = OpenArmyLayouts(fixture, new BattleHostAssignment(
            leaderHosted ? "A" : "B", new[] { leaderHosted ? "B" : "A", "C" }, 1));

        var leader = controllers["A"].ArmyDeployment;
        var host = controllers["B"].ArmyDeployment;
        clients["A"].Call(() =>
        {
            leader.Flush(0);
            Assert.True(leader.CanReady);
        });
        var survivors = new[] { "C", "B" };
        foreach (var id in survivors)
            clients[id].Call(() =>
            {
                var armyDeployment = controllers[id].ArmyDeployment;
                Assert.False(armyDeployment.CanReady);
                clients[id].Resolve<IMessageBroker>().Publish(this, new MissionPeerDisconnected("A", battleId));
                Assert.False(armyDeployment.CanEdit);
                Assert.Equal(!leaderHosted && id == "B", armyDeployment.CanReady);
            });

        if (leaderHosted)
            foreach (var id in survivors)
                clients[id].Call(() => clients[id].Resolve<IMessageBroker>().Publish(this,
                    new NetworkBattleHostAssigned(battleId, "B", new[] { "C" }, 2)));

        clients["B"].Call(() =>
        {
            Assert.True(host.CanReady);
            var broker = clients["B"].Resolve<IMessageBroker>();
            broker.Publish(this, new NetworkMissionPeerEntered("A", battleId));
            Assert.False(host.CanReady);
            host.RequestReady();
            Assert.True(host.WaitingForArmies);
            broker.Publish(this, new MissionPeerDisconnected("A", battleId));
            host.RequestReady();
            host.RequestReady();
            Assert.False(host.WaitingForArmies);
            Assert.False(host.CanReady);
        });
        foreach (var id in controllers.Keys) clients[id].PumpGameThread();
        Assert.Single(clients["C"].InternalMessages.GetMessages<NetworkArmyPlan>(),
            plan => plan.Phase == ArmyPlanPhase.Active);
    }

    [Theory]
    [InlineData("A", "C")]
    [InlineData("C", "A")]
    public void LeadersReadyLostWithTheHostReachesTheNextHostAndStartsOnce(string first, string second)
    {
        using var fixture = new MissionEngineFixture();
        var (battleId, clients, controllers) = OpenArmyLayouts(fixture, new BattleHostAssignment("B", new[] { "A", "C" }, 1));
        var leader = controllers["A"].ArmyDeployment;
        var link = clients["A"].Resolve<MockBattleNetwork>();
        clients["A"].Call(() => leader.Flush(0));
        link.RouteMessages = false;
        clients["A"].Call(leader.RequestReady);
        var final = Assert.Single(link.NetworkSentMessages.GetMessages<NetworkArmyLayout>(), layout => layout.Ready);
        Assert.False(leader.CanReady);
        Assert.Equal(ArmyPlanPhase.Editing, controllers["C"].ArmyDeployment.LocalPlan.Phase);
        link.RouteMessages = true;

        var survivors = new[] { first, second };
        foreach (var id in survivors)
            clients[id].Call(() => clients[id].Resolve<IMessageBroker>().Publish(this, new MissionPeerDisconnected("B", battleId)));
        var election = new NetworkBattleHostAssigned(battleId, "C", new[] { "A" }, 2);
        foreach (var id in survivors)
            clients[id].Call(() => clients[id].Resolve<IMessageBroker>().Publish(this, election));
        foreach (var id in survivors) clients[id].PumpGameThread();

        var active = Assert.Single(clients["A"].InternalMessages.GetMessages<NetworkArmyPlan>(),
            plan => plan.Phase == ArmyPlanPhase.Active);
        Assert.Equal(2, active.HostEpoch);
        Assert.Equal(final.Revision, active.Layout.Revision);
        Assert.True(active.Layout.Ready);
        Assert.True(controllers["C"].ArmyDeployment.IsActive);
    }

    [Fact]
    public void SuccessorRecoversTheOnlyFrozenCopyBeforeTheLastPeerLearnsItsNewHost()
    {
        using var fixture = new MissionEngineFixture();
        var (battleId, clients, controllers) = OpenArmyLayouts(fixture, new BattleHostAssignment("B", new[] { "A", "C" }, 1));
        var leader = controllers["A"].ArmyDeployment;
        clients["A"].Call(() => leader.Flush(0));
        var network = clients["B"].Resolve<MockBattleNetwork>();
        network.RouteMessages = false;
        clients["A"].Call(leader.RequestReady);
        var frozen = network.NetworkSentMessages.GetMessages<NetworkArmyPlan>().Last();
        Assert.Equal(ArmyPlanPhase.Frozen, frozen.Phase);
        clients["C"].Call(() => clients["C"].Resolve<IMessageBroker>().Publish(this, frozen));
        foreach (var id in new[] { "A", "C" })
            clients[id].Call(() => clients[id].Resolve<IMessageBroker>().Publish(this, new MissionPeerDisconnected("B", battleId)));

        var election = new NetworkBattleHostAssigned(battleId, "A", new[] { "C" }, 2);
        clients["A"].Call(() =>
        {
            // C's peer link is not ready for the successor's first recovery request.
            var successor = clients["A"].Resolve<MockBattleNetwork>();
            successor.RouteMessages = false;
            clients["A"].Resolve<IMessageBroker>().Publish(this, election);
            Assert.True(leader.WaitingForArmies);
            Assert.False(leader.CanReady);
            successor.RouteMessages = true;
            controllers["A"].ArmyPlans.CatchUp("C");
            Assert.Equal(2, successor.NetworkSentMessages.GetMessages<NetworkRequestArmyPlan>().Count());
        });
        clients["C"].Call(() => clients["C"].Resolve<IMessageBroker>().Publish(this, election));
        foreach (var id in controllers.Keys) clients[id].PumpGameThread();
        var active = Assert.Single(clients["C"].InternalMessages.GetMessages<NetworkArmyPlan>(),
            plan => plan.Phase == ArmyPlanPhase.Active);
        Assert.Equal(2, active.HostEpoch);
        Assert.Equal(frozen.Layout.Revision, active.Layout.Revision);
    }

    private (string BattleId, BattleArmy Army, Dictionary<string, EnvironmentInstance> Clients) SetupArmy()
    {
        var (battleId, _) = SetupCoopBattle("A", "enemy", "B", "C", "ally");
        var army = new BattleArmy("A", new[] { "A", "B", "C" }, Array.Empty<string>());
        var clients = Clients.ToDictionary(client => client.Resolve<IControllerIdProvider>().ControllerId);
        return (battleId, army, clients);
    }

    private (string BattleId, Dictionary<string, EnvironmentInstance> Clients, Dictionary<string, CoopBattleController> Controllers)
        OpenArmyLayouts(MissionEngineFixture fixture, BattleHostAssignment assignment)
    {
        var (battleId, army, clients) = SetupArmy();
        var controllers = new Dictionary<string, CoopBattleController>();
        foreach (var id in army.Controllers)
        {
            var client = clients[id];
            client.Call(() => controllers[id] = EnterArmyBattle(fixture, client, battleId, new[] { army },
                assignment, openLayout: true).Controller);
        }
        return (battleId, clients, controllers);
    }
}

/// <summary>Fields identical recruits from three parties and splits them across two captains.</summary>
public class ArmyTransferTests : MissionTestEnvironment
{
    private const int A = 0;
    private const int Enemy = 1;
    private const int B = 2;
    private const int C = 3;
    private const int Ally = 4;

    private const int FirstRecruitSeed = 15;
    private const int SecondSlotSeed = 17;
    private const int PlayerHeroSeed = 19;
    private const int FirstReserveSeed = 20;
    private const int SecondReserveSeed = 21;

    private readonly EnvironmentInstance[] clients;
    private readonly int[] members = { A, B, C };
    private readonly CoopBattleController[] battles;
    private readonly MockMission[] missions;
    private readonly Dictionary<Guid, (string Party, int Seed, int Slot)> expected = new();
    private string battleId = null!;
    private int hostIndex;
    private Guid heroId;
    private BattleArmy army = null!;
    private CoopTroopSupplier leaderSupply = null!;

    public ArmyTransferTests(ITestOutputHelper output) : base(output, numClients: 5)
    {
        clients = Clients.ToArray();
        battles = new CoopBattleController[clients.Length];
        missions = new MockMission[clients.Length];
    }

    private void CommitWhenViewFinishes()
    {
        var leaderView = SelectInfantrySlots();
        leaderView.Setup(v => v.Finish()).Callback(battles[A].OnDeploymentFinished);
        foreach (int i in new[] { B, C })
        {
            var view = new Mock<IArmyDeploymentView>();
            view.SetupGet(v => v.SlotCount).Returns(2);
            view.Setup(v => v.Finish()).Callback(battles[i].OnDeploymentFinished);
            clients[i].Call(() => battles[i].ArmyDeployment.Bind(view.Object));
        }
    }

    [Theory]
    [InlineData(C, false)]
    [InlineData(C, true)]
    [InlineData(A, false)]
    [InlineData(A, true)]
    public void WithdrawalBetweenReadyAndStartHandsOtherPartiesSoldiersToHost(int leaving, bool alreadyAcknowledged)
    {
        using var fixture = new MissionEngineFixture();
        SplitRecruits(fixture, "B");
        CommitWhenViewFinishes();
        SendToHost(C, new NetworkArmyClaimRequest(battleId, "A", 1,
            new ArmyClaim("C", Guid.NewGuid(), slot: 1, generation: 0, captain: true)));
        int remaining = leaving == C ? A : C;
        int held = alreadyAcknowledged ? remaining : leaving;
        var link = clients[held].Resolve<MockBattleNetwork>();
        link.RouteMessages = false;
        clients[A].Call(battles[A].ArmyDeployment.RequestReady);
        if (held == A)
        {
            // Deliver A's Ready, keeping only its subsequent acknowledgment in flight.
            var ready = Assert.Single(link.NetworkSentMessages.GetMessages<NetworkArmyLayout>(), layout => layout.Ready);
            clients[B].Call(() => clients[B].Resolve<IMessageBroker>().Publish(this, ready));
        }
        Assert.All(members, i => Assert.Equal(ArmyPlanPhase.Frozen, battles[i].ArmyDeployment.LocalPlan.Phase));
        var ack = Assert.Single(link.NetworkSentMessages.GetMessages<NetworkArmyPlanApplied>());

        var withdrawal = new MissionPeerLeft(battles[leaving].Session.OwnControllerId, battleId);
        foreach (int i in new[] { remaining, Enemy, Ally, B })
        {
            clients[i].Call(() => clients[i].Resolve<IMessageBroker>().Publish(this, withdrawal));
            if (i != B || alreadyAcknowledged) clients[i].PumpGameThread();
        }
        if (alreadyAcknowledged)
        {
            Assert.Equal(ArmyPlanPhase.Frozen, battles[B].ArmyDeployment.LocalPlan.Phase);
            link.RouteMessages = true;
            clients[held].Call(() => link.Send("B", ack));
        }

        FinishActivation();
        int orphanSlot = leaving == C ? 1 : 0;
        Assert.Null(battles[B].ArmyCombat.Command.Commander(orphanSlot));
        var withdrawn = army.MapEventPartyIds[Array.IndexOf(members, leaving)];
        AssertCommittedRoster(new[] { remaining, B, Enemy }, withdrawn,
            slot => slot == orphanSlot ? "B" : battles[remaining].Session.OwnControllerId);
    }

    [Theory]
    [InlineData(A, MovementOrder.MovementOrderEnum.Stop)]
    [InlineData(C, MovementOrder.MovementOrderEnum.Charge)]
    public void HostAdoptsDisconnectedSupportHeroWithoutTakingCaptainOrders(int captain, MovementOrder.MovementOrderEnum hostOrder)
    {
        using var fixture = new MissionEngineFixture();
        SplitRecruits(fixture, "A");
        SelectInfantrySlots();
        var captainId = battles[captain].Session.OwnControllerId;
        SendToHost(captain, new NetworkArmyClaimRequest(battleId, "A", 1,
            new ArmyClaim(captainId, Guid.NewGuid(), slot: 1, generation: 0, captain: true)));
        clients[B].Call(() => battles[B].ArmyDeployment.RequestClaim(1, captain: false));
        var claims = battles[A].ArmyDeployment.LocalPlan.Claims;
        Assert.Equal(captainId, Assert.Single(claims, claim => claim.Captain && claim.Slot == 1).ControllerId);
        Assert.Equal(heroId, Assert.Single(claims, claim => !claim.Captain && claim.Slot == 1).AgentId);
        clients[A].Call(battles[A].ArmyDeployment.RequestReady);
        foreach (var client in clients) client.PumpGameThread();
        Assert.All(members, i => Assert.True(battles[i].ArmyDeployment.IsActive));

        foreach (int i in new[] { A, C })
            clients[i].Call(() =>
            {
                var slot = missions[i].PlayerTeam.GetFormation((FormationClass)1);
                slot.Shell.SetMovementOrder(MovementOrder.MovementOrderStop);
                slot.IsAIControlled = false;
                clients[i].Resolve<IMessageBroker>().Publish(this, new MissionPeerDisconnected("B", battleId));
            });
        foreach (int i in new[] { A, C }) clients[i].PumpGameThread();

        foreach (int i in new[] { A, C })
            clients[i].Call(() =>
            {
                var slot = missions[i].PlayerTeam.GetFormation((FormationClass)1);
                Assert.Equal(i == captain, battles[i].ArmyCombat.Command.CanOrder(1));
                Assert.False(slot.IsAIControlled);
                Assert.True(clients[i].Resolve<INetworkAgentRegistry>().TryGetAgentInfo(heroId, out var hero));
                Assert.Equal("A", hero.CurrentAuthority);
                Assert.Same(slot.Shell, hero.Agent.Formation);
                Assert.Equal(i == A ? AgentControllerType.AI : AgentControllerType.None, hero.Agent.Controller);
                Assert.Equal(i == A ? hostOrder : MovementOrder.MovementOrderEnum.Stop, slot.Order);
            });
    }

    [Fact]
    public void OutsideHostReceivesEverySurvivorAndSimulatesOnlyOrphanedSoldiers()
    {
        using var fixture = new MissionEngineFixture();
        SplitRecruits(fixture, "enemy");
        CommitWhenViewFinishes();
        clients[B].Call(() => battles[B].ArmyDeployment.RequestClaim(0, captain: true));
        foreach (int i in new[] { Enemy, Ally, B, C })
            clients[i].Call(() => clients[i].Resolve<IMessageBroker>().Publish(this, new MissionPeerDisconnected("A", battleId)));
        foreach (int i in new[] { Enemy, B, C }) clients[i].PumpGameThread();

        clients[Enemy].Call(() => battles[Enemy].ArmyPlans.FreezeFallback(army));
        FinishActivation();
        AssertCommittedRoster(new[] { B, C, Enemy }, withdrawn: null, slot => slot == 0 ? "B" : "enemy");
    }

    private void FinishActivation()
    {
        foreach (var client in clients) client.PumpGameThread();
        // Spawn and activation callbacks can enqueue work on a peer whose turn already passed.
        foreach (var client in clients) client.PumpGameThread();
    }

    private void AssertCommittedRoster(int[] peers, string? withdrawn, Func<int, string> ownerOfSlot)
    {
        var survivors = expected.Where(pair => pair.Value.Party != withdrawn).ToDictionary(pair => pair.Key, pair => pair.Value);
        foreach (int i in peers)
            clients[i].Call(() =>
            {
                var registry = clients[i].Resolve<INetworkAgentRegistry>();
                var agents = registry.GetControllerIds().SelectMany(registry.GetAgents).ToDictionary(info => info.AgentId);
                Assert.Equal(survivors.Keys.OrderBy(id => id), agents.Keys.OrderBy(id => id));
                foreach (var (id, troop) in survivors)
                {
                    var owner = id == heroId ? "B" : ownerOfSlot(troop.Slot);
                    Assert.Equal(owner, agents[id].CurrentAuthority);
                    bool local = battles[i].Session.IsOwn(owner);
                    Assert.Equal(local, registry.IsLocallyControlled(id));
                    Assert.Equal(local ? AgentControllerType.AI : AgentControllerType.None, agents[id].Agent.Controller);
                    var origin = Assert.IsType<CoopAgentOrigin>(agents[id].Agent.Origin);
                    Assert.Equal((troop.Party, troop.Seed), (origin.MapEventPartyId, origin.UniqueSeed));
                }
            });
    }

    [Fact]
    public void ReinforcementsJoinTheirPlannedSlotAndCaptainOnEveryPeer()
    {
        using var fixture = new MissionEngineFixture();
        StartBattle(fixture, "A");
        foreach (int i in members) clients[i].Call(battles[i].OnDeploymentFinished);
        clients[A].Call(() => FieldWave(A, leaderSupply, 2));
        Assert.Equal(0, leaderSupply.NumTroopsNotSupplied);

        var identities = new Dictionary<int, (Guid Id, long Revision)>();
        foreach (int i in members)
            clients[i].Call(() =>
            {
                var registry = clients[i].Resolve<INetworkAgentRegistry>();
                foreach (var (seed, slot, owner) in new[] { (FirstReserveSeed, 0, "B"), (SecondReserveSeed, 1, "C") })
                {
                    var info = Assert.Single(registry.GetAgents(owner), soldier =>
                        soldier.Agent.Origin is CoopAgentOrigin origin && origin.UniqueSeed == seed);
                    var origin = Assert.IsType<CoopAgentOrigin>(info.Agent.Origin);
                    Assert.Equal(army.MapEventPartyIds[0], origin.MapEventPartyId);
                    Assert.Equal(slot, (int)info.Agent.Formation.FormationIndex);
                    Assert.Equal(battles[i].Session.IsOwn(owner), registry.IsLocallyControlled(info.AgentId));
                    if (i == A) identities.Add(seed, (info.AgentId, info.AuthorityRevision));
                    else Assert.Equal(identities[seed], (info.AgentId, info.AuthorityRevision));
                }
            });
    }

    [Fact]
    public void FallenCaptainsTroopsPassToTheHostAndARejoiningPeerSeesNoCommander()
    {
        using var fixture = new MissionEngineFixture();
        StartBattle(fixture, "A");
        foreach (int i in members) missions[i].Shell.MissionBehaviors.Add(battles[i]);
        clients[B].Call(() =>
        {
            var registry = clients[B].Resolve<INetworkAgentRegistry>();
            Assert.True(registry.TryGetAgentInfo(heroId, out var captain));
            var attacker = registry.GetAgents("C").First().Agent;
            var blow = new Blow(attacker.Index) { InflictedDamage = 150 };
            battles[B].OnAgentRemoved(captain.Agent, attacker, AgentState.Killed,
                new KillingBlow(blow, TaleWorlds.Library.Vec3.Zero, TaleWorlds.Library.Vec3.Zero, 0, 0));
        });
        foreach (int i in members)
        {
            clients[i].PumpGameThread();
            clients[i].Call(() =>
            {
                var registry = clients[i].Resolve<INetworkAgentRegistry>();
                Assert.Null(battles[i].ArmyCombat.Command.Commander(0));
                Assert.Equal("C", battles[i].ArmyCombat.Command.Commander(1));
                foreach (var pair in expected.Where(pair => pair.Value.Slot == 0 && pair.Key != heroId))
                {
                    Assert.True(registry.TryGetAgentInfo(pair.Key, out var soldier));
                    Assert.Equal("A", soldier.CurrentAuthority);
                    Assert.Equal(i == A, registry.IsLocallyControlled(pair.Key));
                }
            });
        }

        clients[C].Call(battles[C].OnEndMissionInternal);
        RejoinC(fixture);
        clients[A].Call(() => battles[A].ArmyPlans.CatchUp("C"));
        clients[C].PumpGameThread();
        Assert.True(battles[C].ArmyDeployment.IsActive);
        Assert.Equal("B", Assert.Single(battles[C].ArmyDeployment.LocalPlan.Fallen));
        Assert.Null(battles[C].ArmyCombat.Command.Commander(0));
        Assert.Equal("C", battles[C].ArmyCombat.Command.Commander(1));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejoiningPeerLearnsEarlierWithdrawalUnlessCaptainAlreadyReturned(bool captainReturned)
    {
        using var fixture = new MissionEngineFixture();
        StartBattle(fixture, "A");
        clients[C].Call(battles[C].OnEndMissionInternal);
        clients[A].Call(() => clients[A].Resolve<IMessageBroker>().Publish(this, new MissionPeerLeft("B", battleId)));
        clients[A].PumpGameThread();
        RejoinC(fixture);

        // B's campaign re-entry can reach C before the earlier snapshot from A's mission connection.
        var network = clients[A].Resolve<MockBattleNetwork>();
        network.RouteMessages = false;
        clients[A].Call(() => battles[A].ArmyPlans.CatchUp("C"));
        var snapshot = Assert.Single(network.NetworkSentMessages.GetMessages<NetworkArmyPlan>(), p => p.Departed?.Length > 0);
        Assert.Equal("B", Assert.Single(snapshot.Departed));
        if (captainReturned)
            clients[C].Call(() => clients[C].Resolve<IMessageBroker>().Publish(this, new NetworkMissionPeerEntered("B", battleId)));
        network.RouteMessages = true;
        clients[A].Call(() => network.Send("C", snapshot));
        clients[C].PumpGameThread();

        Assert.True(battles[C].ArmyDeployment.IsActive);
        Assert.Equal(captainReturned ? "B" : null, battles[C].ArmyCombat.Command.Commander(0));
        Assert.Equal("C", battles[C].ArmyCombat.Command.Commander(1));
    }

    private void RejoinC(MissionEngineFixture fixture)
    {
        clients[C].Call(() =>
        {
            var roles = new BattleHostAssignment("A", new[] { "B", "C" }, 1);
            battles[C] = EnterArmyBattle(fixture, clients[C], battleId, new[] { army }, roles).Controller;
        });
    }

    [Theory]
    [InlineData("A")]
    [InlineData("B")]
    public void LeaderSplitsIdenticalRecruitsAndReservesOnlyWithinTheArmy(string host)
    {
        using var fixture = new MissionEngineFixture();
        SplitRecruits(fixture, host);
        foreach (var i in members)
        {
            Assert.True(battles[i].ArmyDeployment.IsRosterReady);
            Assert.Equal(expected.Count, missions[i].Agents.Count);
        }
        var plans = clients[C].InternalMessages.GetMessages<NetworkArmyPlan>().ToArray();
        Assert.Equal(new[] { 1, 2 }, plans.Select(plan => plan.Layout.Revision));
        var reserves = plans.Last().Layout.Reserves;
        Assert.Equal(3, reserves.Length);
        foreach (var party in reserves)
        {
            Assert.Equal(new[] { FirstReserveSeed, SecondReserveSeed }, party.Seeds);
            Assert.Equal(new byte[] { 0, 1 }, party.Slots);
        }
        Assert.Equal(13, expected.Values.Distinct().Count());
        foreach (int i in members.Skip(1))
            clients[i].Call(() =>
            {
                var registry = clients[i].Resolve<INetworkAgentRegistry>();
                foreach (var pair in expected)
                {
                    Assert.True(registry.TryGetAgentInfo(pair.Key, out var info));
                    var origin = Assert.IsType<CoopAgentOrigin>(info.Agent.Origin);
                    Assert.Same(missions[i].PlayerTeam.Shell, info.Agent.Team);
                    Assert.Equal(pair.Value, (origin.MapEventPartyId, origin.UniqueSeed, (int)info.Agent.Formation.FormationIndex));
                }
            });
        foreach (int i in new[] { Enemy, Ally })
        {
            Assert.Null(battles[i].ArmyDeployment.Army);
            Assert.Empty(missions[i].Agents);
            Assert.Empty(clients[i].InternalMessages.GetMessages<NetworkArmyLayout>());
            Assert.Empty(clients[i].InternalMessages.GetMessages<NetworkArmyPlan>());
        }
    }

    [Fact]
    public void LeaderReadyCapturesTheFinalPlacementAndNpcAssignmentsWithoutReapplyingAStaleClaim()
    {
        using var fixture = new MissionEngineFixture();
        SplitRecruits(fixture, "B");
        var leader = battles[A].ArmyDeployment;
        var captain = Guid.NewGuid();
        var support = Guid.NewGuid();
        var position = new Vec2(31f, 48f);
        var direction = new Vec2(0f, 1f);
        var view = SelectInfantrySlots();
        view.Setup(v => v.Capture(1, It.IsAny<Guid[]>(), It.IsAny<int>()))
            .Returns((int slot, Guid[] agents, int generation) =>
                new ArmyFormation(slot, agents, DeploymentFormationClass.Infantry, generation,
                    new[] { FormationFilterType.LowTier }, captain, new[] { support }, position, direction,
                    12f, ArrangementOrder.ArrangementOrderEnum.ShieldWall));
        clients[A].Call(() => leader.SlotRebuilt(1));

        // Only C's claim is stale at A. B's claim on the unchanged slot must still reach the view.
        SendToHost(B, new NetworkArmyClaimRequest(battleId, "A", 1,
            new ArmyClaim("B", heroId, slot: 0, generation: 0, captain: true)));
        ArmyClaim[] displayed = Array.Empty<ArmyClaim>();
        view.Setup(v => v.ApplyClaims(It.IsAny<ArmyClaim[]>())).Callback<ArmyClaim[]>(claims => displayed = claims);
        SendToHost(C, new NetworkArmyClaimRequest(battleId, "A", 1,
            new ArmyClaim("C", Guid.NewGuid(), slot: 1, generation: 0, captain: true)));
        Assert.Equal(2, leader.LocalPlan.Claims.Length);
        Assert.Equal(heroId, Assert.Single(displayed).AgentId);

        clients[A].Call(() =>
        {
            leader.RequestReady();
            leader.RequestReady();
        });
        view.Verify(v => v.LockLayout(), Times.AtLeastOnce);
        Assert.Single(clients[A].Resolve<MockBattleNetwork>().NetworkSentMessages.GetMessages<NetworkArmyLayout>(),
            layout => layout.Ready);
        var active = Assert.Single(clients[C].InternalMessages.GetMessages<NetworkArmyPlan>(),
            plan => plan.Phase == ArmyPlanPhase.Active);
        Assert.Equal(heroId, Assert.Single(active.Claims).AgentId);
        var final = Assert.Single(active.Layout.Formations, slot => slot.Slot == 1);
        Assert.Equal(1, final.Generation);
        Assert.Equal(FormationFilterType.LowTier, Assert.Single(final.Filters));
        Assert.Equal(captain, final.Captain);
        Assert.Equal(support, Assert.Single(final.Support));
        Assert.Equal(position, final.Position);
        Assert.Equal(direction, final.Direction);
        Assert.Equal(12f, final.Width);
        Assert.Equal(ArrangementOrder.ArrangementOrderEnum.ShieldWall, final.Arrangement);
        Assert.Equal(expected.Where(pair => pair.Value.Slot == 1).Select(pair => pair.Key).OrderBy(id => id),
            final.Agents.OrderBy(id => id));
        foreach (int i in members) clients[i].PumpGameThread();
        view.Verify(v => v.Finish(), Times.Once);
    }

    [Fact]
    public void HealthFromTheNewCaptainCanArriveBeforeTheReinforcement()
    {
        using var fixture = new MissionEngineFixture();
        StartBattle(fixture, "A");
        foreach (int i in members) clients[i].Call(battles[i].OnDeploymentFinished);
        var supplier = clients[A].Resolve<MockBattleNetwork>();
        supplier.NetworkSentMessages.Clear();
        supplier.RouteMessages = false;
        clients[A].Call(() => FieldWave(A, leaderSupply, 1));
        var batch = Assert.Single(supplier.NetworkSentMessages.GetMessages<NetworkSpawnBattleAgents>());
        supplier.RouteMessages = true;
        clients[A].Call(() => supplier.Send("B", batch));

        missions[B].Shell.MissionBehaviors.Add(battles[B]);
        clients[B].Call(() =>
        {
            var reinforcement = Assert.Single(clients[B].Resolve<INetworkAgentRegistry>().GetAgents("B"),
                info => info.Agent.Origin is CoopAgentOrigin origin && origin.UniqueSeed == FirstReserveSeed);
            reinforcement.Agent.Health -= 23;
        });
        var loss = Assert.Single(clients[C].InternalMessages.GetMessages<NetworkArmyHealth>());
        var recipient = clients[C].Resolve<INetworkAgentRegistry>();
        Assert.False(recipient.TryGetAgentInfo(loss.AgentId, out _));
        clients[A].Call(() => supplier.Send("C", batch));
        clients[C].Call(() =>
        {
            Assert.True(recipient.TryGetAgentInfo(loss.AgentId, out var puppet));
            Assert.Equal(77f, puppet.Agent.Health);
        });
    }

    [Fact]
    public void TwoNonlethalHitsAcrossATransferKillTheSoldierOnceUnderItsNewOwner()
    {
        using var fixture = new MissionEngineFixture();
        StartBattle(fixture, "A");
        var mirrors = new Dictionary<(int Peer, Guid Soldier), MirrorAgent>();
        foreach (int i in members)
            foreach (var info in clients[i].Resolve<INetworkAgentRegistry>().GetAgents("B"))
            {
                Assert.True(AgentMirror.TryGet(info.Agent, out var mirror));
                mirrors.Add((i, info.AgentId), mirror);
            }

        var victim = TransferAcrossHits("A", recipientDamage: 45f)[0].AgentId;
        foreach (int i in members)
        {
            Assert.Equal(i == C ? 1 : 0, mirrors[(i, victim)].DieCalls);
            Assert.False(mirrors[(i, victim)].IsActive);
            var deaths = clients[i].Resolve<MockBattleNetwork>().NetworkSentMessages.GetMessages<NetworkBattleAgentDied>();
            var casualties = clients[i].NetworkSentMessages.GetMessages<NetworkRequestBattleCasualty>();
            if (i == C)
            {
                Assert.Equal(victim, Assert.Single(deaths).AgentId);
                Assert.Equal(expected[victim].Party, Assert.Single(casualties).MapEventPartyId);
            }
            else
            {
                Assert.Empty(deaths);
                Assert.Empty(casualties);
            }
        }
    }

    private const float SenderDamage = 58f;

    [Theory]
    [InlineData("A")]
    [InlineData("B")]
    public void HealthChangesOnBothSidesOfATransferFollowTheSameFiveSoldiersOnce(string host)
    {
        using var fixture = new MissionEngineFixture();
        StartBattle(fixture, host);
        const float recipientDamage = 19f;
        var moved = TransferAcrossHits(host, recipientDamage);
        var transferred = moved.Select(move => move.AgentId).ToHashSet();
        Assert.Equal(5, transferred.Count);
        Assert.All(transferred, id => Assert.Equal(0, expected[id].Slot));
        foreach (var i in members)
            clients[i].Call(() =>
            {
                var registry = clients[i].Resolve<INetworkAgentRegistry>();
                foreach (var pair in expected)
                {
                    Assert.True(registry.TryGetAgentInfo(pair.Key, out var info));
                    var origin = Assert.IsType<CoopAgentOrigin>(info.Agent.Origin);
                    Assert.Equal(pair.Value.Party, origin.MapEventPartyId);
                    Assert.Equal(pair.Value.Seed, origin.UniqueSeed);
                    if (pair.Key == heroId)
                    {
                        Assert.Equal("B", info.CurrentAuthority);
                        continue;
                    }
                    int slot = transferred.Contains(pair.Key) ? 1 : pair.Value.Slot;
                    Assert.Equal(slot, (int)info.Agent.Formation.FormationIndex);
                    Assert.Equal(slot == 0 ? "B" : "C", info.CurrentAuthority);
                    if (!transferred.Contains(pair.Key)) continue;
                    float damageTaken = SenderDamage + (pair.Key == moved[0].AgentId ? recipientDamage : 0f);
                    Assert.Equal(100f - damageTaken, info.Agent.Health);
                }
            });
    }

    private ArmyTransfer[] TransferAcrossHits(string host, float recipientDamage)
    {
        // The real health setter patch finds the active controller through Mission.Current.
        foreach (int i in members) missions[i].Shell.MissionBehaviors.Add(battles[i]);
        // Hold B's last damage on its own link until the host has accepted B's transfer.
        var sender = clients[B].Resolve<MockBattleNetwork>();
        sender.RouteMessages = false;
        clients[B].Call(() =>
        {
            var registry = clients[B].Resolve<INetworkAgentRegistry>();
            foreach (var agent in registry.GetAgents("B").Where(a => a.AgentId != heroId))
                agent.Agent.Health -= SenderDamage;
        });
        var damage = sender.NetworkSentMessages.GetMessages<NetworkArmyHealth>().ToArray();
        var sourceIds = expected.Where(pair => pair.Value.Slot == 0 && pair.Key != heroId).Select(pair => pair.Key);
        Assert.Equal(sourceIds.OrderBy(id => id), damage.Select(hit => hit.AgentId).OrderBy(id => id));
        sender.RouteMessages = true;
        var hostNetwork = clients[hostIndex].Resolve<MockBattleNetwork>();
        hostNetwork.RouteMessages = false;
        Move(B, new[] { 0 }, 1, 5);
        var decision = Assert.Single(hostNetwork.NetworkSentMessages.GetMessages<NetworkArmyPlan>(),
            plan => plan.Transfers?.Length > 0);
        var moved = decision.Transfers;
        Assert.Equal(5, moved.Length);
        hostNetwork.RouteMessages = true;
        clients[hostIndex].Call(() => hostNetwork.Send("C", decision));
        // C's first hit reaches the other survivor before the decision. The late B hit must not heal it.
        clients[C].Call(() =>
        {
            Assert.True(clients[C].Resolve<INetworkAgentRegistry>().TryGetAgentInfo(moved[0].AgentId, out var first));
            first.Agent.Health -= recipientDamage;
            var hit = Assert.Single(clients[C].Resolve<MockBattleNetwork>().NetworkSentMessages.GetMessages<NetworkArmyHealth>());
            Assert.Equal(first.AgentId, hit.AgentId);
            Assert.Equal(recipientDamage, hit.Damage);
        });
        clients[hostIndex].Call(() => hostNetwork.Send(host == "A" ? "B" : "A", decision));
        clients[B].Call(() =>
        {
            foreach (var hit in damage) sender.SendAll(hit);
        });
        return moved;
    }

    private Guid SplitWithCompanion(MissionEngineFixture fixture)
    {
        var companion = CreateRegisteredObject<CharacterObject>();
        var npc = CreateRegisteredObject<Hero>();
        foreach (int i in members)
            clients[i].Call(() =>
            {
                Assert.True(clients[i].ObjectManager.TryGetObject<CharacterObject>(companion, out var character));
                Assert.True(clients[i].ObjectManager.TryGetObject<Hero>(npc, out var hero));
                character.HeroObject = hero;
            });
        SplitRecruits(fixture, "B", companion);
        // The companion comes from B's party, but only A leads the army.
        return expected.Single(pair => pair.Value.Party == army.MapEventPartyIds[1] && pair.Value.Seed == FirstRecruitSeed).Key;
    }

    [Fact]
    public void OnlyTheLeaderMayMoveAnotherPartysCompanionAndCannotDisplaceAPlayerWithIt()
    {
        using var fixture = new MissionEngineFixture();
        var captain = SplitWithCompanion(fixture);
        SelectInfantrySlots();
        foreach (int i in members)
            clients[i].Call(() =>
            {
                var controls = battles[i].ArmyDeployment;
                var registry = clients[i].Resolve<INetworkAgentRegistry>();
                Assert.True(registry.TryGetAgentInfo(captain, out var npcCaptain));
                Assert.True(registry.TryGetAgentInfo(heroId, out var player));
                Assert.True(npcCaptain.Agent.Character.IsHero);
                Assert.Equal(i == A, controls.CanMoveNpc(npcCaptain.Agent));
                Assert.False(controls.CanMoveNpc(player.Agent));
                Assert.Equal(i == A, controls.CanTakeCaptainSeat(isMainHero: false, incumbent: null));
                Assert.False(controls.CanTakeCaptainSeat(isMainHero: false, player.Agent));
                Assert.True(controls.CanTakeCaptainSeat(isMainHero: true, npcCaptain.Agent));
            });
    }

    [Fact]
    public void TransferLeavesTheNpcCaptainInTheEmptiedSourceSlot()
    {
        using var fixture = new MissionEngineFixture();
        var captain = SplitWithCompanion(fixture);
        var view = SelectInfantrySlots();
        view.Setup(v => v.Capture(0, It.IsAny<Guid[]>(), It.IsAny<int>()))
            .Returns((int slot, Guid[] agents, int generation) =>
                new ArmyFormation(slot, agents, DeploymentFormationClass.Infantry, generation, captain: captain));
        clients[A].Call(() =>
        {
            battles[A].ArmyDeployment.LayoutChanged();
            battles[A].ArmyDeployment.RequestReady();
        });
        foreach (var client in clients) client.PumpGameThread();
        Move(A, new[] { 0 }, 1, 6);

        foreach (int i in members)
        {
            var plan = battles[i].ArmyDeployment.LocalPlan;
            Assert.Equal(5, plan.Transfers.Length);
            Assert.DoesNotContain(plan.Transfers, transfer => transfer.AgentId == captain);
            clients[i].Call(() =>
            {
                var registry = clients[i].Resolve<INetworkAgentRegistry>();
                Assert.True(registry.TryGetAgentInfo(captain, out var info));
                Assert.Equal(0, (int)info.Agent.Formation.FormationIndex);
            });
        }
    }

    [Fact]
    public void MultiSourceMoveRefillsTheCaptainsEmptyFormationWithoutChangingTheLeaderOfUnusedSlots()
    {
        using var fixture = new MissionEngineFixture();
        StartBattle(fixture, "B");
        RefillEmptyFormation();
        foreach (var i in members)
            clients[i].Call(() =>
            {
                var registry = clients[i].Resolve<INetworkAgentRegistry>();
                var command = battles[i].ArmyCombat.Command;
                Assert.Equal("B", command.Commander(0));
                Assert.Equal(3, registry.GetAgents("B").Count(info => info.AgentId != heroId));
                Assert.Equal(7, registry.GetAgents("C").Count());
                Assert.Equal(new[] { 2, 3 }, registry.GetAgents("A")
                    .Select(info => (int)info.Agent.Formation.FormationIndex).OrderBy(slot => slot));
            });
    }

    [Theory]
    [InlineData("A")]
    [InlineData("B")]
    public void SuccessorRecoversTheLastTransferFromTheOnlyRecipient(string host)
    {
        using var fixture = new MissionEngineFixture();
        StartBattle(fixture, host);
        RefillEmptyFormation();

        var hostNetwork = clients[hostIndex].Resolve<MockBattleNetwork>();
        // Only the recipient learns the last transfer before the host drops.
        hostNetwork.RouteMessages = false;
        Move(B, new[] { 0 }, 1, 2);
        var interrupted = hostNetwork.NetworkSentMessages.GetMessages<NetworkArmyPlan>().Last();
        hostNetwork.RouteMessages = true;
        clients[hostIndex].Call(() => hostNetwork.Send("C", interrupted));
        var survivors = members.Where(i => i != hostIndex).ToArray();
        foreach (var i in survivors)
            clients[i].Call(() => clients[i].Resolve<IMessageBroker>().Publish(this, new MissionPeerDisconnected(host, battleId)));
        var successor = host == "A" ? "B" : "A";
        foreach (var i in survivors)
            clients[i].Call(() => clients[i].Resolve<IMessageBroker>().Publish(this,
                new NetworkBattleHostAssigned(battleId, successor, new[] { "C" }, 2)));
        foreach (var i in survivors) clients[i].PumpGameThread();
        foreach (var i in survivors)
            clients[i].Call(() =>
            {
                var registry = clients[i].Resolve<INetworkAgentRegistry>();
                Assert.Equal(9, registry.GetAgents("C").Count());
                foreach (var move in interrupted.Transfers)
                {
                    Assert.True(registry.TryGetAgentInfo(move.AgentId, out var info));
                    string commander = move.Slot switch { 0 => "B", 1 => "C", _ => "A" };
                    Assert.Equal(commander == host ? successor : commander, info.CurrentAuthority);
                    Assert.Equal(move.Slot, (int)info.Agent.Formation.FormationIndex);
                    Assert.Equal(ArmyCommand.AuthorityRevision(2) + (commander == host ? 1 : 0), info.AuthorityRevision);
                }
            });
    }

    private void RefillEmptyFormation()
    {
        // Soldier totals in slots 0 through 3, excluding the player hero.
        Move(B, new[] { 0 }, 1, 5);  // 1, 11, 0, 0
        Move(C, new[] { 1 }, 0, 1);  // 2, 10, 0, 0
        Move(B, new[] { 0 }, 2, 2);  // 0, 10, 2, 0
        Move(C, new[] { 1 }, 2, 3);  // 0, 7, 5, 0
        Move(A, new[] { 2 }, 3, 3);  // 0, 7, 2, 3
        Move(A, new[] { 2, 3 }, 0, 3);  // 3, 7, 1, 1
    }

    private void Move(int index, int[] sources, int destination, int count) =>
        clients[index].Call(() => battles[index].ArmyPlans.RequestTransfer(sources, destination, count));

    private void SendToHost(int index, IMessage message) => clients[index].Call(() =>
    {
        if (index == hostIndex) clients[index].Resolve<IMessageBroker>().Publish(this, message);
        else clients[index].Resolve<MockBattleNetwork>().Send(battles[hostIndex].Session.OwnControllerId, message);
    });

    private void StartBattle(MissionEngineFixture fixture, string host)
    {
        SplitRecruits(fixture, host);
        SelectInfantrySlots();
        clients[A].Call(() =>
        {
            battles[A].ArmyDeployment.SlotRebuilt(0);
            battles[A].ArmyDeployment.Flush(0);
        });
        clients[B].Call(() => battles[B].ArmyDeployment.RequestClaim(0, captain: true));
        var captain = Assert.Single(battles[A].ArmyDeployment.LocalPlan.Claims);
        Assert.Equal((heroId, 1), (captain.AgentId, captain.Generation));
        SendToHost(C, new NetworkArmyClaimRequest(battleId, "A", 1,
            new ArmyClaim("C", Guid.NewGuid(), slot: 1, generation: 0, captain: true)));
        clients[A].Call(battles[A].ArmyDeployment.RequestReady);
        foreach (var client in clients) client.PumpGameThread();
        Assert.All(members, i => Assert.True(battles[i].ArmyDeployment.IsActive));
    }

    // Only the native slot selectors are absent. Capture membership from A's fielded agents.
    private Mock<IArmyDeploymentView> SelectInfantrySlots()
    {
        var view = new Mock<IArmyDeploymentView>();
        view.SetupGet(v => v.SlotCount).Returns(2);
        view.Setup(v => v.Capture(It.IsAny<int>(), It.IsAny<Guid[]>(), It.IsAny<int>()))
            .Returns((int slot, Guid[] agents, int generation) =>
                new ArmyFormation(slot, agents, DeploymentFormationClass.Infantry, generation));
        clients[A].Call(() =>
        {
            var leader = battles[A].ArmyDeployment;
            leader.Bind(view.Object);
            leader.LayoutChanged();
            leader.Flush(0);
        });
        return view;
    }

    private void SplitRecruits(MissionEngineFixture fixture, string host, string? companion = null)
    {
        hostIndex = host switch { "A" => A, "B" => B, "enemy" => Enemy, _ => throw new ArgumentException(nameof(host)) };
        (battleId, var partyIds, var heroIds) = SetupCoopBattleWithHeroes("A", "enemy", "B", "C", "ally");
        var partyKeys = AttackerPartyIds(partyIds[A], partyIds[B], partyIds[C]);
        var characterId = CreateRegisteredObject<CharacterObject>();
        var playerId = CreateRegisteredObject<CharacterObject>();
        army = new BattleArmy("A", new[] { "A", "B", "C" }, partyKeys);
        var assignment = new BattleHostAssignment(host, army.Controllers.Where(id => id != host).ToArray(), 1);
        for (int i = 0; i < clients.Length; i++)
        {
            var client = clients[i];
            client.Call(() =>
            {
                Assert.True(client.ObjectManager.TryGetObject<CharacterObject>(playerId, out var character));
                Assert.True(client.ObjectManager.TryGetObject<Hero>(heroIds[B], out var hero));
                character.HeroObject = hero;
                Assert.True(client.ObjectManager.TryGetObject<MobileParty>(partyIds[B], out var party));
                party.Party.SetCustomName(new TaleWorlds.Localization.TextObject("B"));
                (missions[i], battles[i]) = EnterArmyBattle(fixture, client, battleId, new[] { army }, assignment,
                    i == Enemy ? BattleSideEnum.Defender : BattleSideEnum.Attacker);
                BattleSpawnGate.BeginBattle(battleId);
                foreach (string id in army.Controllers)
                    if (!battles[i].Session.IsOwn(id))
                        client.Resolve<IMessageBroker>().Publish(this, new NetworkMissionPeerEntered(id, battleId));
            });
        }

        for (int i = 0; i < members.Length; i++)
            FieldRecruits(members[i], partyKeys[i], characterId, playerId, companion);

        foreach (int i in members)
            clients[i].Call(battles[i].ArmyDeployment.OpenLayout);

        clients[A].Call(() =>
        {
            battles[A].OnMissionTick(0f);
            var registry = clients[A].Resolve<INetworkAgentRegistry>();
            foreach (var agent in missions[A].Agents)
            {
                Assert.True(registry.TryGetAgentInfo(agent, out var info));
                var origin = Assert.IsType<CoopAgentOrigin>(agent.Origin);
                int slot = origin.UniqueSeed < SecondSlotSeed ? 0 : 1;
                expected.Add(info.AgentId, (origin.MapEventPartyId, origin.UniqueSeed, slot));
                agent.Formation = missions[A].PlayerTeam.GetFormation((FormationClass)slot).Shell;
                clients[A].Resolve<IMessageBroker>().Publish(this, new BattleAgentFormationChanged(agent));
            }
            battles[A].OnMissionTick(0f);
        });

        heroId = expected.Single(pair => pair.Value.Seed == PlayerHeroSeed).Key;
    }

    private void FieldRecruits(int i, string partyId, string characterId, string playerId, string? companion)
    {
        var client = clients[i];
        client.Call(() =>
        {
            var supplier = new CoopTroopSupplier(battleId, BattleSideEnum.Attacker, client.ObjectManager, new BattleAgentBudget());
            var entries = Enumerable.Range(FirstRecruitSeed, 4).Select(seed => new TroopReserveEntry(seed, characterId, 0)).ToList();
            if (i == B && companion != null) entries[0] = new TroopReserveEntry(FirstRecruitSeed, companion, 0);
            if (i == B) entries.Add(new TroopReserveEntry(PlayerHeroSeed, playerId, 0));
            int initialCount = entries.Count;
            entries.Add(new TroopReserveEntry(FirstReserveSeed, characterId, 0));
            entries.Add(new TroopReserveEntry(SecondReserveSeed, characterId, 0));
            supplier.SetReserve(new[] { new PartyReserve(partyId, 0, entries.ToArray(), isReceiverPlayerParty: true) },
                sideTotal: 19, playerOwnedParties: 3, authoritativeBattleSize: 1000);
            if (i == A) leaderSupply = supplier;
            FieldWave(i, supplier, initialCount);
            Assert.Equal(2, supplier.NumTroopsNotSupplied);
        });
    }

    private void FieldWave(int i, CoopTroopSupplier supplier, int count)
    {
        FieldArmyWave(clients[i], missions[i], supplier, count);
        WithArmySupplier(battleId, supplier, () => battles[i].OnMissionTick(0f));
    }
}
