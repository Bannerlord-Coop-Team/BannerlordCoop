using Common.Messaging;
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
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>Checks removal and health attribution by supplying party after a command change.</summary>
public class ArmyWithdrawalTests : MissionTestEnvironment
{
    public ArmyWithdrawalTests(ITestOutputHelper output) : base(output, numClients: 5) { }

    [Theory]
    [InlineData("enemy")]
    [InlineData("ally")]
    public void CaptainWithdrawalRemovesOnlyItsPartyAndKeepsTheOtherRiderAndHorseTogether(string hostId)
    {
        using var fixture = new MissionEngineFixture();
        var (battleId, parties) = SetupCoopBattle("A", "enemy", "B", "C", "ally");
        var host = Clients.ElementAt(hostId == "ally" ? 4 : 1);
        var characterId = CreateRegisteredObject<CharacterObject>();
        var bRider = Guid.NewGuid();
        var cRider = Guid.NewGuid();
        var bHorse = Guid.NewGuid();
        var cHorse = Guid.NewGuid();
        string bParty = null!;
        string cParty = null!;
        CoopBattleController controller = null!;

        BattleAgentSpawnData Soldier(Guid id, string original, string holder, string party, int seed, int slot, Guid horse = default) =>
            new(id, characterId, default, BattleSideEnum.Attacker, 100f, holder, party, seed,
                new Equipment(), new BodyProperties(), new(new()), horse, slot,
                originalOwnerControllerId: original, authorityRevision: original == holder ? 0 : 1, mountHealth: 85f);

        host.Call(() =>
        {
            var mock = CreateConnectedMission(fixture, host, battleId);
            mock.PlayerTeam = hostId == "ally" ? mock.AttackerTeam : mock.DefenderTeam;
            mock.AddTeam(BattleSideEnum.Attacker);
            mock.AddTeam(BattleSideEnum.Attacker);
            controller = host.Resolve<CoopBattleController>();
            var broker = host.Resolve<IMessageBroker>();
            var registry = host.Resolve<INetworkAgentRegistry>();
            Assert.True(host.ObjectManager.TryGetObject<MapEvent>(battleId, out var battle));
            string PartyId(int index)
            {
                Assert.True(host.ObjectManager.TryGetObject<MobileParty>(parties[index], out var party));
                var entry = battle.AttackerSide.Parties.Single(p => p.Party == party.Party);
                Assert.True(host.ObjectManager.TryGetId(entry, out var id));
                return id;
            }
            bParty = PartyId(2);
            cParty = PartyId(3);
            var army = new BattleArmy("A", new[] { "A", "B", "C" }, new[] { PartyId(0), bParty, cParty });
            BattleSpawnGate.BeginBattle(battleId);
            broker.Publish(this, new PlayerEnteredBattle(battle, new[] { army }));
            host.Resolve<IBattleHostRegistry>().Set(battleId, new BattleHostAssignment(hostId, army.Controllers, 1));

            mock.SpawnMounted = true;
            broker.Publish(this, new NetworkSpawnBattleAgents(new[]
            {
                Soldier(bRider, "B", "B", bParty, 17, 0, bHorse),
                Soldier(cRider, "C", "C", cParty, 18, 1, cHorse),
            }));
            mock.SpawnMounted = false;
            Assert.True(registry.TryGetAgentInfo(bRider, out var b));
            Assert.True(registry.TryGetAgentInfo(cRider, out var c));
            Assert.True(registry.TryGetAgentInfo(bHorse, out _));
            Assert.True(registry.TryGetAgentInfo(cHorse, out _));

            // The captains exchanged cavalry. The host outside their army only receives their active plan.
            var layout = new NetworkArmyDeployment(battleId, "A", 1, new[]
            {
                new ArmyFormation(0, new[] { bRider }, DeploymentFormationClass.Cavalry, 0),
                new ArmyFormation(1, new[] { cRider }, DeploymentFormationClass.Cavalry, 0),
            });
            const int revision = 5;
            const long transferRevision = (1L << 32) + (revision << 8);
            broker.Publish(this, new NetworkArmyPlan(layout, 1, revision, new[]
            {
                new ArmyClaim("B", Guid.NewGuid(), 0, 0, true),
                new ArmyClaim("C", Guid.NewGuid(), 1, 0, true),
            }, ArmyPlanPhase.Active, transfers: new[]
            {
                new ArmyTransfer(bRider, 1, transferRevision, bHorse),
                new ArmyTransfer(cRider, 0, transferRevision, cHorse),
            }));
            Assert.Equal("C", b.CurrentAuthority);
            Assert.Equal("B", c.CurrentAuthority);
            broker.Publish(this, new NetworkArmyHealth(battleId, bRider, 51f, 49f, transferRevision));
            broker.Publish(this, new NetworkArmyHealth(battleId, cRider, 68f, 32f, transferRevision));
            broker.Publish(this, new NetworkArmyHealth(battleId, cHorse, 61f, 24f, transferRevision));
            broker.Publish(this, new MissionPeerLeft("B", battleId));
        });
        host.PumpGameThread();
        host.Call(() =>
        {
            var registry = host.Resolve<INetworkAgentRegistry>();
            Assert.False(registry.TryGetAgentInfo(bRider, out _));
            Assert.False(registry.TryGetAgentInfo(bHorse, out _));
            Assert.True(registry.TryGetAgentInfo(cRider, out var rider));
            Assert.True(registry.TryGetAgentInfo(cHorse, out var horse));
            Assert.Same(rider.Agent.MountAgent, horse.Agent);
            Assert.Equal(61f, horse.Agent.Health);
            Assert.Equal(hostId, rider.CurrentAuthority);
            Assert.Equal(hostId, horse.CurrentAuthority);
            Assert.Equal("C", rider.OriginalOwner);
            Assert.Equal(68f, rider.Agent.Health);
            Assert.Equal(18, Assert.IsType<CoopAgentOrigin>(rider.Agent.Origin).UniqueSeed);

            var broker = host.Resolve<IMessageBroker>();
            // A requested host snapshot can race the withdrawal sweep.
            var snapshot = Guid.NewGuid();
            broker.Publish(this, new NetworkRequestBattleTroopHealth(battleId, new[] { bParty }, snapshot));
            var report = Assert.Single(host.NetworkSentMessages.GetMessages<NetworkBattleTroopHealth>());
            Assert.Equal(snapshot, report.SnapshotId);
            Assert.Equal(51f, report.Survivors[17]);

            var orphan = Guid.NewGuid();
            var lateB = Guid.NewGuid();
            var lateC = Guid.NewGuid();
            broker.Publish(this, new NetworkSpawnBattleAgents(new[]
            {
                Soldier(orphan, "C", hostId, cParty, 21, 0),
                Soldier(lateB, "B", "C", bParty, 19, 1),
                Soldier(lateC, "C", "B", cParty, 20, 0),
            }));
            Assert.False(registry.TryGetAgentInfo(lateB, out _));
            Assert.True(registry.TryGetAgentInfo(lateC, out var survivor));
            Assert.Equal(hostId, survivor.CurrentAuthority);
            Assert.True(registry.TryGetAgentInfo(orphan, out var adopted));
            Assert.Equal(hostId, adopted.CurrentAuthority);
            Assert.Same(rider.Agent.Team, adopted.Agent.Team);
            Assert.NotSame(Mission.Current.PlayerTeam, adopted.Agent.Team);

            broker.Publish(this, new BattleAgentDied(rider.Agent, null, wounded: true));
            var casualty = Assert.Single(host.NetworkSentMessages.GetMessages<NetworkRequestBattleCasualty>());
            Assert.Equal(cParty, casualty.MapEventPartyId);
            Assert.Equal(characterId, casualty.TroopCharacterId);
            Assert.True(casualty.Wounded);
            controller.OnEndMissionInternal();
            Assert.Empty(registry.GetControllerIds());

            // Re-enter after B returns. The previous mission must not adopt B's catch-up records.
            var nextMission = CreateConnectedMission(fixture, host, battleId);
            nextMission.PlayerTeam = nextMission.DefenderTeam;
            var next = host.Resolve<CoopBattleController>();
            Assert.True(next.Session.TryBegin(battleId));
            BattleSpawnGate.BeginBattle(battleId);
            broker.Publish(this, new NetworkSpawnBattleAgents(new[]
            {
                Soldier(lateC, "C", "B", cParty, 20, 0),
            }));
            Assert.True(registry.TryGetAgentInfo(lateC, out var returned));
            Assert.Equal("B", returned.CurrentAuthority);
            Assert.NotSame(survivor.Agent, returned.Agent);
            next.OnEndMissionInternal();
        });
    }

