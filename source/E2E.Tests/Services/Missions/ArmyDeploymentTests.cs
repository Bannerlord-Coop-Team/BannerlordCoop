using Common.Messaging;
using E2E.Tests.Environment.Mock;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.MapEvents;
using HarmonyLib;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.TroopSupply;
using Missions;
using Missions.Battles;
using Missions.Messages;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.ViewModelCollection.OrderOfBattle;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>Exercises private rosters, deployment decisions and combat transfers over the mission mesh.</summary>
public class ArmyDeploymentTests : MissionTestEnvironment
{
    public ArmyDeploymentTests(ITestOutputHelper output) : base(output, numClients: 5) { }

    [Theory]
    [InlineData("B", "C")]
    [InlineData("C", "B")]
    public void HostOrdersClaimsAcrossFilterChangesAndRejectsMovesFromBeforeReset(string first, string last)
    {
        using var fixture = new MissionEngineFixture();
        var (battleId, _) = SetupCoopBattle("A", "enemy", "B", "C", "ally");
        var clients = Clients.ToArray();
        var peers = new Dictionary<string, int> { ["A"] = 0, ["B"] = 2, ["C"] = 3 };
        var army = new BattleArmy("A", peers.Keys.ToArray(), Array.Empty<string>());
        var ids = peers.Keys.ToDictionary(id => id, _ => Guid.NewGuid());
        var controllers = new List<CoopBattleController>();
        foreach (var index in peers.Values)
        {
            var client = clients[index];
            client.Call(() =>
            {
                CreateConnectedMission(fixture, client, battleId);
                controllers.Add(client.Resolve<CoopBattleController>());
                Assert.True(client.ObjectManager.TryGetObject<MapEvent>(battleId, out var battle));
                client.Resolve<IMessageBroker>().Publish(this, new PlayerEnteredBattle(battle, new[] { army }));
                if (index != 2)
                    client.Resolve<IBattleHostRegistry>().Set(battleId, new BattleHostAssignment("B", new[] { "A", "C" }, 1));
            });
        }

        void Send<T>(string sender, T message) where T : IMessage
        {
            var peer = clients[peers[sender]];
            peer.Call(() =>
            {
                if (sender == "B") peer.Resolve<IMessageBroker>().Publish(this, message);
                else peer.Resolve<MockBattleNetwork>().Send("B", message);
            });
        }

        var npc = Guid.NewGuid();
        void Layout(int revision, int generation, params FormationFilterType[] filters) =>
            Send("A", new NetworkArmyDeployment(battleId, "A", revision, new[]
            {
                new ArmyFormation(0, Array.Empty<Guid>(), DeploymentFormationClass.Infantry, generation, filters, npc),
                new ArmyFormation(1, Array.Empty<Guid>(), DeploymentFormationClass.Infantry, generation),
            }));

        void Claim(string who, int slot, int generation = 0) =>
            Send(who, new NetworkArmyClaimRequest(battleId, "A", 1, new ArmyClaim(who, ids[who], slot, generation, true)));

        NetworkArmyPlan Latest() => clients[0].InternalMessages.GetMessages<NetworkArmyPlan>().Last();

        Layout(1, 0);
        clients[2].Call(() => clients[2].Resolve<IMessageBroker>().Publish(this,
            new NetworkBattleHostAssigned(battleId, "B", new[] { "A", "C" }, 1)));
        Assert.Equal(1, Latest().Layout.Revision);
        Claim(first, 0);
        Layout(2, 0, FormationFilterType.HighTier);
        Assert.Equal(ids[first], Assert.Single(Latest().Claims).AgentId);
        Assert.Equal(FormationFilterType.HighTier, Assert.Single(Latest().Layout.Formations[0].Filters));
        Claim(last, 0);
        Assert.Equal(Guid.Empty, Latest().Layout.Formations[0].Captain);
        Claim(first, -1);
        Assert.Equal(ids[last], Assert.Single(Latest().Claims).AgentId);
        Claim(first, 1);
        Assert.Equal(2, Latest().Claims.Length);
        Layout(3, 1);
        Assert.Empty(Latest().Claims ?? Array.Empty<ArmyClaim>());
        Claim(last, 0, 1);
        int revision = Latest().Revision;
        Claim(first, 0);
        Assert.Equal(revision, Latest().Revision);
        Assert.Equal(ids[last], Assert.Single(Latest().Claims).AgentId);
        clients[0].Call(controllers[0].Deployment.ArmyDeployment.OpenLayout);
        clients[2].Call(controllers[1].Deployment.ArmyDeployment.OpenLayout);
        var ready = new NetworkArmyDeployment(battleId, "A", 4, new[]
        {
            new ArmyFormation(0, Array.Empty<Guid>(), DeploymentFormationClass.Infantry, 1,
                new[] { FormationFilterType.LowTier }),
        }, ready: true);
        Send("A", ready);
        Assert.Equal(ArmyPlanPhase.Frozen, Latest().Phase);
        Claim(first, 0, 1);
        Send("A", ready);
        Assert.Equal(ids[last], Assert.Single(Latest().Claims).AgentId);
        clients[3].Call(controllers[2].Deployment.ArmyDeployment.OpenLayout);
        var active = Assert.Single(clients[0].InternalMessages.GetMessages<NetworkArmyPlan>(),
            plan => plan.Phase == ArmyPlanPhase.Active);
        Assert.Equal(ids[last], Assert.Single(active.Claims).AgentId);
        Assert.Equal(FormationFilterType.LowTier, Assert.Single(active.Layout.Formations[0].Filters));
        foreach (var index in peers.Values) clients[index].PumpGameThread();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyConfirmedHostCanReplaceDepartedLeaderUntilLeaderReturns(bool leaderHosted)
    {
        using var fixture = new MissionEngineFixture();
        var (battleId, _) = SetupCoopBattle("A", "enemy", "B", "C", "ally");
        var clients = Clients.ToArray();
        var army = new BattleArmy("A", new[] { "A", "B", "C" }, Array.Empty<string>());
        var controllers = new Dictionary<int, CoopBattleController>();
        foreach (int index in new[] { 0, 2, 3 })
        {
            var client = clients[index];
            client.Call(() =>
            {
                CreateConnectedMission(fixture, client, battleId);
                controllers[index] = client.Resolve<CoopBattleController>();
                Assert.True(client.ObjectManager.TryGetObject<MapEvent>(battleId, out var battle));
                client.Resolve<IMessageBroker>().Publish(this, new PlayerEnteredBattle(battle, new[] { army }));
                client.Resolve<IBattleHostRegistry>().Set(battleId, new BattleHostAssignment(
                    leaderHosted ? "A" : "B", new[] { leaderHosted ? "B" : "A", "C" }, 1));
                controllers[index].Deployment.ArmyDeployment.OpenLayout();
            });
        }

        var leader = controllers[0].Deployment.ArmyDeployment;
        var host = controllers[2].Deployment.ArmyDeployment;
        clients[0].Call(() =>
        {
            leader.Flush(0);
            Assert.True(leader.CanReady);
        });
        var survivors = new[] { 3, 2 };
        foreach (int index in survivors)
            clients[index].Call(() =>
            {
                var deployment = controllers[index].Deployment;
                deployment.OnMissionReady();
                deployment.Tick(10000);
                Assert.False(deployment.ArmyDeployment.CanReady);
                Assert.False(deployment.IsCommitted);
                clients[index].Resolve<IMessageBroker>().Publish(this, new MissionPeerDisconnected("A", battleId));
                Assert.False(deployment.ArmyDeployment.CanEdit);
                Assert.Equal(!leaderHosted && index == 2, deployment.ArmyDeployment.CanReady);
            });

        if (leaderHosted)
            foreach (int index in survivors)
                clients[index].Call(() => clients[index].Resolve<IMessageBroker>().Publish(this,
                    new NetworkBattleHostAssigned(battleId, "B", new[] { "C" }, 2)));

        clients[2].Call(() =>
        {
            Assert.True(host.CanReady);
            var broker = clients[2].Resolve<IMessageBroker>();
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
        foreach (int index in controllers.Keys) clients[index].PumpGameThread();
        Assert.Single(clients[3].InternalMessages.GetMessages<NetworkArmyPlan>(),
            plan => plan.Phase == ArmyPlanPhase.Active);
    }

    [Fact]
    public void SuccessorRecoversTheOnlyFrozenCopyBeforeTheLastPeerLearnsItsNewHost()
    {
        using var fixture = new MissionEngineFixture();
        var (battleId, _) = SetupCoopBattle("A", "enemy", "B", "C", "ally");
        var clients = Clients.ToArray();
        var army = new BattleArmy("A", new[] { "A", "B", "C" }, Array.Empty<string>());
        var controllers = new Dictionary<int, CoopBattleController>();
        foreach (int index in new[] { 0, 2, 3 })
        {
            var client = clients[index];
            client.Call(() =>
            {
                CreateConnectedMission(fixture, client, battleId);
                controllers[index] = client.Resolve<CoopBattleController>();
                Assert.True(client.ObjectManager.TryGetObject<MapEvent>(battleId, out var battle));
                client.Resolve<IMessageBroker>().Publish(this, new PlayerEnteredBattle(battle, new[] { army }));
                client.Resolve<IBattleHostRegistry>().Set(battleId, new BattleHostAssignment("B", new[] { "A", "C" }, 1));
                controllers[index].Deployment.ArmyDeployment.OpenLayout();
            });
        }
        var leader = controllers[0].Deployment.ArmyDeployment;
        clients[0].Call(() => leader.Flush(0));
        var network = clients[2].Resolve<MockBattleNetwork>();
        network.RouteMessages = false;
        clients[0].Call(leader.RequestReady);
        var frozen = network.NetworkSentMessages.GetMessages<NetworkArmyPlan>().Last();
        Assert.Equal(ArmyPlanPhase.Frozen, frozen.Phase);
        clients[3].Call(() => clients[3].Resolve<IMessageBroker>().Publish(this, frozen));
        foreach (var i in new[] { 0, 3 })
            clients[i].Call(() => clients[i].Resolve<IMessageBroker>().Publish(this, new MissionPeerDisconnected("B", battleId)));

        var election = new NetworkBattleHostAssigned(battleId, "A", new[] { "C" }, 2);
        clients[0].Call(() =>
        {
            // C's peer link is not ready for the successor's first recovery request.
            var successor = clients[0].Resolve<MockBattleNetwork>();
            successor.RouteMessages = false;
            clients[0].Resolve<IMessageBroker>().Publish(this, election);
            Assert.True(leader.WaitingForArmies);
            Assert.False(leader.CanReady);
            successor.RouteMessages = true;
            leader.CatchUp("C");
            Assert.Equal(2, successor.NetworkSentMessages.GetMessages<NetworkRequestArmyPlan>().Count());
        });
        clients[3].Call(() => clients[3].Resolve<IMessageBroker>().Publish(this, election));
        foreach (int index in controllers.Keys) clients[index].PumpGameThread();
        var active = Assert.Single(clients[3].InternalMessages.GetMessages<NetworkArmyPlan>(),
            plan => plan.Phase == ArmyPlanPhase.Active);
        Assert.Equal(2, active.HostEpoch);
        Assert.Equal(frozen.Layout.Revision, active.Layout.Revision);
    }

    [Theory]
    [InlineData("A")]
    [InlineData("B")]
    public void LeaderSplitsIdenticalRecruitsPrivatelyThenHostTransfersSurvivorsAcrossCommands(string host)
    {
        int hostIndex = host == "A" ? 0 : 2;
        using var fixture = new MissionEngineFixture();
        var (battleId, partyIds, heroIds) = SetupCoopBattleWithHeroes("A", "enemy", "B", "C", "ally");
        var clients = Clients.ToArray();
        var members = new[] { 0, 2, 3 };
        var partyKeys = new string[clients.Length];
        var characterId = CreateRegisteredObject<CharacterObject>();
        var playerId = CreateRegisteredObject<CharacterObject>();
        var battles = new CoopBattleController[clients.Length];
        var missions = new MockMission[clients.Length];
        Server.Call(() =>
        {
            foreach (int i in members)
            {
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(partyIds[i], out var party));
                var entry = party.MapEvent.AttackerSide.Parties.Single(p => p.Party == party.Party);
                Assert.True(Server.ObjectManager.TryGetId(entry, out partyKeys[i]));
            }
        });
        var army = new BattleArmy("A", new[] { "A", "B", "C" }, members.Select(i => partyKeys[i]).ToArray());
        for (int i = 0; i < clients.Length; i++)
        {
            var client = clients[i];
            client.Call(() =>
            {
                Assert.True(client.ObjectManager.TryGetObject<CharacterObject>(playerId, out var character));
                Assert.True(client.ObjectManager.TryGetObject<Hero>(heroIds[2], out var hero));
                character.HeroObject = hero;
                Assert.True(client.ObjectManager.TryGetObject<MobileParty>(partyIds[2], out var party));
                party.Party.SetCustomName(new TaleWorlds.Localization.TextObject("B"));
                var mission = missions[i] = CreateConnectedMission(fixture, client, battleId);
                mission.PlayerTeam = i == 1 ? mission.DefenderTeam : mission.AttackerTeam;
                battles[i] = client.Resolve<CoopBattleController>();
                Assert.True(client.ObjectManager.TryGetObject<MapEvent>(battleId, out var battle));
                client.Resolve<IMessageBroker>().Publish(this, new PlayerEnteredBattle(battle, new[] { army }));
                client.Resolve<IBattleHostRegistry>().Set(battleId, new BattleHostAssignment(host, army.Controllers.Where(id => id != host).ToArray(), 1));
                BattleSpawnGate.BeginBattle(battleId);
                foreach (string id in army.Controllers)
                    if (!battles[i].Session.IsOwn(id))
                        client.Resolve<IMessageBroker>().Publish(this, new NetworkMissionPeerEntered(id, battleId));
            });
        }

        foreach (int i in members)
        {
            var client = clients[i];
            client.Call(() =>
            {
                var mission = missions[i];
                var supplier = new CoopTroopSupplier(battleId, BattleSideEnum.Attacker, client.ObjectManager, new BattleAgentBudget());
                var entries = Enumerable.Range(15, 4).Select(seed => new TroopReserveEntry(seed, characterId, 0)).ToList();
                if (i == 2) entries.Add(new TroopReserveEntry(19, playerId, 0));
                int initialCount = entries.Count;
                entries.Add(new TroopReserveEntry(20, characterId, 0));
                entries.Add(new TroopReserveEntry(21, characterId, 0));
                supplier.SetReserve(new[] { new PartyReserve(partyKeys[i], 0, entries.ToArray(), isReceiverPlayerParty: true) },
                    sideTotal: 19, playerOwnedParties: 3, authoritativeBattleSize: 1000);
                foreach (var origin in supplier.SupplyTroops(initialCount))
                {
                    var agent = mission.SpawnAgent(new AgentBuildData(origin.Troop).TroopOrigin(origin)
                        .Team(mission.PlayerTeam.Shell).Controller(AgentControllerType.AI));
                    agent.Formation = mission.PlayerTeam.GetFormation(FormationClass.Infantry).Shell;
                    client.Resolve<IMessageBroker>().Publish(this, new AgentSpawnedInBattle(agent));
                }
                // The fixture's campaign startup queued automatic reserves before we built its explicit roster.
                CoopTroopSupplierRegistry.ClearBattle(battleId);
                CoopTroopSupplierRegistry.Register(supplier);
                try
                {
                    battles[i].OnMissionTick(0f);
                }
                finally
                {
                    CoopTroopSupplierRegistry.ClearBattle(battleId);
                }
                Assert.Equal(2, supplier.NumTroopsNotSupplied);
            });
        }

        var expected = new Dictionary<Guid, (string Party, int Seed, int Slot)>();
        foreach (int i in members)
            clients[i].Call(() =>
            {
                Assert.True(battles[i].Deployment.ArmyDeployment.IsRosterReady);
                Assert.Equal(13, missions[i].Agents.Count);
                battles[i].Deployment.ArmyDeployment.OpenLayout();
            });

        clients[0].Call(() =>
        {
            battles[0].OnMissionTick(0f);
            Assert.Equal(1, Assert.Single(clients[3].InternalMessages.GetMessages<NetworkArmyPlan>()).Layout.Revision);
            var registry = clients[0].Resolve<INetworkAgentRegistry>();
            foreach (var agent in missions[0].Agents)
            {
                Assert.True(registry.TryGetAgentInfo(agent, out var info));
                var origin = Assert.IsType<CoopAgentOrigin>(agent.Origin);
                int slot = origin.UniqueSeed < 17 ? 0 : 1;
                expected.Add(info.AgentId, (origin.MapEventPartyId, origin.UniqueSeed, slot));
                agent.Formation = missions[0].PlayerTeam.GetFormation((FormationClass)slot).Shell;
                clients[0].Resolve<IMessageBroker>().Publish(this, new BattleAgentFormationChanged(agent));
            }
            battles[0].OnMissionTick(0f);
        });

        var reserves = clients[3].InternalMessages.GetMessages<NetworkArmyPlan>().Last().Layout.Reserves;
        Assert.Equal(3, reserves.Length);
        foreach (var party in reserves)
        {
            Assert.Equal(new[] { 20, 21 }, party.Seeds);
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
        foreach (int i in new[] { 1, 4 })
        {
            Assert.Null(battles[i].Deployment.ArmyDeployment.Army);
            Assert.Empty(missions[i].Agents);
            Assert.Empty(clients[i].InternalMessages.GetMessages<NetworkArmyDeployment>());
            Assert.Empty(clients[i].InternalMessages.GetMessages<NetworkArmyPlan>());
        }

        // Supply the native selector classes that the headless fixture has no Order of Battle VM to capture.
        var slots = expected.GroupBy(pair => pair.Value.Slot).Select(group =>
            new ArmyFormation(group.Key, group.Select(pair => pair.Key).ToArray(), DeploymentFormationClass.Infantry, 0)).ToArray();
        void SendToHost(int index, IMessage message) => clients[index].Call(() =>
        {
            if (index == hostIndex) clients[index].Resolve<IMessageBroker>().Publish(this, message);
            else clients[index].Resolve<MockBattleNetwork>().Send(host, message);
        });
        SendToHost(0, new NetworkArmyDeployment(battleId, "A", 3, slots));
        var heroId = expected.Single(pair => pair.Value.Seed == 19).Key;
        SendToHost(2, new NetworkArmyClaimRequest(battleId, "A", 1, new ArmyClaim("B", heroId, 0, 0, true)));
        SendToHost(3, new NetworkArmyClaimRequest(battleId, "A", 1, new ArmyClaim("C", Guid.NewGuid(), 1, 0, true)));
        SendToHost(0, new NetworkArmyDeployment(battleId, "A", 4, slots, ready: true, reserves));
        foreach (var client in clients) client.PumpGameThread();

        // Hold B's last damage on its own link until after A has accepted B's transfer.
        var sender = clients[2].Resolve<MockBattleNetwork>();
        sender.RouteMessages = false;
        clients[2].Call(() =>
        {
            var source = battles[2].Deployment.ArmyDeployment;
            var registry = clients[2].Resolve<INetworkAgentRegistry>();
            foreach (var agent in registry.GetAgents("B").Where(a => a.AgentId != heroId))
            {
                agent.Agent.Health -= 58;
                source.SendHealth(agent.Agent, 58);
            }
        });
        var damage = sender.NetworkSentMessages.GetMessages<NetworkArmyHealth>().ToArray();
        Assert.Equal(6, damage.Length);
        sender.RouteMessages = true;
        var hostNetwork = clients[hostIndex].Resolve<MockBattleNetwork>();
        hostNetwork.RouteMessages = false;
        var request = new NetworkArmyTransfer(battleId, 1, "B", new[] { 0 }, 1, 5);
        SendToHost(2, request);
        SendToHost(2, request);
        var decision = Assert.Single(hostNetwork.NetworkSentMessages.GetMessages<NetworkArmyPlan>(),
            plan => plan.Transfers?.Length > 0);
        var moved = decision.Transfers;
        Assert.Equal(5, moved.Length);
        hostNetwork.RouteMessages = true;
        clients[hostIndex].Call(() => hostNetwork.Send("C", decision));
        // C's first hit reaches the other survivor before the decision. The late B hit must not heal it.
        clients[3].Call(() =>
        {
            Assert.True(clients[3].Resolve<INetworkAgentRegistry>().TryGetAgentInfo(moved[0].AgentId, out var first));
            first.Agent.Health -= 19;
            battles[3].Deployment.ArmyDeployment.SendHealth(first.Agent, 19);
        });
        clients[hostIndex].Call(() => hostNetwork.Send(host == "A" ? "B" : "A", decision));
        clients[2].Call(() =>
        {
            foreach (var hit in damage) sender.SendAll(hit);
        });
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
                    if (transferred.Contains(pair.Key))
                        Assert.Equal(pair.Key == moved[0].AgentId ? 23f : 42f, info.Agent.Health);
                }
            });
        clients[3].Call(() => battles[3].Deployment.ArmyDeployment.RequestTransfer(new[] { 1 }, 0, 1));
        foreach (var i in members)
            clients[i].Call(() =>
            {
                var registry = clients[i].Resolve<INetworkAgentRegistry>();
                Assert.Equal(2, registry.GetAgents("B").Count(info => info.AgentId != heroId));
                Assert.Equal(10, registry.GetAgents("C").Count());
            });

        void Move(int index, int[] sources, int destination, int count) =>
            clients[index].Call(() => battles[index].Deployment.ArmyDeployment.RequestTransfer(sources, destination, count));

        Move(2, new[] { 0 }, 2, 2);
        Move(3, new[] { 1 }, 2, 3);
        Move(0, new[] { 2 }, 3, 3);
        Move(0, new[] { 2, 3 }, 0, 3);
        foreach (var i in members)
            clients[i].Call(() =>
            {
                var registry = clients[i].Resolve<INetworkAgentRegistry>();
                var command = battles[i].Deployment.ArmyDeployment.Command;
                Assert.Equal("B", command.Commander(0));
                Assert.Equal(3, registry.GetAgents("B").Count(info => info.AgentId != heroId));
                Assert.Equal(7, registry.GetAgents("C").Count());
                Assert.Equal(new[] { 2, 3 }, registry.GetAgents("A")
                    .Select(info => (int)info.Agent.Formation.FormationIndex).OrderBy(slot => slot));
            });

        // Only the recipient learns the last transfer before the host drops.
        hostNetwork.RouteMessages = false;
        Move(2, new[] { 0 }, 1, 2);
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
                    string commander = move.Slot == 1 ? "C" : move.Slot == 0 ? "B" : "A";
                    Assert.Equal(commander == host ? successor : commander, info.CurrentAuthority);
                    Assert.Equal(move.Slot, (int)info.Agent.Formation.FormationIndex);
                    Assert.Equal((2L << 32) + (commander == host ? 1 : 0), info.AuthorityRevision);
                }
            });
    }
}

/// <summary>Verifies the deployed controls bind to the installed game methods.</summary>
public class ArmyDeploymentPatchTests
{
    [Fact]
    public void ArmyControlsPatchTheInstalledOrderOfBattleMethods()
    {
        var category = Assert.Single(MissionModule.CreatePatchCategoryRegistrations(),
            registration => registration.Category == MissionModule.ArmyPatchCategory);
        var harmony = new Harmony($"{nameof(ArmyDeploymentPatchTests)}.{Guid.NewGuid()}");
        try
        {
            category.Apply(harmony);
            var target = AccessTools.Method(typeof(OrderOfBattleVM), nameof(OrderOfBattleVM.ExecuteAutoDeploy));
            Assert.Single(Harmony.GetPatchInfo(target).Prefixes, patch => patch.owner == harmony.Id);
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }
}
