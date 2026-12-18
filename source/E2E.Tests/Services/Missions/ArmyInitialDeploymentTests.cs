using Common.Messaging;
using E2E.Tests.Environment.Instance;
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
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using TaleWorlds.Library;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>Exercises private roster recovery when the leader disconnects during team setup.</summary>
public class ArmyInitialDeploymentTests : MissionTestEnvironment
{
    private const int A = 0;
    private const int Enemy = 1;
    private const int B = 2;
    private const int C = 3;

    private readonly EnvironmentInstance[] clients;
    private readonly int[] members = { A, B, C };
    private readonly MockMission[] missions;
    private readonly CoopBattleController[] battles;
    private readonly CoopTroopSupplier[] suppliers;
    private readonly PartyReserve[] grants;
    private string battleId = null!;
    private TroopReserveEntry[] entries = null!;
    private IArmyDeploymentControls MemberB => battles[B].ArmyDeployment;
    private IArmyDeploymentControls MemberC => battles[C].ArmyDeployment;

    public ArmyInitialDeploymentTests(ITestOutputHelper output) : base(output, numClients: 4)
    {
        clients = Clients.ToArray();
        missions = new MockMission[clients.Length];
        battles = new CoopBattleController[clients.Length];
        suppliers = new CoopTroopSupplier[clients.Length];
        grants = new PartyReserve[clients.Length];
    }

    [Fact]
    public void NewHostRecoversFilteredLayoutFromOneSurvivorBeforeConsideringLateReserveGrant()
    {
        using var fixture = new MissionEngineFixture();
        var (battleId, _) = SetupCoopBattle("A", "enemy", "B", "C");
        var army = new BattleArmy("A", new[] { "A", "C", "B" }, new[] { "leaderParty" });
        var survivors = new[] { B, C };
        var deployments = new IArmyDeploymentControls[clients.Length];
        foreach (int i in survivors)
        {
            var client = clients[i];
            client.Call(() => deployments[i] = EnterArmyBattle(fixture, client, battleId, new[] { army },
                new BattleHostAssignment("A", new[] { "B", "C" }, 1), openLayout: true).Controller.ArmyDeployment);
        }

        var layout = new NetworkArmyLayout(battleId, "A", 5, new[]
        {
            new ArmyFormation(0, Array.Empty<Guid>(), DeploymentFormationClass.Infantry, 0,
                new[] { FormationFilterType.HighTier }),
        });
        clients[C].Call(() => clients[C].Resolve<IMessageBroker>().Publish(this,
            new NetworkArmyPlan(layout, 1, 7, Array.Empty<ArmyClaim>())));
        foreach (int i in survivors)
            clients[i].Call(() => clients[i].Resolve<IMessageBroker>().Publish(this, new MissionPeerDisconnected("A", battleId)));
        foreach (int i in survivors)
            clients[i].Call(() => clients[i].Resolve<IMessageBroker>().Publish(this,
                new NetworkBattleHostAssigned(battleId, "B", new[] { "C" }, 2)));
        clients[B].Call(() =>
        {
            clients[B].Resolve<IMessageBroker>().Publish(this, new NetworkBattleTroopReserve(battleId, 1,
                new[] { new PartyReserve(army.MapEventPartyIds[0], 0, Array.Empty<TroopReserveEntry>()) },
                sideTotalTroops: 0, playerOwnedPartyCount: 0, allocationRevision: 2, battleSize: 1000));
            Assert.True(deployments[B].CanReady);
            Assert.Equal(5, deployments[B].LocalPlan.Layout.Revision);
            Assert.Equal(FormationFilterType.HighTier, Assert.Single(deployments[B].LocalPlan.Layout.Formations[0].Filters));
            Assert.Empty(clients[B].Resolve<MockBattleNetwork>().NetworkSentMessages.GetMessages<NetworkRequestInitialArmyLayout>());
        });
    }

