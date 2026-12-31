using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.TroopSupply;
using Missions;
using Missions.Battles;
using Moq;
using Missions.Messages;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>
/// #4650: a siege assault spawns every troop on foot (the spawn handler turns both sides' horses off). Troops the
/// reinforcement fielder brings back after an authority migration must follow the same side setting, or cavalry rides
/// into the siege and blocks the gates.
/// </summary>
public class ReinforcementFielderSiegeHorsesTests : MissionTestEnvironment
{
    public ReinforcementFielderSiegeHorsesTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public void FieldRecoverySide_SpawnsAHorseOnlyWhenTheSideSpawnsHorses(bool sideSpawnsHorses, int expectedMounts)
    {
        using var fixture = new MissionEngineFixture();
        var (_, partyIds) = SetupCoopBattle("host", "peer");
        var client = Clients.First();
        client.Call(() =>
        {
            var mock = fixture.CreateMission(client);
            var registry = client.Resolve<INetworkAgentRegistry>();
            var component = new Mock<ICoopMissionComponent>();
            component.SetupGet(value => value.AgentRegistry).Returns(registry);
            var instanceId = "recovery-" + Guid.NewGuid();
            using var fielder = new ReinforcementFielder(client.Resolve<Coop.Api.Messaging.IMessageBroker>(), client.ObjectManager,
                component.Object, Mock.Of<IBattleSession>(value => value.InstanceId == instanceId), Mock.Of<IBattleDeploymentCoordinator>(),
                Mock.Of<IAgentFormationAssigner>(), new CasualtyAttributionMap(), new BattleAgentBudget(),
                client.Resolve<IBattleTeamResolver>(), () => Array.Empty<(BattleAgentSpawnData, bool)>());
            var character = (CharacterObject)Game.Current.PlayerTroop;
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(partyIds[0], out var party));
            var supplier = new CoopTroopSupplier(instanceId, BattleSideEnum.Attacker, client.ObjectManager, new BattleAgentBudget());
            supplier.SetReserve(new[] { new PartyReserve("besiegers", 1, new[] { new TroopReserveEntry(1, "troop", 0) }) },
                sideTotal: 1, playerOwnedParties: 0, authoritativeBattleSize: 1000);
            ReinforcementFielderMigrationReserveTests.QueueRecovery(supplier,
                new CoopAgentOrigin(character, party.Party, 0, null, new UniqueTroopDescriptor(1), "besiegers"));
            mock.SpawnMounted = true; // the troop's equipment would mount a horse

            CoopTroopSupplierRegistry.Register(supplier);
            try
            {
                int spawned = fielder.FieldRecoverySide(BattleSideEnum.Attacker, 1, new Dictionary<Formation, bool>(), sideSpawnsHorses);

                Assert.Equal(1, spawned);
                Assert.Equal(expectedMounts, Mission.Current.Agents.Count(agent => agent.IsMount));
            }
            finally
            {
                CoopTroopSupplierRegistry.ClearBattle(instanceId);
            }
        });
    }
}
