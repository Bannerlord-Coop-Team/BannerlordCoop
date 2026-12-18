using Common.Messaging;
using E2E.Tests.Environment.Mock;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.MapEvents.TroopSupply.Messages;
using Missions;
using Missions.Battles;
using Missions.Messages;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using TaleWorlds.Library;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>Exercises private roster recovery when the leader disconnects during team setup.</summary>
public class ArmyInitialDeploymentTests : MissionTestEnvironment
{
    public ArmyInitialDeploymentTests(ITestOutputHelper output) : base(output, numClients: 4) { }

    [Fact]
    public void NewHostRecoversFilteredLayoutFromOneSurvivorBeforeConsideringLateReserveGrant()
    {
        using var fixture = new MissionEngineFixture();
        var (battleId, _) = SetupCoopBattle("A", "enemy", "B", "C");
        var clients = Clients.ToArray();
        var army = new BattleArmy("A", new[] { "A", "C", "B" }, new[] { "leaderParty" });
        var survivors = new[] { 2, 3 };
        var deployments = new IArmyDeployment[clients.Length];
        foreach (int i in survivors)
        {
            var client = clients[i];
            client.Call(() =>
            {
                CreateConnectedMission(fixture, client, battleId);
                deployments[i] = client.Resolve<CoopBattleController>().Deployment.ArmyDeployment;
                Assert.True(client.ObjectManager.TryGetObject<MapEvent>(battleId, out var battle));
                client.Resolve<IMessageBroker>().Publish(this, new PlayerEnteredBattle(battle, new[] { army }));
                client.Resolve<IBattleHostRegistry>().Set(battleId, new BattleHostAssignment("A", new[] { "B", "C" }, 1));
                deployments[i].OpenLayout();
            });
        }

        var layout = new NetworkArmyDeployment(battleId, "A", 5, new[]
        {
            new ArmyFormation(0, Array.Empty<Guid>(), DeploymentFormationClass.Infantry, 0,
                new[] { FormationFilterType.HighTier }),
        });
        clients[3].Call(() => clients[3].Resolve<IMessageBroker>().Publish(this,
            new NetworkArmyPlan(layout, 1, 7, Array.Empty<ArmyClaim>())));
        foreach (int i in survivors)
            clients[i].Call(() => clients[i].Resolve<IMessageBroker>().Publish(this, new MissionPeerDisconnected("A", battleId)));
        foreach (int i in survivors)
            clients[i].Call(() => clients[i].Resolve<IMessageBroker>().Publish(this,
                new NetworkBattleHostAssigned(battleId, "B", new[] { "C" }, 2)));
        clients[2].Call(() =>
        {
            clients[2].Resolve<IMessageBroker>().Publish(this, new NetworkBattleTroopReserve(battleId, 1,
                new[] { new PartyReserve(army.MapEventPartyIds[0], 0, Array.Empty<TroopReserveEntry>()) }, 0, 0, 2, 1000));
            Assert.True(deployments[2].CanReady);
            Assert.Equal(5, deployments[2].LocalPlan.Layout.Revision);
            Assert.Equal(FormationFilterType.HighTier, Assert.Single(deployments[2].LocalPlan.Layout.Formations[0].Filters));
            Assert.DoesNotContain(clients[2].Resolve<MockBattleNetwork>().NetworkSentMessages.GetMessages<NetworkRequestArmyPlan>(),
                request => request.HostGrants != null);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OutsideHostCanStartWithoutALayoutOnlyAfterTheLastArmyPlayerDisconnects(bool returnBeforeReady)
    {
        using var fixture = new MissionEngineFixture();
        var (battleId, parties, heroes) = SetupCoopBattleWithHeroes("A", "enemy", "B", "C");
        var clients = Clients.ToArray();
        var host = clients[1];
        string PartyId(int i)
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(parties[i], out var party));
            var member = party.MapEvent.AttackerSide.Parties.Single(p => p.Party == party.Party);
            Assert.True(Server.ObjectManager.TryGetId(member, out var id));
            return id;
        }
        var keys = new string[2];
        Server.Call(() => { keys[0] = PartyId(0); keys[1] = PartyId(2); });
        var army = new BattleArmy("A", new[] { "A", "B" }, keys);
        var characterId = CreateRegisteredObject<CharacterObject>();
        var roles = new BattleHostAssignment("enemy", new[] { "A", "B" }, 1);
        IBattleDeploymentCoordinator hostDeployment = null!;
        IArmyDeployment leaderDeployment = null!;
        var inquiries = new List<InquiryData>();
        void Capture(InquiryData inquiry, bool pause, bool prioritize) => inquiries.Add(inquiry);
        // Publicizer exposes the backing field with the event's name (CS0229).
        var show = typeof(InformationManager).GetEvent("OnShowInquiry")!;
        Action<InquiryData, bool, bool> capture = Capture;
        show.AddEventHandler(null, capture);
        try
        {
            host.Call(() =>
            {
                var mission = CreateConnectedMission(fixture, host, battleId);
                mission.PlayerTeam = mission.DefenderTeam;
                var deployment = hostDeployment = host.Resolve<CoopBattleController>().Deployment;
                var broker = host.Resolve<IMessageBroker>();
                Assert.True(host.ObjectManager.TryGetObject<MapEvent>(battleId, out var battle));
                broker.Publish(this, new PlayerEnteredBattle(battle, new[] { army }));
                host.Resolve<IBattleHostRegistry>().Set(battleId, roles);
                host.Resolve<MockBattleNetwork>().RouteMessages = false;
                deployment.ArmyDeployment.InitialSpawnsSent();
                if (!returnBeforeReady) deployment.OnLocalDeploymentFinished();
                broker.Publish(this, new NetworkArmyMemberAbsent(battleId, "A"));
                Assert.Empty(inquiries);
                broker.Publish(this, new MissionPeerDisconnected("B", battleId));
                var ready = Assert.Single(inquiries);
                Assert.Null(deployment.ArmyDeployment.LocalPlan);
                Assert.False(deployment.ArmyDeployment.CanEdit);
                Assert.False(deployment.IsActivated);
                if (returnBeforeReady)
                {
                    var supplier = new CoopTroopSupplier(battleId, BattleSideEnum.Attacker, host.ObjectManager, new BattleAgentBudget());
                    supplier.SetReserve(new[] { new PartyReserve(keys[1], 1, new[] { new TroopReserveEntry(16, characterId, 0) }) }, 2, 1, 1000);
                    CoopTroopSupplierRegistry.Register(supplier);
                    try { broker.Publish(this, new NetworkMissionPeerEntered("A", battleId)); }
                    finally { CoopTroopSupplierRegistry.ClearBattle(battleId); }
                }
                ready.AffirmativeAction();
                deployment.Tick(0);
                Assert.Equal(!returnBeforeReady, deployment.IsActivated);
                Assert.Equal(returnBeforeReady, deployment.ArmyDeployment.WaitingForArmies);
            });
        }
        finally
        {
            show.RemoveEventHandler(null, capture);
        }

        var leader = clients[0];
        leader.Call(() =>
        {
            CreateConnectedMission(fixture, leader, battleId);
            leaderDeployment = leader.Resolve<CoopBattleController>().Deployment.ArmyDeployment;
            Assert.True(leader.ObjectManager.TryGetObject<MapEvent>(battleId, out var battle));
            leader.Resolve<IMessageBroker>().Publish(this, new PlayerEnteredBattle(battle, new[] { army }));
            leader.Resolve<IBattleHostRegistry>().Set(battleId, roles);
        });
        // Let the environment deliver the initial reserve before staging the server's advanced pointer.
        leader.Call(() =>
        {
            if (returnBeforeReady)
            {
                Assert.True(leader.ObjectManager.TryGetObject<Hero>(heroes[0], out var hero));
                Game.Current.PlayerTroop = hero.CharacterObject;
                Assert.True(leader.ObjectManager.TryGetObject<MobileParty>(parties[0], out var party));
                party.Party.SetCustomName(new TaleWorlds.Localization.TextObject("A"));
                Assert.True(leader.ObjectManager.TryGetId(hero.CharacterObject, out var id));
                var supplier = new CoopTroopSupplier(battleId, BattleSideEnum.Attacker, leader.ObjectManager, new BattleAgentBudget());
                supplier.SetReserve(new[] { new PartyReserve(keys[0], 1, new[] { new TroopReserveEntry(15, id, 0) },
                    isReceiverPlayerParty: true) }, 2, 1, 1000);
                Assert.True(supplier.WasPlayerHeroSupplied());
                CoopTroopSupplierRegistry.ClearBattle(battleId);
                CoopTroopSupplierRegistry.Register(supplier);
            }
        });
        host.Call(() =>
        {
            var network = host.Resolve<MockBattleNetwork>();
            network.RouteMessages = true;
            if (returnBeforeReady)
            {
                var reply = Assert.Single(network.DirectMessageSends, x => x.ControllerId == "A" && x.Message is NetworkRequestArmyPlan);
                network.Send("A", reply.Message);
            }
            if (!returnBeforeReady)
                host.Resolve<IMessageBroker>().Publish(this, new NetworkMissionPeerEntered("A", battleId));
            hostDeployment.CatchUpJoiner("A");
        });
        leader.Call(() =>
        {
            var deployment = leaderDeployment;
            if (returnBeforeReady)
            {
                try
                {
                    var supplier = Assert.Single(CoopTroopSupplierRegistry.GetSuppliers(battleId));
                    Assert.True(leader.ObjectManager.TryGetObject<Hero>(heroes[0], out var hero));
                    Game.Current.PlayerTroop = hero.CharacterObject;
                    Assert.False(supplier.WasPlayerHeroSupplied());
                    Assert.Same(Hero.MainHero.CharacterObject, Assert.Single(supplier.SupplyTroops(1)).Troop);
                    deployment.CreateRoster(Array.Empty<Guid>());
                }
                finally { CoopTroopSupplierRegistry.ClearBattle(battleId); }
            }
            deployment.OpenLayout();
            deployment.Flush(0);
            Assert.Equal(returnBeforeReady, deployment.CanEdit);
            Assert.Equal(returnBeforeReady, deployment.CanReady);
            Assert.Equal(!returnBeforeReady, deployment.IsActive);
            if (!returnBeforeReady) Assert.Null(deployment.LocalPlan.Layout);
            else
            {
                deployment.RequestReady();
                var reserve = Assert.Single(deployment.LocalPlan.Layout.Reserves);
                Assert.Equal(keys[1], reserve.PartyId);
                Assert.Equal(16, Assert.Single(reserve.Seeds));
            }
        });
        leader.PumpGameThread();
        host.PumpGameThread();
    }

    [Theory]
    [InlineData("B", "B")]
    [InlineData("C", "B")]
    [InlineData(null, "B")]
    [InlineData("B", "C")]
    [InlineData(null, "enemy")]
    public void HostWaitsForLateSurvivorAndReconcilesRegrantedPartiesWithAdoptedAgents(string? partialRecipient, string finalHost)
    {
        using var fixture = new MissionEngineFixture();
        var (battleId, parties, heroes) = SetupCoopBattleWithHeroes("A", "enemy", "B", "C");
        var clients = Clients.ToArray();
        var characterId = CreateRegisteredObject<CharacterObject>();
        var playerId = CreateRegisteredObject<CharacterObject>();
        var members = new[] { 0, 2, 3 };
        var missions = new MockMission[clients.Length];
        var battles = new CoopBattleController[clients.Length];
        var suppliers = new CoopTroopSupplier[clients.Length];
        var keys = new string[clients.Length];
        Server.Call(() =>
        {
            foreach (int i in members)
            {
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(parties[i], out var party));
                var entry = party.MapEvent.AttackerSide.Parties.Single(p => p.Party == party.Party);
                Assert.True(Server.ObjectManager.TryGetId(entry, out keys[i]));
            }
        });
        var army = new BattleArmy("A", new[] { "A", "B", "C" }, members.Select(i => keys[i]).ToArray());
        bool outside = finalHost == "enemy";
        var entries = new[] { new TroopReserveEntry(15, characterId, 0), new TroopReserveEntry(16, characterId, 0) };
        PartyReserve Own(int index) => new(keys[index], 0,
            index == 3 ? new[] { new TroopReserveEntry(15, playerId, 0), entries[1] } : entries, isReceiverPlayerParty: true);
        foreach (int i in outside ? members.Append(1) : members)
        {
            var client = clients[i];
            client.Call(() =>
            {
                Assert.True(client.ObjectManager.TryGetObject<CharacterObject>(playerId, out var character));
                Assert.True(client.ObjectManager.TryGetObject<Hero>(heroes[3], out var hero));
                character.HeroObject = hero;
                Assert.True(client.ObjectManager.TryGetObject<MobileParty>(parties[3], out var party));
                party.Party.SetCustomName(new TaleWorlds.Localization.TextObject("C"));
                var mission = missions[i] = CreateConnectedMission(fixture, client, battleId);
                mission.PlayerTeam = i == 1 ? mission.DefenderTeam : mission.AttackerTeam;
                battles[i] = client.Resolve<CoopBattleController>();
                Assert.True(client.ObjectManager.TryGetObject<MapEvent>(battleId, out var battle));
                client.Resolve<IMessageBroker>().Publish(this, new PlayerEnteredBattle(battle, new[] { army }));
                client.Resolve<IBattleHostRegistry>().Set(battleId, new BattleHostAssignment(
                    outside ? "enemy" : "B", outside ? army.Controllers : new[] { "A", "C" }, 1));
                BattleSpawnGate.BeginBattle(battleId);
                var supplier = suppliers[i] = new CoopTroopSupplier(battleId, BattleSideEnum.Attacker,
                    client.ObjectManager, new BattleAgentBudget());
                if (i != 1) supplier.SetReserve(new[] { Own(i) }, 6, 3, 1000);
            });
        }

        // The headless clients share one process. Scope the actual supplier registry to the acting owner.
        void Tick(int i, bool field = false)
        {
            var client = clients[i];
            client.Call(() =>
            {
                CoopTroopSupplierRegistry.ClearBattle(battleId);
                CoopTroopSupplierRegistry.Register(suppliers[i]);
                try
                {
                    if (field)
                    {
                        var mission = missions[i];
                        var origin = Assert.Single(suppliers[i].SupplyTroops(1));
                        var agent = mission.SpawnAgent(new AgentBuildData(origin.Troop).TroopOrigin(origin)
                            .Team(mission.AttackerTeam.Shell).Controller(AgentControllerType.AI));
                        agent.Formation = mission.AttackerTeam.GetFormation(FormationClass.Infantry).Shell;
                        client.Resolve<IMessageBroker>().Publish(this, new AgentSpawnedInBattle(agent));
                    }
                    battles[i].OnMissionTick(0f);
                }
                finally
                {
                    CoopTroopSupplierRegistry.ClearBattle(battleId);
                }
            });
        }

        var host = battles[2].Deployment.ArmyDeployment;
        var follower = battles[3].Deployment.ArmyDeployment;
        var receiver = partialRecipient == "B" ? 2 : 3;
        missions[2].DeploymentInProgress = true;
        missions[2].DeploymentController.TeamSetupOver = true;
        Tick(2, field: true);
        if (partialRecipient != null)
        {
            missions[receiver].DeploymentInProgress = true;
            missions[receiver].DeploymentController.TeamSetupOver = false;
            var network = clients[0].Resolve<MockBattleNetwork>();
            network.RouteMessages = false;
            Tick(0, field: true);
            network.RouteMessages = true;
            // Only one link gets the spawn batch, with no roster marker, and team setup defers it.
            var batch = Assert.Single(network.DirectMessageSends,
                s => s.ControllerId == partialRecipient && s.Message is NetworkSpawnBattleAgents);
            clients[0].Call(() => network.Send(partialRecipient, batch.Message));
        }
        foreach (int i in new[] { 2, 3 })
            clients[i].Call(() => clients[i].Resolve<IMessageBroker>().Publish(this, new MissionPeerDisconnected("A", battleId)));
        Assert.False(host.IsRosterReady);
        Assert.False(host.CanReady);
        missions[receiver].DeploymentController.TeamSetupOver = true;
        Tick(3, field: true);
        if (partialRecipient == "B") Assert.False(host.IsRosterReady);
        Tick(2);
        Tick(3);
        Assert.True(host.IsRosterReady);
        clients[2].Call(host.OpenLayout);
        Tick(2);
        Assert.False(host.CanReady);
        Assert.Empty(clients[3].InternalMessages.GetMessages<NetworkArmyPlan>());

        if (outside)
        {
            // The opposing host receives A's party before team setup and fields one soldier itself.
            var enemy = clients[1];
            var network = enemy.Resolve<MockBattleNetwork>();
            var adopted = new[] { new PartyReserve(keys[0], 0, entries) };
            enemy.Call(() =>
            {
                var broker = enemy.Resolve<IMessageBroker>();
                broker.Publish(this, new NetworkArmyMemberAbsent(battleId, "A"));
                broker.Publish(this, new NetworkBattleTroopReserve(battleId, (int)BattleSideEnum.Attacker, adopted, 6, 2, 2, 1000));
                Assert.Empty(network.NetworkSentMessages.GetMessages<NetworkRequestArmyPlan>());
                suppliers[1].SetReserve(adopted, 6, 2, 1000);
            });
            Tick(1, field: true);
            Assert.Single(network.NetworkSentMessages.GetMessages<NetworkRequestArmyPlan>());
            Tick(3);
            Tick(2);
            clients[3].Call(follower.OpenLayout);
            clients[2].Call(() =>
            {
                Assert.True(host.CanClaim);
                Assert.False(host.CanReady);
                var plan = host.LocalPlan;
                Assert.Equal(3, plan.Layout.Formations.SelectMany(f => f.Agents).Distinct().Count());
                Assert.Equal(16, Assert.Single(plan.Layout.Reserves.Single(p => p.PartyId == keys[0]).Seeds));
            });
            enemy.Call(() =>
            {
                var observer = battles[1].Deployment.ArmyDeployment;
                Assert.Null(observer.LocalPlan);
                Assert.Null(observer.View);
                Assert.False(observer.CanEdit);
            });
            return;
        }

        // The host already sent its own roster. A's ledger pointer can lag the private preview or
        // precede a batch nobody received. Recovery must follow the agents that actually survived.
        var grant = new PartyReserve(keys[0], partialRecipient == null ? 1 : 0, entries);
        if (finalHost == "C")
        {
            // C sent its private snapshot while B was still the host. It now also holds B's troops.
            clients[3].Call(() =>
            {
                var broker = clients[3].Resolve<IMessageBroker>();
                broker.Publish(this, new MissionPeerDisconnected("B", battleId));
                broker.Publish(this, new NetworkBattleHostAssigned(battleId, "C", Array.Empty<string>(), 2));
                follower.OpenLayout();
                Assert.False(follower.CanReady);
            });
            clients[3].Call(() => clients[3].Resolve<IMessageBroker>().Publish(this,
                new NetworkBattleTroopReserve(battleId, (int)BattleSideEnum.Attacker,
                    new[] { Own(3), grant, new PartyReserve(keys[2], 0, entries) }, 6, 1, 3, 1000)));
            Tick(3);
            clients[3].Call(() =>
            {
                Assert.True(follower.CanReady);
                Assert.False(follower.CanEdit);
                var plan = follower.LocalPlan;
                Assert.Equal(2, plan.HostEpoch);
                Assert.Equal(3, plan.Layout.Formations.SelectMany(f => f.Agents).Distinct().Count());
                Assert.Equal(3, plan.Layout.Reserves.Length);
                Assert.All(plan.Layout.Reserves, party => Assert.Equal(16, Assert.Single(party.Seeds)));
            });
            return;
        }
        clients[2].Call(() => clients[2].Resolve<IMessageBroker>().Publish(this, new NetworkBattleTroopReserve(
            battleId, (int)BattleSideEnum.Attacker, new[] { Own(2), grant }, 6, 2, 2, 1000)));
        Tick(2);
        var initial = Assert.Single(clients[3].InternalMessages.GetMessages<NetworkArmyPlan>());
        Assert.Equal(ArmyPlanPhase.Initial, initial.Phase);
        Assert.False(host.CanReady);
        Assert.False(host.CanClaim);
        clients[2].Call(host.RequestReady);
        Assert.True(host.WaitingForArmies);

        // Return while C is still opening the agreed layout. A's first edit must survive the final ACK.
        if (partialRecipient == null)
        {
            clients[2].Call(() =>
            {
                clients[2].Resolve<IMessageBroker>().Publish(this, new NetworkMissionPeerEntered("A", battleId));
                host.CatchUp("A");
            });
            clients[3].Call(() => clients[3].Resolve<IMessageBroker>().Publish(this, new NetworkMissionPeerEntered("A", battleId)));
            Tick(0, field: true);
            clients[0].Call(() =>
            {
                var leader = battles[0].Deployment.ArmyDeployment;
                leader.OpenLayout();
                Assert.True(leader.CanEdit);
                leader.LayoutChanged(0);
                leader.Flush(0);
                Assert.Empty(clients[0].Resolve<MockBattleNetwork>().NetworkSentMessages.GetMessages<NetworkArmyDeployment>());
            });
        }
        clients[3].Call(follower.OpenLayout);
        clients[3].Call(() =>
        {
            Assert.True(follower.CanClaim);
            Assert.False(follower.CanEdit);
            Assert.False(follower.CanReady);
            var registry = clients[3].Resolve<INetworkAgentRegistry>();
            var remaining = new HashSet<(string Party, int Seed)>();
            foreach (var id in initial.Layout.Formations.SelectMany(f => f.Agents))
            {
                Assert.True(registry.TryGetAgentInfo(id, out var info));
                var origin = Assert.IsType<CoopAgentOrigin>(info.Agent.Origin);
                Assert.True(remaining.Add((origin.MapEventPartyId, origin.UniqueSeed)));
            }
            Assert.Equal(partialRecipient == null ? 2 : 3, remaining.Count);
            foreach (var party in initial.Layout.Reserves)
                foreach (var seed in party.Seeds)
                    Assert.True(remaining.Add((party.PartyId, seed)));
            Assert.True(remaining.SetEquals(army.MapEventPartyIds.SelectMany(key => entries.Select(e => (key, e.Seed)))));
            var hero = Assert.Single(registry.GetAgents("C"));
            clients[3].Resolve<MockBattleNetwork>().Send("B", new NetworkArmyClaimRequest(battleId, "A", 1,
                new ArmyClaim("C", hero.AgentId, 0, 0, captain: true)));
        });
        if (partialRecipient == null)
        {
            clients[0].Call(() =>
            {
                var leader = battles[0].Deployment.ArmyDeployment;
                Assert.True(leader.CanReady);
                leader.Flush(0);
            });
            clients[2].Call(() =>
            {
                Assert.Equal(2, host.LocalPlan.Layout.Revision);
                Assert.False(host.CanReady);
                host.RequestReady();
                Assert.Equal(ArmyPlanPhase.Editing, host.LocalPlan.Phase);
                Assert.Equal(3, host.LocalPlan.Layout.Formations.SelectMany(f => f.Agents).Distinct().Count());
                Assert.Equal(16, Assert.Single(host.LocalPlan.Layout.Reserves.Single(p => p.PartyId == keys[0]).Seeds));
            });
            clients[0].Call(battles[0].Deployment.ArmyDeployment.RequestReady);
            Assert.Equal(ArmyPlanPhase.Active, host.LocalPlan.Phase);
            foreach (int i in members) clients[i].PumpGameThread();
            return;
        }
        clients[2].Call(() =>
        {
            Assert.True(host.CanReady);
            Assert.False(host.CanEdit);
            Assert.Equal("C", Assert.Single(host.LocalPlan.Claims).ControllerId);
            host.RequestReady();
            host.RequestReady();
        });
        var active = Assert.Single(clients[3].InternalMessages.GetMessages<NetworkArmyPlan>(),
            plan => plan.Phase == ArmyPlanPhase.Active);
        Assert.Equal("C", Assert.Single(active.Claims).ControllerId);
        Assert.Equal(initial.Layout.Formations.SelectMany(f => f.Agents), active.Layout.Formations.SelectMany(f => f.Agents));
        foreach (int i in members) clients[i].PumpGameThread();
    }
}
