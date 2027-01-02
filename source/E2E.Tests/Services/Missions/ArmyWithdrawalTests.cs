using Coop.Api.Messaging;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.MapEvents.TroopSupply.Messages;
using Missions;
using Missions.Battles;
using Missions.Messages;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>Checks removal and health attribution by supplying party after a command change.</summary>
public class ArmyWithdrawalTests : MissionTestEnvironment
{
    private readonly Guid bRider = Guid.NewGuid();
    private readonly Guid cRider = Guid.NewGuid();
    private readonly Guid bHorse = Guid.NewGuid();
    private readonly Guid cHorse = Guid.NewGuid();
    private string battleId = null!;
    private string bParty = null!;
    private string cParty = null!;
    private string characterId = null!;
    private EnvironmentInstance host = null!;
    private CoopBattleController controller = null!;

    public ArmyWithdrawalTests(ITestOutputHelper output) : base(output, numClients: 5) { }

    [Fact]
    public void CaptainWithdrawalRemovesOnlyItsPartyAndKeepsTheOtherRiderAndHorseTogether()
    {
        const string hostId = "enemy";
        using var fixture = new MissionEngineFixture();
        WithdrawCaptainAfterSwap(fixture, hostId);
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

            controller.OnEndMissionInternal();
        });
    }

    [Fact]
    public void HostReportsWithdrawalHealthAndLaterWoundsToTheOriginalParties()
    {
        const string hostId = "enemy";
        using var fixture = new MissionEngineFixture();
        WithdrawCaptainAfterSwap(fixture, hostId);
        host.Call(() =>
        {
            var broker = host.Resolve<IMessageBroker>();
            // A requested host snapshot can race the withdrawal sweep.
            var snapshot = Guid.NewGuid();
            broker.Publish(this, new NetworkRequestBattleTroopHealth(battleId, new[] { bParty }, snapshot));
            var report = Assert.Single(host.NetworkSentMessages.GetMessages<NetworkBattleTroopHealth>());
            Assert.Equal(snapshot, report.SnapshotId);
            Assert.Equal(bParty, report.PartyId);
            Assert.Equal(51f, report.Survivors[17]);

            Assert.True(host.Resolve<INetworkAgentRegistry>().TryGetAgentInfo(cRider, out var rider));
            broker.Publish(this, new BattleAgentDied(rider.Agent, null, wounded: true));
            var casualty = Assert.Single(host.NetworkSentMessages.GetMessages<NetworkRequestBattleCasualty>());
            Assert.Equal(cParty, casualty.MapEventPartyId);
            Assert.Equal(characterId, casualty.TroopCharacterId);
            Assert.True(casualty.Wounded);
            controller.OnEndMissionInternal();
        });
    }

    [Theory]
    [InlineData("enemy")]
    [InlineData("ally")]
    public void HostAdoptsOnlyLateSurvivorsUntilTheCaptainReturnsInANewMission(string hostId)
    {
        using var fixture = new MissionEngineFixture();
        WithdrawCaptainAfterSwap(fixture, hostId);
        host.Call(() =>
        {
            var registry = host.Resolve<INetworkAgentRegistry>();
            var broker = host.Resolve<IMessageBroker>();
            Assert.True(registry.TryGetAgentInfo(cRider, out var rider));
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

    private void WithdrawCaptainAfterSwap(MissionEngineFixture fixture, string hostId)
    {
        (battleId, var parties) = SetupCoopBattle("A", "enemy", "B", "C", "ally");
        host = Clients.ElementAt(hostId == "ally" ? 4 : 1);
        characterId = CreateRegisteredObject<CharacterObject>();
        var keys = AttackerPartyIds(parties[0], parties[2], parties[3]);
        var army = new BattleArmy("A", new[] { "A", "B", "C" }, keys);
        bParty = keys[1];
        cParty = keys[2];
        host.Call(() =>
        {
            BattleSpawnGate.BeginBattle(battleId);
            var (mock, battle) = EnterArmyBattle(fixture, host, battleId, new[] { army },
                new BattleHostAssignment(hostId, army.Controllers, 1),
                hostId == "ally" ? BattleSideEnum.Attacker : BattleSideEnum.Defender);
            controller = battle;
            mock.AddTeam(BattleSideEnum.Attacker);
            mock.AddTeam(BattleSideEnum.Attacker);
            var broker = host.Resolve<IMessageBroker>();
            var registry = host.Resolve<INetworkAgentRegistry>();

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
            var layout = new NetworkArmyLayout(battleId, "A", 1, new[]
            {
                new ArmyFormation(0, new[] { bRider }, DeploymentFormationClass.Cavalry, 0),
                new ArmyFormation(1, new[] { cRider }, DeploymentFormationClass.Cavalry, 0),
            });
            const int revision = 5;
            var transferRevision = ArmyCommand.AuthorityRevision(1, revision);
            broker.Publish(this, new NetworkArmyPlan(layout.InstanceId, layout.LeaderId, layout, 1, revision, new[]
            {
                new ArmyClaim("B", Guid.NewGuid(), slot: 0, generation: 0, captain: true),
                new ArmyClaim("C", Guid.NewGuid(), slot: 1, generation: 0, captain: true),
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
    }

    private BattleAgentSpawnData Soldier(Guid id, string original, string holder, string party, int seed, int slot, Guid horse = default) =>
        new(id, characterId, default, BattleSideEnum.Attacker, 100f, holder, party, seed,
            new Equipment(), new BodyProperties(), new(new()), horse, slot,
            originalOwnerControllerId: original, authorityRevision: original == holder ? 0 : 1, mountHealth: 85f);

    [Fact]
    public void OriginalSupplierReportsTheHealthOfItsLiveAndRoutedTroopsAfterAChangeOfCaptain()
    {
        const int routedSeed = 77;
        const int liveSeed = 78;
        using var fixture = new MissionEngineFixture();
        (battleId, var parties) = SetupCoopBattle("A", "enemy", "B", "C", "ally");
        var client = Clients.ElementAt(3);
        characterId = CreateRegisteredObject<CharacterObject>();
        var partyId = Assert.Single(AttackerPartyIds(parties[3]));
        var army = new BattleArmy("A", new[] { "A", "B", "C" }, new[] { partyId });
        client.Call(() =>
        {
            BattleSpawnGate.BeginBattle(battleId);
            var (mock, controller) = EnterArmyBattle(fixture, client, battleId, new[] { army },
                new BattleHostAssignment("A", new[] { "B", "C" }, 1));
            var broker = client.Resolve<IMessageBroker>();
            var registry = client.Resolve<INetworkAgentRegistry>();

            var supplier = new CoopTroopSupplier(battleId, BattleSideEnum.Attacker, client.ObjectManager, new BattleAgentBudget());
            supplier.SetReserve(new[]
            {
                new PartyReserve(partyId, 0, new[]
                {
                    new TroopReserveEntry(routedSeed, characterId, 0), new TroopReserveEntry(liveSeed, characterId, 0),
                }, isReceiverPlayerParty: true),
            }, sideTotal: 2, playerOwnedParties: 1, authoritativeBattleSize: 1000);
            WithArmySupplier(battleId, supplier, () =>
            {
                var origins = supplier.SupplyTroops(2).Cast<CoopAgentOrigin>().ToDictionary(origin => origin.UniqueSeed);
                var routed = FieldWoundedUnderB(origins[routedSeed], health: 37f);
                FieldWoundedUnderB(origins[liveSeed], health: 42f);
                broker.Publish(this, new NetworkBattleAgentRouted(routed));
                Assert.False(registry.TryGetAgentInfo(routed, out _));
                controller.OnEndMissionInternal();
            });

            Guid FieldWoundedUnderB(CoopAgentOrigin origin, float health)
            {
                var troop = mock.SpawnAgent(new AgentBuildData(origin.Troop).TroopOrigin(origin)
                    .Team(mock.AttackerTeam.Shell).Controller(AgentControllerType.None));
                troop.Health = 100f;
                var id = Guid.NewGuid();
                Assert.True(registry.TryRegisterAgent("C", id, troop));
                Assert.True(registry.TryTransferAuthority("B", id));
                broker.Publish(this, new NetworkArmyHealth(battleId, id, health, 100f - health, 1));
                return id;
            }

            var report = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkBattleTroopHealth>());
            Assert.Equal(partyId, report.PartyId);
            Assert.Equal(37f, report.Survivors[routedSeed]);
            Assert.Equal(42f, report.Survivors[liveSeed]);
            var routedSurvivor = Assert.Single(report.RoutedSurvivors);
            Assert.Equal((routedSeed, 37f), (routedSurvivor.Key, routedSurvivor.Value));
            Assert.Empty(client.NetworkSentMessages.GetMessages<NetworkRequestBattleCasualty>());
        });
    }
}
