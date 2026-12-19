using Coop.Api.Messaging;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.Mock;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.Entity;
using GameInterface.Services.MapEvents;
using Missions.Battles;
using Missions.Messages;
using TaleWorlds.Core;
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
    public void LeaderCanSeatACompanionInPlaceOfACaptainWhoLeft()
    {
        using var fixture = new MissionEngineFixture();
        var (battleId, clients, _) = OpenArmyLayouts(fixture, new BattleHostAssignment("B", new[] { "A", "C" }, 1));
        var companion = Guid.NewGuid();
        void Layout(int revision, Guid captain) => clients["A"].Call(() => clients["A"].Resolve<MockBattleNetwork>().Send("B",
            new NetworkArmyLayout(battleId, "A", revision, new[]
            {
                new ArmyFormation(0, Array.Empty<Guid>(), DeploymentFormationClass.Infantry, 0, captain: captain),
            })));
        NetworkArmyPlan Latest() => clients["A"].InternalMessages.GetMessages<NetworkArmyPlan>().Last();

        Layout(1, Guid.Empty);
        clients["C"].Call(() => clients["C"].Resolve<MockBattleNetwork>().Send("B", new NetworkArmyClaimRequest(battleId, "A", 1,
            new ArmyClaim("C", Guid.NewGuid(), slot: 0, generation: 0, captain: true))));
        foreach (var id in new[] { "A", "B" })
        {
            clients[id].Call(() => clients[id].Resolve<IMessageBroker>().Publish(this, new MissionPeerLeft("C", battleId)));
            clients[id].PumpGameThread();
        }

        // Other edits keep the seat for C's return.
        Layout(2, Guid.Empty);
        Assert.Equal("C", Assert.Single(Latest().Claims).ControllerId);

        Layout(3, companion);
        Assert.Equal(companion, Assert.Single(Latest().Layout.Formations).Captain);
        Assert.Empty(Latest().Claims ?? Array.Empty<ArmyClaim>());
        foreach (var id in clients.Keys) clients[id].PumpGameThread();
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
