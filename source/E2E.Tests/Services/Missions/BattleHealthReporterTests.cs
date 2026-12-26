using Coop.Api.Messaging;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.MapEvents.TroopSupply.Messages;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using Common.Network;
using GameInterface.Services.Entity;
using GameInterface.Services.MapEvents;
using Missions;
using Missions.Battles;
using Moq;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>Checks the survivor health a battle host reports for withdrawn parties.</summary>
public class BattleHealthReporterTests : MissionTestEnvironment
{
    public BattleHealthReporterTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void WithdrawnAdoptedSurvivor_IsIncludedOnceInRequestedHolderSnapshot(bool promoted, bool collected)
    {
        using var fixture = new MissionEngineFixture();
        var (mapEventId, _) = SetupCoopBattle("A", "B");
        var client = Clients.First();
        client.Call(() =>
        {
            fixture.CreateMission(client);
            var hosts = client.Resolve<IBattleHostRegistry>();
            hosts.Set(mapEventId, new BattleHostAssignment(promoted ? "B" : "A", Array.Empty<string>(), 1));
            var session = new BattleSession(client.Resolve<IControllerIdProvider>(), hosts);
            Assert.True(session.TryBegin(mapEventId));
            var registry = client.Resolve<INetworkAgentRegistry>();
            var broker = client.Resolve<IMessageBroker>();
            using var health = new BattleHealthReporter(client.Resolve<INetwork>(), broker, session, registry,
                Mock.Of<IArmyAgentLookup>(), CoopTroopSupplierRegistry.GetSuppliers);
            var character = (CharacterObject)Game.Current.PlayerTroop;
            var origin = new CoopAgentOrigin(character, null, 0, null, new UniqueTroopDescriptor(77), "withdrawn-party");
            var agent = Mission.Current.SpawnAgent(new AgentBuildData(character)
                .Controller(AgentControllerType.AI).TroopOrigin(origin));
            agent.Health = 37f;
            var agentId = Guid.NewGuid();
            Assert.True(registry.TryRegisterAgent("B", agentId, agent));
            if (!promoted) Assert.True(registry.TryTransferAuthority("A", agentId));
            health.RecordWithdrawnHealth(agent);
            registry.RemoveAgent(agentId);
            if (collected) broker.Publish(this, new NetworkBattleTroopHealthCollected(mapEventId, new[] { "withdrawn-party" }));
            if (promoted) hosts.Set(mapEventId, new BattleHostAssignment("A", Array.Empty<string>(), 2));
            var snapshotId = Guid.NewGuid();
            broker.Publish(this, new NetworkRequestBattleTroopHealth(mapEventId, new[] { "withdrawn-party" }, snapshotId));
            var report = ProtoBuf.Serializer.DeepClone(client.NetworkSentMessages
                .GetMessages<NetworkBattleTroopHealth>().Single());
            Assert.Equal(snapshotId, report.SnapshotId);
            if (collected)
            {
                Assert.True(report.Survivors == null || report.Survivors.Count == 0);
                Assert.True(report.RoutedSurvivors == null || report.RoutedSurvivors.Count == 0);
                return;
            }
            Assert.Equal(37f, report.Survivors[77]);
            Assert.Equal(37f, report.RoutedSurvivors[77]);
            broker.Publish(this, new NetworkRequestBattleTroopHealth(mapEventId, new[] { "withdrawn-party" }, Guid.NewGuid()));
            var next = client.NetworkSentMessages.GetMessages<NetworkBattleTroopHealth>().Last();
            Assert.Empty(next.Survivors);
            Assert.Empty(next.RoutedSurvivors);
            Assert.Equal(37f, report.Survivors[77]);
        });
    }
}
