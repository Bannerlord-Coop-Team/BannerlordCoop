using System;
using System.Collections.Generic;
using System.Linq;
using Coop.Api.Messaging;
using Common.Network;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.Players;
using Missions.Battles;
using Missions.Messages;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>
/// Regression coverage for field-battle reserve handoffs while the mission is loading.
/// </summary>
public class CoopFieldBattleReserveTests : MissionTestEnvironment
{
    private const int DefenderRosterSize = 21;

    public CoopFieldBattleReserveTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void NoFitDefendersOnServer_EndsTheMissionForEveryone()
    {
        var (host, peer) = (Clients.First(), Clients.Last());
        var (battleId, partyIds) = SetupCoopBattle("host", "unconnected-defender", "ally");
        const string peerId = "ally";
        SetControllerId(peer, peerId);
        SetDefenderRoster(battleId, 0);

        using (var fixture = new MissionEngineFixture())
        {
            var peerMission = EnterFieldMission(fixture, peer, peerId, partyIds.Last(), battleId);
            // Both clients share the supplier registry in-process. Discard the peer's buffered reply.
            CoopTroopSupplierRegistry.ClearBattle(battleId);
            var hostMission = EnterFieldMission(fixture, host, "host", partyIds[0], battleId);
            try
            {
                MakeMissionReady(host, battleId);
                Server.Call(() =>
                {
                    Assert.False(Server.ObjectManager.TryGetObject<MapEvent>(battleId, out _));
                    foreach (var id in partyIds)
                        Assert.Null(Server.GetRegisteredObject<MobileParty>(id).MapEvent);
                });
                Assert.Equal(2, Server.NetworkSentMessages.GetMessages<NetworkEndBattleMission>().Count());
                Assert.True(hostMission.EndMissionCalled);
                Assert.True(peerMission.EndMissionCalled);
            }
            finally
            {
                // The headless engine records EndMission. Drive the real leave callbacks before returning to the map.
                foreach (var client in Clients)
                    LeaveFieldMission(client);
            }
        }

    }

