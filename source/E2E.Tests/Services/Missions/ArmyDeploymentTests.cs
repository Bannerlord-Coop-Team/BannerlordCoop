using Common.Messaging;
using E2E.Tests.Environment.Instance;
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
        var controllers = new CoopBattleController[clients.Length];
        var assignment = new BattleHostAssignment("B", new[] { "A", "C" }, 1);
        foreach (var index in peers.Values)
        {
            var client = clients[index];
            client.Call(() => controllers[index] = EnterArmyBattle(fixture, client, battleId, army,
                index == 2 ? null : assignment).Controller);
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
        clients[0].Call(controllers[0].ArmyDeployment.OpenLayout);
        clients[2].Call(controllers[2].ArmyDeployment.OpenLayout);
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
        clients[3].Call(controllers[3].ArmyDeployment.OpenLayout);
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
        var controllers = OpenArmyLayouts(fixture, battleId, army, new BattleHostAssignment(
            leaderHosted ? "A" : "B", new[] { leaderHosted ? "B" : "A", "C" }, 1));

        var leader = controllers[0].ArmyDeployment;
        var host = controllers[2].ArmyDeployment;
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
                var armyDeployment = controllers[index].ArmyDeployment;
                deployment.OnMissionReady();
                deployment.Tick(10000);
                Assert.False(armyDeployment.CanReady);
                Assert.False(deployment.IsCommitted);
                clients[index].Resolve<IMessageBroker>().Publish(this, new MissionPeerDisconnected("A", battleId));
                Assert.False(armyDeployment.CanEdit);
                Assert.Equal(!leaderHosted && index == 2, armyDeployment.CanReady);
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
        var controllers = OpenArmyLayouts(fixture, battleId, army, new BattleHostAssignment("B", new[] { "A", "C" }, 1));
        var leader = controllers[0].ArmyDeployment;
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

    private Dictionary<int, CoopBattleController> OpenArmyLayouts(MissionEngineFixture fixture,
        string battleId, BattleArmy army, BattleHostAssignment assignment)
    {
        var controllers = new Dictionary<int, CoopBattleController>();
        foreach (int index in new[] { 0, 2, 3 })
        {
            var client = Clients.ElementAt(index);
            client.Call(() => controllers[index] = EnterArmyBattle(fixture, client, battleId, army,
                assignment, openLayout: true).Controller);
        }
        return controllers;
    }
}

/// <summary>Fields identical recruits from three parties and splits them across two captains.</summary>
public class ArmyTransferTests : MissionTestEnvironment
{
    private readonly EnvironmentInstance[] clients;
    private readonly int[] members = { 0, 2, 3 };
    private readonly CoopBattleController[] battles;
    private readonly MockMission[] missions;
    private readonly Dictionary<Guid, (string Party, int Seed, int Slot)> expected = new();
    private string battleId = null!;
    private int hostIndex;
    private Guid heroId;

    public ArmyTransferTests(ITestOutputHelper output) : base(output, numClients: 5)
    {
        clients = Clients.ToArray();
        battles = new CoopBattleController[clients.Length];
        missions = new MockMission[clients.Length];
    }