    [Theory]
    [InlineData("B")]
    [InlineData("C")]
    public void HostWaitsForLateSurvivorAndReconcilesTheOnlyAdoptedPreview(string recipient)
    {
        using var fixture = new MissionEngineFixture();
        DisconnectLeaderDuringSetup(fixture, recipient);
        Assert.False(MemberB.IsRosterReady);
        Assert.False(MemberB.CanReady);

        Tick(C, field: true);
        if (recipient == "B") Assert.False(MemberB.IsRosterReady);
        OpenMemberBLayout();
        Assert.True(MemberB.IsRosterReady);
        Assert.False(MemberB.CanReady);
        Assert.Empty(clients[C].InternalMessages.GetMessages<NetworkArmyPlan>());

        var initial = RegrantLeaderParty(suppliedCount: 0);
        Assert.Equal(ArmyPlanPhase.Initial, initial.Phase);
        Assert.False(MemberB.CanReady);
        Assert.False(MemberB.CanClaim);
        clients[B].Call(MemberB.RequestReady);
        Assert.True(MemberB.WaitingForArmies);

        clients[C].Call(MemberC.OpenLayout);
        Assert.True(MemberC.CanClaim);
        Assert.False(MemberC.CanEdit);
        Assert.False(MemberC.CanReady);
        AssertInitialCoverage(initial, fieldedCount: 3);
        ClaimAsMemberC();
        clients[B].Call(() =>
        {
            Assert.True(MemberB.CanReady);
            Assert.False(MemberB.CanEdit);
            Assert.Equal("C", Assert.Single(MemberB.LocalPlan.Claims).ControllerId);
            MemberB.RequestReady();
            MemberB.RequestReady();
        });
        var active = Assert.Single(clients[C].InternalMessages.GetMessages<NetworkArmyPlan>(),
            plan => plan.Phase == ArmyPlanPhase.Active);
        Assert.Equal("C", Assert.Single(active.Claims).ControllerId);
        Assert.Equal(initial.Layout.Formations.SelectMany(f => f.Agents), active.Layout.Formations.SelectMany(f => f.Agents));
        foreach (int i in members) clients[i].PumpGameThread();
    }

    [Fact]
    public void LeaderReturningBeforeFinalAcknowledgmentKeepsTheFirstEditAndRevokesHostReady()
    {
        using var fixture = new MissionEngineFixture();
        DisconnectLeaderDuringSetup(fixture);
        Tick(C, field: true);
        OpenMemberBLayout();
        var initial = RegrantLeaderParty(suppliedCount: 1);

        clients[B].Call(() =>
        {
            clients[B].Resolve<IMessageBroker>().Publish(this, new NetworkMissionPeerEntered("A", battleId));
            MemberB.CatchUp("A");
        });
        clients[C].Call(() => clients[C].Resolve<IMessageBroker>().Publish(this, new NetworkMissionPeerEntered("A", battleId)));
        Tick(A, field: true);
        clients[A].Call(() =>
        {
            var leader = battles[A].ArmyDeployment;
            leader.OpenLayout();
            Assert.True(leader.CanEdit);
            leader.SlotRebuilt(0);
            leader.Flush(0);
            Assert.Empty(clients[A].Resolve<MockBattleNetwork>().NetworkSentMessages.GetMessages<NetworkArmyLayout>());
        });

        clients[C].Call(MemberC.OpenLayout);
        AssertInitialCoverage(initial, fieldedCount: 2);
        ClaimAsMemberC();
        clients[A].Call(() =>
        {
            var leader = battles[A].ArmyDeployment;
            Assert.True(leader.CanReady);
            leader.Flush(0);
        });
        clients[B].Call(() =>
        {
            Assert.Equal(2, MemberB.LocalPlan.Layout.Revision);
            Assert.False(MemberB.CanReady);
            MemberB.RequestReady();
            Assert.Equal(ArmyPlanPhase.Editing, MemberB.LocalPlan.Phase);
            Assert.Equal(3, MemberB.LocalPlan.Layout.Formations.SelectMany(f => f.Agents).Distinct().Count());
            Assert.Equal(16, Assert.Single(MemberB.LocalPlan.Layout.Reserves.Single(p => p.PartyId == grants[A].PartyId).Seeds));
        });
        clients[A].Call(battles[A].ArmyDeployment.RequestReady);
        Assert.Equal(ArmyPlanPhase.Active, MemberB.LocalPlan.Phase);
        foreach (int i in members) clients[i].PumpGameThread();
    }

