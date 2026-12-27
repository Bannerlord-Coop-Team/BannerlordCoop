using System;
using System.Collections.Generic;
using System.Linq;
using Coop.Api.Messaging;
using Common.Network;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.MockEngine;
using E2E.Tests.Util;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages;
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
                // The defenders were wounded before the battle, so nobody beat them and nobody wins.
                Assert.Empty(Server.InternalMessages.GetMessages<BattleStateChangeProcessed>());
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

    private void SetDefenderRoster(string battleId, int fitTroops)
    {
        var troopId = CreateRegisteredObject<CharacterObject>();
        Server.Call(() =>
        {
            var party = Server.GetRegisteredObject<MapEvent>(battleId).DefenderSide.Parties.Single().Party;
            var troop = Server.GetRegisteredObject<CharacterObject>(troopId);
            PartyRosterStaging.SetTroops(party, troop, DefenderRosterSize, wounded: DefenderRosterSize - fitTroops);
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