    [Fact]
    public void OriginalSupplierReportsTheHealthOfItsRoutedTroopAfterAChangeOfCaptain()
    {
        using var fixture = new MissionEngineFixture();
        var (battleId, parties) = SetupCoopBattle("A", "enemy", "B", "C", "ally");
        var client = Clients.ElementAt(3);
        var characterId = CreateRegisteredObject<CharacterObject>();
        client.Call(() =>
        {
            var mock = CreateConnectedMission(fixture, client, battleId);
            var controller = client.Resolve<CoopBattleController>();
            var broker = client.Resolve<IMessageBroker>();
            var registry = client.Resolve<INetworkAgentRegistry>();
            Assert.True(client.ObjectManager.TryGetObject<MapEvent>(battleId, out var battle));
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(parties[3], out var party));
            var entry = battle.AttackerSide.Parties.Single(p => p.Party == party.Party);
            Assert.True(client.ObjectManager.TryGetId(entry, out var partyId));
            BattleSpawnGate.BeginBattle(battleId);
            var army = new BattleArmy("A", new[] { "A", "B", "C" }, new[] { partyId });
            broker.Publish(this, new PlayerEnteredBattle(battle, new[] { army }));
            client.Resolve<IBattleHostRegistry>().Set(battleId, new BattleHostAssignment("A", new[] { "B", "C" }, 1));

            var supplier = new CoopTroopSupplier(battleId, BattleSideEnum.Attacker, client.ObjectManager, new BattleAgentBudget());
            supplier.SetReserve(new[]
            {
                new PartyReserve(partyId, 0, new[] { new TroopReserveEntry(77, characterId, 0) }, isReceiverPlayerParty: true),
            }, sideTotal: 1, playerOwnedParties: 1, authoritativeBattleSize: 1000);
            CoopTroopSupplierRegistry.ClearBattle(battleId);
            CoopTroopSupplierRegistry.Register(supplier);
            var origin = Assert.Single(supplier.SupplyTroops(1));
            var troop = mock.SpawnAgent(new AgentBuildData(origin.Troop).TroopOrigin(origin)
                .Team(mock.AttackerTeam.Shell).Controller(AgentControllerType.None));
            troop.Health = 100f;
            var id = Guid.NewGuid();
            Assert.True(registry.TryRegisterAgent("C", id, troop));
            Assert.True(registry.TryTransferAuthority("B", id));
            broker.Publish(this, new NetworkArmyHealth(battleId, id, 37f, 63f, 1));
            broker.Publish(this, new NetworkBattleAgentRouted(id));
            Assert.False(registry.TryGetAgentInfo(id, out _));
            controller.OnEndMissionInternal();
            var report = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkBattleTroopHealth>());
            Assert.Equal(partyId, report.PartyId);
            Assert.Equal(37f, report.Survivors[77]);
            Assert.Equal(37f, report.RoutedSurvivors[77]);
            Assert.Empty(client.NetworkSentMessages.GetMessages<NetworkRequestBattleCasualty>());
        });
    }
}