    [Fact]
    public void SuccessorReconcilesBothAbsentPartiesBeforeEnablingReady()
    {
        using var fixture = new MissionEngineFixture();
        DisconnectLeaderDuringSetup(fixture, "B");
        Tick(C, field: true);
        OpenMemberBLayout();
        var grant = new PartyReserve(grants[A].PartyId, 0, entries);
        // C sent its private snapshot while B was still the host. It now also holds B's troops.
        clients[C].Call(() =>
        {
            var broker = clients[C].Resolve<IMessageBroker>();
            broker.Publish(this, new MissionPeerDisconnected("B", battleId));
            broker.Publish(this, new NetworkBattleHostAssigned(battleId, "C", Array.Empty<string>(), 2));
            MemberC.OpenLayout();
            Assert.False(MemberC.CanReady);
        });
        clients[C].Call(() => clients[C].Resolve<IMessageBroker>().Publish(this,
            new NetworkBattleTroopReserve(battleId, (int)BattleSideEnum.Attacker,
                new[] { grants[C], grant, new PartyReserve(grants[B].PartyId, 0, entries) },
                sideTotalTroops: 6, playerOwnedPartyCount: 1, allocationRevision: 3, battleSize: 1000)));
        Tick(C);
        clients[C].Call(() =>
        {
            Assert.True(MemberC.CanReady);
            Assert.False(MemberC.CanEdit);
            var plan = MemberC.LocalPlan;
            Assert.Equal(2, plan.HostEpoch);
            Assert.Equal(3, plan.Layout.Formations.SelectMany(f => f.Agents).Distinct().Count());
            Assert.Equal(3, plan.Layout.Reserves.Length);
            Assert.All(plan.Layout.Reserves, party => Assert.Equal(16, Assert.Single(party.Seeds)));
        });
    }

    [Fact]
    public void OpposingHostSharesOnlyItsRegrantedSupplyAfterFieldingTheFirstSoldier()
    {
        using var fixture = new MissionEngineFixture();
        using var inquiries = new InquiryCapture();
        DisconnectLeaderDuringSetup(fixture, outsideHost: true);
        Tick(C, field: true);
        OpenMemberBLayout();
        // The opposing host receives A's party before team setup and fields one soldier itself.
        var enemy = clients[Enemy];
        var network = enemy.Resolve<MockBattleNetwork>();
        var adopted = new[] { new PartyReserve(grants[A].PartyId, 0, entries) };
        enemy.Call(() =>
        {
            var broker = enemy.Resolve<IMessageBroker>();
            broker.Publish(this, new NetworkArmyMemberAbsent(battleId, "A"));
            broker.Publish(this, new NetworkBattleTroopReserve(battleId, (int)BattleSideEnum.Attacker, adopted,
                sideTotalTroops: 6, playerOwnedPartyCount: 2, allocationRevision: 2, battleSize: 1000));
            Assert.Empty(network.NetworkSentMessages.GetMessages<NetworkRequestInitialArmyLayout>());
            suppliers[Enemy].SetReserve(adopted, sideTotal: 6, playerOwnedParties: 2, authoritativeBattleSize: 1000);
        });
        Tick(Enemy, field: true);
        Assert.Single(network.NetworkSentMessages.GetMessages<NetworkRequestInitialArmyLayout>());
        Tick(C);
        Tick(B);
        Assert.Equal(ArmyPlanPhase.Initial, MemberB.LocalPlan.Phase);
        Assert.Empty(inquiries.Shown);
        clients[C].Call(MemberC.OpenLayout);
        clients[B].Call(() =>
        {
            Assert.True(MemberB.CanClaim);
            Assert.False(MemberB.CanReady);
            var plan = MemberB.LocalPlan;
            Assert.Equal(3, plan.Layout.Formations.SelectMany(f => f.Agents).Distinct().Count());
            Assert.Equal(16, Assert.Single(plan.Layout.Reserves.Single(p => p.PartyId == grants[A].PartyId).Seeds));
        });
        var agreed = MemberB.LocalPlan.Layout;
        enemy.Call(() =>
        {
            var observer = battles[Enemy].ArmyDeployment;
            Assert.Null(observer.LocalPlan);
            Assert.False(observer.HasView);
            Assert.False(observer.CanEdit);
            Assert.Single(inquiries.Shown).AffirmativeAction();
        });

        foreach (int i in new[] { B, C })
        {
            clients[i].PumpGameThread();
            var active = Assert.Single(clients[i].InternalMessages.GetMessages<NetworkArmyPlan>(),
                plan => plan.Phase == ArmyPlanPhase.Active);
            Assert.Equal(agreed.Revision, active.Layout.Revision);
            Assert.Equal(agreed.Formations.SelectMany(slot => slot.Agents),
                active.Layout.Formations.SelectMany(slot => slot.Agents));
        }
    }

