using Coop.Api.Messaging;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.Mock;
using E2E.Tests.Environment.MockEngine;
using E2E.Tests.Util;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.TroopSupply;
using Missions.Battles;
using Missions.Messages;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Library;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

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
        using var inquiries = new InquiryRecorder();
        host.Call(() =>
        {
            mission.DeploymentInProgress = true;
            mission.DeploymentController.TeamSetupOver = false;
            var broker = host.Resolve<IMessageBroker>();
            broker.Publish(this, new NetworkBattleMemberAbsent(battleId, "A"));
            broker.Publish(this, new MissionPeerDisconnected("B", battleId));
            battle.OnMissionTick(0f);
            Assert.Empty(inquiries.Items);
            Assert.True(battle.ArmyDeployment.WaitingForArmies);

            mission.DeploymentController.TeamSetupOver = true;
            battle.OnMissionTick(0f);
            Assert.Single(inquiries.Items);
            Assert.False(battle.Deployment.IsActivated);
        });
    }

    [Fact]
    public void WithdrawalOfLastMemberDoesNotCountAsAConfirmedDisconnect()
    {
        using var fixture = new MissionEngineFixture();
        EnterOutsideHost(fixture);
        using var inquiries = new InquiryRecorder();
        host.Call(() =>
        {
            battle.OnMissionTick(0f);
            var broker = host.Resolve<IMessageBroker>();
            broker.Publish(this, new NetworkBattleMemberAbsent(battleId, "A"));
            broker.Publish(this, new MissionPeerLeft("B", battleId));
            battle.OnMissionTick(0f);
            Assert.Empty(inquiries.Items);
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
                battle.ArmyPlans.CatchUp("A");
            });
            if (!grantFirst) GrantReturningLeaderSupply(own, restored: true);
            leader.Call(() =>
            {
                Assert.True(leader.ObjectManager.TryGetObject<Hero>(heroes[0], out var hero));
                Game.Current.PlayerTroop = hero.CharacterObject;
                Assert.False(own.WasPlayerHeroSupplied());
                Assert.All(own.GetCommittedSupplyByParty(), party => Assert.Equal(0, party.committed));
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
            mission.Shell.AllowAiTicking = true;
            battle.OnAfterDeploymentFinished();
            Assert.False(mission.Shell.AllowAiTicking);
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
            battle.ArmyPlans.CatchUp("A");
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
        using var inquiries = new InquiryRecorder();
        host.Call(() =>
        {
            battle.OnMissionTick(0f);
            var broker = host.Resolve<IMessageBroker>();
            broker.Publish(this, new NetworkBattleMemberAbsent(battleId, "A"));
            Assert.Empty(inquiries.Items);
            broker.Publish(this, new MissionPeerDisconnected("B", battleId));
            Assert.Null(battle.ArmyDeployment.LocalPlan);
            Assert.Null(battle.ArmyDeployment.View);
            Assert.False(battle.ArmyDeployment.CanEdit);
            Assert.False(battle.Deployment.IsActivated);
        });
        return Assert.Single(inquiries.Items);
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