    [Theory]
    [InlineData("A")]
    [InlineData("B")]
    public void LeaderSplitsIdenticalRecruitsAndReservesOnlyWithinTheArmy(string host)
    {
        using var fixture = new MissionEngineFixture();
        var reserves = SplitRecruits(fixture, host);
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
            Assert.Null(battles[i].ArmyDeployment.Army);
            Assert.Empty(missions[i].Agents);
            Assert.Empty(clients[i].InternalMessages.GetMessages<NetworkArmyDeployment>());
            Assert.Empty(clients[i].InternalMessages.GetMessages<NetworkArmyPlan>());
        }
    }

    [Theory]
    [InlineData("A")]
    [InlineData("B")]
    public void HealthChangesOnBothSidesOfATransferFollowTheSameFiveSoldiersOnce(string host)
    {
        using var fixture = new MissionEngineFixture();
        StartBattle(fixture, host);
        // The real health setter patch finds the active controller through Mission.Current.
        foreach (int i in members) missions[i].Shell.MissionBehaviors.Add(battles[i]);

        // Hold B's last damage on its own link until the host has accepted B's transfer.
        var sender = clients[2].Resolve<MockBattleNetwork>();
        sender.RouteMessages = false;
        clients[2].Call(() =>
        {
            var registry = clients[2].Resolve<INetworkAgentRegistry>();
            foreach (var agent in registry.GetAgents("B").Where(a => a.AgentId != heroId))
                agent.Agent.Health -= 58;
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
            var hit = Assert.Single(clients[3].Resolve<MockBattleNetwork>().NetworkSentMessages.GetMessages<NetworkArmyHealth>());
            Assert.Equal(first.AgentId, hit.AgentId);
            Assert.Equal(19f, hit.Damage);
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
        Move(3, new[] { 1 }, 0, 1);
        foreach (var i in members)
            clients[i].Call(() =>
            {
                var registry = clients[i].Resolve<INetworkAgentRegistry>();
                Assert.Equal(2, registry.GetAgents("B").Count(info => info.AgentId != heroId));
                Assert.Equal(10, registry.GetAgents("C").Count());
            });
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
                var command = battles[i].ArmyPlans.Command;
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
                    Assert.Equal(ArmyCommand.AuthorityRevision(2) + (commander == host ? 1 : 0), info.AuthorityRevision);
                }
            });
    }

    private void RefillEmptyFormation()
    {
        Move(2, new[] { 0 }, 1, 5);
        Move(3, new[] { 1 }, 0, 1);
        Move(2, new[] { 0 }, 2, 2);
        Move(3, new[] { 1 }, 2, 3);
        Move(0, new[] { 2 }, 3, 3);
        Move(0, new[] { 2, 3 }, 0, 3);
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
        var reserves = SplitRecruits(fixture, host);
        // Supply the native selector classes that the headless fixture has no Order of Battle VM to capture.
        var slots = expected.GroupBy(pair => pair.Value.Slot).Select(group =>
            new ArmyFormation(group.Key, group.Select(pair => pair.Key).ToArray(), DeploymentFormationClass.Infantry, 0)).ToArray();
        SendToHost(0, new NetworkArmyDeployment(battleId, "A", 3, slots));
        heroId = expected.Single(pair => pair.Value.Seed == 19).Key;
        SendToHost(2, new NetworkArmyClaimRequest(battleId, "A", 1, new ArmyClaim("B", heroId, 0, 0, true)));
        SendToHost(3, new NetworkArmyClaimRequest(battleId, "A", 1, new ArmyClaim("C", Guid.NewGuid(), 1, 0, true)));
        SendToHost(0, new NetworkArmyDeployment(battleId, "A", 4, slots, ready: true, reserves));
        foreach (var client in clients) client.PumpGameThread();
        Assert.All(members, i => Assert.True(battles[i].ArmyDeployment.IsActive));
    }

    private ArmyReserveSlots[] SplitRecruits(MissionEngineFixture fixture, string host)
    {
        hostIndex = host == "A" ? 0 : 2;
        (battleId, var partyIds, var heroIds) = SetupCoopBattleWithHeroes("A", "enemy", "B", "C", "ally");
        var partyKeys = AttackerPartyIds(partyIds[0], partyIds[2], partyIds[3]);
        var characterId = CreateRegisteredObject<CharacterObject>();
        var playerId = CreateRegisteredObject<CharacterObject>();
        var army = new BattleArmy("A", new[] { "A", "B", "C" }, partyKeys);
        var assignment = new BattleHostAssignment(host, army.Controllers.Where(id => id != host).ToArray(), 1);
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
                (missions[i], battles[i]) = EnterArmyBattle(fixture, client, battleId, army, assignment,
                    i == 1 ? BattleSideEnum.Defender : BattleSideEnum.Attacker);
                BattleSpawnGate.BeginBattle(battleId);
                foreach (string id in army.Controllers)
                    if (!battles[i].Session.IsOwn(id))
                        client.Resolve<IMessageBroker>().Publish(this, new NetworkMissionPeerEntered(id, battleId));
            });
        }

        for (int i = 0; i < members.Length; i++)
            FieldRecruits(members[i], partyKeys[i], characterId, playerId);

        foreach (int i in members)
            clients[i].Call(() =>
            {
                Assert.True(battles[i].ArmyDeployment.IsRosterReady);
                Assert.Equal(13, missions[i].Agents.Count);
                battles[i].ArmyDeployment.OpenLayout();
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

        return clients[3].InternalMessages.GetMessages<NetworkArmyPlan>().Last().Layout.Reserves;
    }

    private void FieldRecruits(int i, string partyId, string characterId, string playerId)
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
            supplier.SetReserve(new[] { new PartyReserve(partyId, 0, entries.ToArray(), isReceiverPlayerParty: true) },
                sideTotal: 19, playerOwnedParties: 3, authoritativeBattleSize: 1000);
            foreach (var origin in supplier.SupplyTroops(initialCount))
            {
                var agent = mission.SpawnAgent(new AgentBuildData(origin.Troop).TroopOrigin(origin)
                    .Team(mission.PlayerTeam.Shell).Controller(AgentControllerType.AI));
                agent.Formation = mission.PlayerTeam.GetFormation(FormationClass.Infantry).Shell;
                client.Resolve<IMessageBroker>().Publish(this, new AgentSpawnedInBattle(agent));
            }
            WithArmySupplier(battleId, supplier, () => battles[i].OnMissionTick(0f));
            Assert.Equal(2, supplier.NumTroopsNotSupplied);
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