    private NetworkArmyPlan RegrantLeaderParty(int suppliedCount)
    {
        // The campaign ledger can lag a private preview or count an agent no survivor received.
        var grant = new PartyReserve(grants[A].PartyId, suppliedCount, entries);
        clients[B].Call(() => clients[B].Resolve<IMessageBroker>().Publish(this, new NetworkBattleTroopReserve(
            battleId, (int)BattleSideEnum.Attacker, new[] { grants[B], grant },
            sideTotalTroops: 6, playerOwnedPartyCount: 2, allocationRevision: 2, battleSize: 1000)));
        Tick(B);
        return Assert.Single(clients[C].InternalMessages.GetMessages<NetworkArmyPlan>());
    }

    private void AssertInitialCoverage(NetworkArmyPlan initial, int fieldedCount)
    {
        clients[C].Call(() =>
        {
            var registry = clients[C].Resolve<INetworkAgentRegistry>();
            var remaining = new HashSet<(string Party, int Seed)>();
            foreach (var id in initial.Layout.Formations.SelectMany(f => f.Agents))
            {
                Assert.True(registry.TryGetAgentInfo(id, out var info));
                var origin = Assert.IsType<CoopAgentOrigin>(info.Agent.Origin);
                Assert.True(remaining.Add((origin.MapEventPartyId, origin.UniqueSeed)));
            }
            Assert.Equal(fieldedCount, remaining.Count);
            foreach (var party in initial.Layout.Reserves)
                foreach (var seed in party.Seeds)
                    Assert.True(remaining.Add((party.PartyId, seed)));
            Assert.True(remaining.SetEquals(members.SelectMany(i => entries.Select(e => (grants[i].PartyId, e.Seed)))));
        });
    }

    private void ClaimAsMemberC()
    {
        clients[C].Call(() =>
        {
            var hero = Assert.Single(clients[C].Resolve<INetworkAgentRegistry>().GetAgents("C"));
            clients[C].Resolve<MockBattleNetwork>().Send("B", new NetworkArmyClaimRequest(battleId, "A", 1,
                new ArmyClaim("C", hero.AgentId, 0, 0, captain: true)));
        });
    }