    [Fact]
    public void AnotherClientOwnsEveryDefender_HostStillSizesTheBattle()
    {
        var (host, peer) = (Clients.First(), Clients.Last());
        var (battleId, partyIds) = SetupCoopBattle("host", "defender");
        SetControllerId(peer, "defender");
        SetDefenderRoster(battleId, DefenderRosterSize);

        using var fixture = new MissionEngineFixture();
        var peerMission = EnterFieldMission(fixture, peer, "defender", partyIds.Last(), battleId);
        CoopTroopSupplierRegistry.ClearBattle(battleId);
        var hostMission = EnterFieldMission(fixture, host, "host", partyIds[0], battleId);
        try
        {
            using var engine = new HeadlessSpawnEngine();
            var (handler, defender) = CreateHostSpawnHandler(host, hostMission, battleId);
            host.Call(() =>
            {
                handler.AfterStart();
                handler.OnMissionTick(0.1f);
                Assert.False(handler.IsSized);
                Assert.False(hostMission.EndMissionCalled);
            });

            // Deliver the election on the poller between the last game-thread pump and this mission tick.
            var router = host.Resolve<TestNetworkRouter>();
            router.ReceiveContext = TestNetworkReceiveContext.PollerThread;
            MakeMissionReady(host, battleId);
            Server.PumpGameThread();
            router.ReceiveContext = TestNetworkReceiveContext.GameThread;
            host.Call(() => handler.OnMissionTick(0.1f), MapEventDisabledMethods);
            Assert.False(handler.IsSized);
            host.PumpGameThread();
            peer.PumpGameThread();
            AssertHost(Server, battleId, "host");
            Assert.True(defender.IsPopulated);
            Assert.True(handler.ReadSizing().Revision > 0);
            Assert.Equal(DefenderRosterSize, defender.SideTotalTroops);
            Assert.Equal(0, defender.TotalTroops);
            host.Call(() =>
            {
                handler.OnMissionTick(0.1f);
                Assert.True(handler.IsSized);
                Assert.Equal(0, handler._missionAgentSpawnLogic.DefenderActivePhase.TotalSpawnNumber);
                Assert.True(handler._missionAgentSpawnLogic.AttackerActivePhase.InitialSpawnNumber > 0);
            }, MapEventDisabledMethods);
            Server.Call(() => Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(battleId, out _)));
            Assert.False(hostMission.EndMissionCalled);
            Assert.False(peerMission.EndMissionCalled);
        }
        finally
        {
            foreach (var client in Clients)
                LeaveFieldMission(client);
        }
    }

    [Fact]
    public void AllyReclaimsReserveDuringInit_HostCanSupplyItsInitialQuota()
    {
        var (battleId, partyIds) = SetupCoopBattle("host", "offline-defender", "returning-ally");
        SetDefenderRoster(battleId, DefenderRosterSize);
        var (host, ally) = (Clients.First(), Clients.Last());
        SetControllerId(ally, "returning-ally");
        using var fixture = new MissionEngineFixture();
        using var engine = new HeadlessSpawnEngine();
        CoopTroopSupplierRegistry.ClearBattle(battleId);
        var mission = EnterFieldMission(fixture, host, "host", partyIds[0], battleId);
        var router = host.Resolve<TestNetworkRouter>();
        try
        {
            var (handler, _) = CreateHostSpawnHandler(host, mission, battleId);
            MakeMissionReady(host, battleId);
            var attacker = CoopTroopSupplierRegistry.GetSuppliers(battleId)
                .Single(supplier => supplier.Side == BattleSideEnum.Attacker);
            int combined = attacker.TotalTroops;
            int own = attacker.GetRemainingForParty(attacker.PlayerPartyId);
            Assert.InRange(own, 1, combined - 1);

            // Hold the ally's reply too because both clients share a supplier registry in this fixture.
            router.PauseLink(Server.NetPeer, host.NetPeer);
            router.PauseLink(Server.NetPeer, ally.NetPeer);
            Server.Call(() => Server.Resolve<IPlayerManager>().BindRegisteredPeer("returning-ally", ally.NetPeer));
            EnterBattle(ally, battleId, missionReady: false);
            Assert.Equal(combined, attacker.TotalTroops);

            engine.DuringInit(() =>
            {
                router.ResumeLink(Server.NetPeer, host.NetPeer);
                router.RunUntilIdle();
            });
            host.Call(handler.AfterStart, MapEventDisabledMethods);
            Assert.True(handler.IsSized);
            Assert.Equal(combined, attacker.SideTotalTroops);
            Assert.Equal(own, attacker.TotalTroops);

            var phase = handler._missionAgentSpawnLogic.AttackerActivePhase;
            Assert.InRange(phase.InitialSpawnNumber, 1, attacker.NumTroopsNotSupplied);
            Assert.Equal(own, phase.TotalSpawnNumber);
        }
        finally
        {
            router.ResumeLink(Server.NetPeer, host.NetPeer);
            LeaveFieldMission(host);
            CoopTroopSupplierRegistry.ClearBattle(battleId);
            router.ResumeLink(Server.NetPeer, ally.NetPeer);
        }
    }

    [Fact]
    public void RejoinAfterHeroGoesDown_WaitsForHandoffThenKeepsTheRemainingTroops()
    {
        using var fixture = new MissionEngineFixture();
        using var engine = new HeadlessSpawnEngine();
        var (battleId, _, heroIds) = SetupCoopBattleWithHeroes("host", "returner");
        var client = Clients.Last();
        var troopId = CreateRegisteredObject<CharacterObject>();
        client.Call(() =>
        {
            var mission = fixture.CreateMission(client);
            mission.PlayerTeam = mission.DefenderTeam;
            var controller = client.Resolve<CoopBattleController>();
            controller.Mission = mission.Shell;
            mission.Shell.MissionBehaviors.Add(controller);
            Assert.True(controller.Session.TryBegin(battleId));
            var broker = client.Resolve<IMessageBroker>();
            broker.Publish(this, new NetworkBattleActivated(battleId));
            Assert.True(controller.Deployment.IsActivated);

            var battle = client.GetRegisteredObject<MapEvent>(battleId);
            Assert.True(client.ObjectManager.TryGetId(battle.DefenderSide.Parties.Single(), out var partyId));
            var hero = client.GetRegisteredObject<Hero>(heroIds[1]);
            Game.Current.PlayerTroop = hero.CharacterObject;
            Assert.True(client.ObjectManager.TryGetId(hero.CharacterObject, out var heroId));
            var entries = Enumerable.Range(1, 328)
                .Select(seed => new TroopReserveEntry(seed, seed == 1 ? heroId : troopId, 0)).ToArray();
            var budget = new BattleAgentBudget();
            var defender = new CoopTroopSupplier(battleId, BattleSideEnum.Defender, client.ObjectManager, budget);
            var attacker = new CoopTroopSupplier(battleId, BattleSideEnum.Attacker, client.ObjectManager, budget);
            defender.SetReserve(new[] { new PartyReserve(partyId, 111, entries, isReceiverPlayerParty: true) },
                sideTotal: 328, playerOwnedParties: 1, authoritativeBattleSize: 200);
            attacker.SetReserve(Array.Empty<PartyReserve>(), sideTotal: 328, playerOwnedParties: 1, authoritativeBattleSize: 200);
            var handler = new CoopBattleMissionSpawnHandler(defender, attacker, broker, BattleSideEnum.Defender)
            {
                Mission = mission.Shell,
                _mapEvent = battle,
                _missionAgentSpawnLogic = HeadlessSpawnEngine.CreateSpawnLogic(mission.Shell),
            };

            handler.AfterStart();
            handler.OnMissionTick(14f);
            Assert.False(handler.IsSized);
            Assert.False(mission.EndMissionCalled);

            handler.OnMissionTick(1f);
            Assert.False(mission.EndMissionCalled);
            Assert.True(handler.IsSized);
            Assert.Null(mission.Shell.InitialPlayerAgent);
            Assert.Equal(217, handler._missionAgentSpawnLogic.DefenderActivePhase.TotalSpawnNumber);
        }, MapEventDisabledMethods);
    }

    [Fact]
    public void DeploymentWithoutPlayer_LeavesTheCompanionGeneralInCommand()
    {
        using var fixture = new MissionEngineFixture();
        var client = Clients.First();
        var companionId = CreateRegisteredObject<Hero>();
        client.Call(() =>
        {
            var mission = fixture.CreateMission(client);
            mission.PlayerTeam = mission.DefenderTeam;
            var team = mission.PlayerTeam.Shell;
            // Harmony can inline Mission.PlayerTeam before the fixture patches its getter.
            mission.Shell.Teams = mission.Teams;
            mission.Teams._playerTeam = team;
            var companion = mission.SpawnAgent(new AgentBuildData(client.GetRegisteredObject<Hero>(companionId).CharacterObject)
                .Team(team).Controller(AgentControllerType.AI));
            team.GeneralAgent = companion;
            // OnBattleSideSpawned already created the companion's general formation.
            var logic = new GeneralsAndCaptainsAssignmentLogic(null, null)
            {
                Mission = mission.Shell,
                _isPlayerTeamGeneralFormationSet = true,
            };

            Assert.Null(mission.Shell.InitialPlayerAgent);
            logic.OnDeploymentFinished();
            Assert.Same(companion, team.GeneralAgent);
        });
    }

    private void SetDefenderRoster(string battleId, int fitTroops)
    {
        var troopId = CreateRegisteredObject<CharacterObject>();
        Server.Call(() =>
        {
            var party = Server.GetRegisteredObject<MapEvent>(battleId).DefenderSide.Parties.Single();
            var troop = Server.GetRegisteredObject<CharacterObject>(troopId);
            party.Party.MemberRoster.Clear();
            party.Party.MemberRoster.AddToCounts(troop, DefenderRosterSize, woundedCount: DefenderRosterSize - fitTroops);
            party.Update();
        });
    }

    private static void LeaveFieldMission(EnvironmentInstance client)
    {
        client.Call(() =>
        {
            Mission.Current.GetMissionBehavior<CoopBattleController>().OnEndMissionInternal();
            Mission.Current.GetMissionBehavior<BattleResultReadyLogic>().OnEndMissionInternal();
        });
    }

    private static (CoopBattleMissionSpawnHandler handler, CoopTroopSupplier defender) CreateHostSpawnHandler(
        EnvironmentInstance host, MockMission mission, string battleId)
    {
        var budget = new BattleAgentBudget();
        var defender = new CoopTroopSupplier(battleId, BattleSideEnum.Defender, host.ObjectManager, budget);
        var attacker = new CoopTroopSupplier(battleId, BattleSideEnum.Attacker, host.ObjectManager, budget);
        CoopTroopSupplierRegistry.Register(defender);
        CoopTroopSupplierRegistry.Register(attacker);
        Assert.True(attacker.IsPopulated);
        Assert.False(defender.IsPopulated);

        var handler = new CoopBattleMissionSpawnHandler(defender, attacker,
            host.Resolve<IMessageBroker>(), BattleSideEnum.Attacker)
        {
            Mission = mission.Shell,
            _missionAgentSpawnLogic = HeadlessSpawnEngine.CreateSpawnLogic(mission.Shell),
        };
        host.Call(() => handler._mapEvent = host.GetRegisteredObject<MapEvent>(battleId));
        return (handler, defender);
    }

    private MockMission EnterFieldMission(MissionEngineFixture fixture, EnvironmentInstance client,
        string controllerId, string partyId, string battleId)
    {
        Server.Call(() => Server.Resolve<IPlayerManager>().BindRegisteredPeer(controllerId, client.NetPeer));
        MockMission mission = null!;
        client.Call(() =>
        {
            Campaign.Current.MainParty = client.GetRegisteredObject<MobileParty>(partyId);
            Assert.NotNull(MobileParty.MainParty.MapEvent);
            mission = fixture.CreateMission(client);
            mission.Shell.CurrentState = Mission.State.Continuing;
            var controller = client.Resolve<CoopBattleController>();
            controller.Mission = mission.Shell;
            mission.Shell.MissionBehaviors.Add(controller);
            mission.Shell.MissionBehaviors.Add(new BattleResultReadyLogic(controller.ResultCommitter,
                controller.SiegeEngineStateReporter, client.Resolve<IMessageBroker>(), controller.Session,
                controller.Deployment, client.Resolve<INetwork>()) { Mission = mission.Shell });
        });
        EnterBattle(client, battleId, missionReady: false);
        return mission;
    }

}