    private void DisconnectLeaderDuringSetup(MissionEngineFixture fixture,
        string? partialRecipient = null, bool outsideHost = false)
    {
        (battleId, var parties, var heroes) = SetupCoopBattleWithHeroes("A", "enemy", "B", "C");
        var characterId = CreateRegisteredObject<CharacterObject>();
        var playerId = CreateRegisteredObject<CharacterObject>();
        var keys = AttackerPartyIds(parties[A], parties[B], parties[C]);
        var army = new BattleArmy("A", new[] { "A", "B", "C" }, keys);
        var assignment = outsideHost
            ? new BattleHostAssignment("enemy", army.Controllers, 1)
            : new BattleHostAssignment("B", new[] { "A", "C" }, 1);
        entries = new[] { new TroopReserveEntry(15, characterId, 0), new TroopReserveEntry(16, characterId, 0) };
        grants[A] = new PartyReserve(keys[0], 0, entries, isReceiverPlayerParty: true);
        grants[B] = new PartyReserve(keys[1], 0, entries, isReceiverPlayerParty: true);
        grants[C] = new PartyReserve(keys[2], 0,
            new[] { new TroopReserveEntry(15, playerId, 0), entries[1] }, isReceiverPlayerParty: true);
        foreach (int i in outsideHost ? members.Append(Enemy) : members)
        {
            var client = clients[i];
            client.Call(() =>
            {
                Assert.True(client.ObjectManager.TryGetObject<CharacterObject>(playerId, out var character));
                Assert.True(client.ObjectManager.TryGetObject<Hero>(heroes[C], out var hero));
                character.HeroObject = hero;
                Assert.True(client.ObjectManager.TryGetObject<MobileParty>(parties[C], out var party));
                party.Party.SetCustomName(new TaleWorlds.Localization.TextObject("C"));
                (missions[i], battles[i]) = EnterArmyBattle(fixture, client, battleId, new[] { army }, assignment,
                    i == Enemy ? BattleSideEnum.Defender : BattleSideEnum.Attacker);
                BattleSpawnGate.BeginBattle(battleId);
                var supplier = suppliers[i] = new CoopTroopSupplier(battleId, BattleSideEnum.Attacker,
                    client.ObjectManager, new BattleAgentBudget());
                if (i != Enemy)
                    supplier.SetReserve(new[] { grants[i] }, sideTotal: 6, playerOwnedParties: 3, authoritativeBattleSize: 1000);
            });
        }

        var receiver = partialRecipient == "B" ? B : C;
        missions[B].DeploymentInProgress = true;
        missions[B].DeploymentController.TeamSetupOver = true;
        Tick(B, field: true);
        if (partialRecipient != null)
        {
            missions[receiver].DeploymentInProgress = true;
            missions[receiver].DeploymentController.TeamSetupOver = false;
            var network = clients[A].Resolve<MockBattleNetwork>();
            network.RouteMessages = false;
            Tick(A, field: true);
            network.RouteMessages = true;
            // Only one link gets the spawn batch, with no roster marker, and team setup defers it.
            var batch = Assert.Single(network.DirectMessageSends,
                s => s.ControllerId == partialRecipient && s.Message is NetworkSpawnBattleAgents);
            clients[A].Call(() => network.Send(partialRecipient, batch.Message));
        }
        foreach (int i in new[] { B, C })
            clients[i].Call(() => clients[i].Resolve<IMessageBroker>().Publish(this, new MissionPeerDisconnected("A", battleId)));
        missions[receiver].DeploymentController.TeamSetupOver = true;
    }

    private void OpenMemberBLayout()
    {
        Tick(B);
        Tick(C);
        clients[B].Call(MemberB.OpenLayout);
        Tick(B);
    }

    private void Tick(int i, bool field = false)
    {
        var client = clients[i];
        client.Call(() => WithArmySupplier(battleId, suppliers[i], () =>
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
        }));
    }
}

/// <summary>Exercises the outside host's Ready prompt when no army member shared a layout.</summary>
public class ArmyFallbackReadyTests : MissionTestEnvironment
{
    private readonly EnvironmentInstance host;
    private readonly EnvironmentInstance leader;
    private readonly BattleHostAssignment roles = new("enemy", new[] { "A", "B" }, 1);
    private string battleId = null!;
    private string[] parties = null!;
    private string[] heroes = null!;
    private BattleArmy army = null!;
    private CoopBattleController battle = null!;
    private MockMission mission = null!;

    public ArmyFallbackReadyTests(ITestOutputHelper output) : base(output, numClients: 3)
    {
        leader = Clients.First();
        host = Clients.ElementAt(1);
    }

    [Fact]
    public void OutsideHostWaitsForTeamSetupEvenAfterBothDisconnectsAreConfirmed()
    {
        using var fixture = new MissionEngineFixture();
        EnterOutsideHost(fixture);
        using var inquiries = new InquiryCapture();
        host.Call(() =>
        {
            mission.DeploymentInProgress = true;
            mission.DeploymentController.TeamSetupOver = false;
            var broker = host.Resolve<IMessageBroker>();
            broker.Publish(this, new NetworkArmyMemberAbsent(battleId, "A"));
            broker.Publish(this, new MissionPeerDisconnected("B", battleId));
            battle.OnMissionTick(0f);
            Assert.Empty(inquiries.Shown);
            Assert.True(battle.ArmyDeployment.WaitingForArmies);

            mission.DeploymentController.TeamSetupOver = true;
            battle.OnMissionTick(0f);
            Assert.Single(inquiries.Shown);
            Assert.False(battle.Deployment.IsActivated);
        });
    }

    [Fact]
    public void WithdrawalOfLastMemberDoesNotCountAsAConfirmedDisconnect()
    {
        using var fixture = new MissionEngineFixture();
        EnterOutsideHost(fixture);
        using var inquiries = new InquiryCapture();
        host.Call(() =>
        {
            battle.OnMissionTick(0f);
            var broker = host.Resolve<IMessageBroker>();
            broker.Publish(this, new NetworkArmyMemberAbsent(battleId, "A"));
            broker.Publish(this, new MissionPeerLeft("B", battleId));
            battle.OnMissionTick(0f);
            Assert.Empty(inquiries.Shown);
            Assert.False(battle.Deployment.IsActivated);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReturningLeaderRevokesStaleHostReadyAndRestoresLostSupplyBeforeCommit(bool grantFirst)
    {
        using var fixture = new MissionEngineFixture();
        EnterOutsideHost(fixture);
        var characterId = CreateRegisteredObject<CharacterObject>();
        var ready = DisconnectArmy();
        host.Call(() =>
        {
            var supplier = new CoopTroopSupplier(battleId, BattleSideEnum.Attacker, host.ObjectManager, new BattleAgentBudget());
            supplier.SetReserve(new[] { new PartyReserve(army.MapEventPartyIds[1], 1,
                new[] { new TroopReserveEntry(16, characterId, 0) }) },
                sideTotal: 2, playerOwnedParties: 1, authoritativeBattleSize: 1000);
            WithArmySupplier(battleId, supplier, () =>
                host.Resolve<IMessageBroker>().Publish(this, new NetworkMissionPeerEntered("A", battleId)));
            ready.AffirmativeAction();
            battle.Deployment.Tick(0);
            Assert.False(battle.Deployment.IsActivated);
            Assert.True(battle.ArmyDeployment.WaitingForArmies);
        });

        CoopBattleController returning = null!;
        leader.Call(() => returning = EnterArmyBattle(fixture, leader, battleId, new[] { army }, roles).Controller);
        // The campaign grant and the host's restore reply travel on independent links.
        var own = new CoopTroopSupplier(battleId, BattleSideEnum.Attacker, leader.ObjectManager, new BattleAgentBudget());
        WithArmySupplier(battleId, own, () =>
        {
            if (grantFirst) GrantReturningLeaderSupply(own, restored: false);
            host.Call(() =>
            {
                var network = host.Resolve<MockBattleNetwork>();
                network.RouteMessages = true;
                var reply = Assert.Single(network.DirectMessageSends,
                    send => send.ControllerId == "A" && send.Message is NetworkRestoreArmySupply);
                network.Send("A", reply.Message);
                battle.Deployment.CatchUpJoiner("A");
            });
            if (!grantFirst) GrantReturningLeaderSupply(own, restored: true);
            leader.Call(() =>
            {
                Assert.True(leader.ObjectManager.TryGetObject<Hero>(heroes[0], out var hero));
                Game.Current.PlayerTroop = hero.CharacterObject;
                Assert.False(own.WasPlayerHeroSupplied());
                Assert.Same(Hero.MainHero.CharacterObject, Assert.Single(own.SupplyTroops(1)).Troop);
                returning.OnMissionTick(0f);
            });
        });
        leader.Call(() =>
        {
            var deployment = returning.ArmyDeployment;
            deployment.OpenLayout();
            deployment.Flush(0);
            Assert.True(deployment.CanEdit);
            Assert.True(deployment.CanReady);
            Assert.False(deployment.IsActive);
            deployment.RequestReady();
            var reserve = Assert.Single(deployment.LocalPlan.Layout.Reserves);
            Assert.Equal(army.MapEventPartyIds[1], reserve.PartyId);
            Assert.Equal(16, Assert.Single(reserve.Seeds));
        });
        leader.PumpGameThread();
        host.PumpGameThread();
    }

    [Fact]
    public void LeaderReturningAfterHostReadyResumesCombatWithoutReopeningDeployment()
    {
        using var fixture = new MissionEngineFixture();
        EnterOutsideHost(fixture);
        host.Call(() =>
        {
            battle.OnMissionTick(0f);
            battle.Deployment.OnLocalDeploymentFinished();
        });
        var ready = DisconnectArmy();
        host.Call(() =>
        {
            ready.AffirmativeAction();
            battle.Deployment.Tick(0);
            Assert.True(battle.Deployment.IsActivated);
            Assert.False(battle.ArmyDeployment.WaitingForArmies);
            Assert.Single(host.Resolve<MockBattleNetwork>().NetworkSentMessages.GetMessages<NetworkBattleActivated>());
        });

        IArmyDeploymentControls returning = null!;
        leader.Call(() => returning = EnterArmyBattle(fixture, leader, battleId, new[] { army }, roles).Controller.ArmyDeployment);
        host.Call(() =>
        {
            host.Resolve<MockBattleNetwork>().RouteMessages = true;
            host.Resolve<IMessageBroker>().Publish(this, new NetworkMissionPeerEntered("A", battleId));
            battle.Deployment.CatchUpJoiner("A");
        });
        leader.Call(() =>
        {
            returning.OpenLayout();
            returning.Flush(0);
            Assert.False(returning.CanEdit);
            Assert.False(returning.CanReady);
            Assert.True(returning.IsActive);
            Assert.Null(returning.LocalPlan.Layout);
        });
        leader.PumpGameThread();
        host.PumpGameThread();
    }

    private void EnterOutsideHost(MissionEngineFixture fixture)
    {
        (battleId, parties, heroes) = SetupCoopBattleWithHeroes("A", "enemy", "B");
        army = new BattleArmy("A", new[] { "A", "B" }, AttackerPartyIds(parties[0], parties[2]));
        host.Call(() =>
        {
            (mission, battle) = EnterArmyBattle(fixture, host, battleId, new[] { army }, roles, BattleSideEnum.Defender);
            host.Resolve<MockBattleNetwork>().RouteMessages = false;
        });
    }

    private InquiryData DisconnectArmy()
    {
        using var inquiries = new InquiryCapture();
        host.Call(() =>
        {
            battle.OnMissionTick(0f);
            var broker = host.Resolve<IMessageBroker>();
            broker.Publish(this, new NetworkArmyMemberAbsent(battleId, "A"));
            Assert.Empty(inquiries.Shown);
            broker.Publish(this, new MissionPeerDisconnected("B", battleId));
            Assert.Null(battle.ArmyDeployment.LocalPlan);
            Assert.False(battle.ArmyDeployment.HasView);
            Assert.False(battle.ArmyDeployment.CanEdit);
            Assert.False(battle.Deployment.IsActivated);
        });
        return Assert.Single(inquiries.Shown);
    }

    private void GrantReturningLeaderSupply(CoopTroopSupplier supplier, bool restored)
    {
        leader.Call(() =>
        {
            Assert.True(leader.ObjectManager.TryGetObject<Hero>(heroes[0], out var hero));
            Game.Current.PlayerTroop = hero.CharacterObject;
            Assert.True(leader.ObjectManager.TryGetObject<MobileParty>(parties[0], out var party));
            party.Party.SetCustomName(new TaleWorlds.Localization.TextObject("A"));
            Assert.True(leader.ObjectManager.TryGetId(hero.CharacterObject, out var id));
            supplier.SetReserve(new[] { new PartyReserve(army.MapEventPartyIds[0], 1,
                new[] { new TroopReserveEntry(15, id, 0) }, isReceiverPlayerParty: true) },
                sideTotal: 2, playerOwnedParties: 1, authoritativeBattleSize: 1000);
            Assert.Equal(!restored, supplier.WasPlayerHeroSupplied());
        });
    }
}

/// <summary>Observes the native prompt and retains its callback to exercise stale clicks.</summary>
internal sealed class InquiryCapture : IDisposable
{
    // Publicizer exposes the backing field with the event's name (CS0229).
    private readonly System.Reflection.EventInfo show = typeof(InformationManager).GetEvent("OnShowInquiry")!;
    public List<InquiryData> Shown { get; } = new();

    public InquiryCapture() => show.AddEventHandler(null, (Action<InquiryData, bool, bool>)Capture);

    private void Capture(InquiryData inquiry, bool pause, bool prioritize) => Shown.Add(inquiry);

    public void Dispose() => show.RemoveEventHandler(null, (Action<InquiryData, bool, bool>)Capture);
}
