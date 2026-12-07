using Coop.Core.Server.Services.Stances.Messages;
using Coop.IntegrationTests.Environment;
using Coop.IntegrationTests.Environment.Instance;
using Coop.IntegrationTests.Kingdoms;
using GameInterface.Services.Stances;
using GameInterface.Services.Stances.Messages;
using GameInterface.Services.Stances.Patches;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;

namespace Coop.IntegrationTests.Stances
{
    /// <summary>
    /// Test class for make-peace stance sync, including daily tribute.
    /// </summary>
    [Collection(KingdomSyncGameThreadCollection.Name)]
    public class FactionMakePeaceSyncTest
    {
        // Creates a test environment with 1 server and 2 clients by default
        internal TestEnvironment TestEnvironment { get; } = new TestEnvironment();

        [Fact]
        public void ServerFaction_MakePeaceAction_Publishes_AllClients()
        {
            // Arrange
            var server = TestEnvironment.Server;
            var kingdom1 = server.CreateRegisteredObject<Kingdom>("kingdom1");
            var kingdom2 = server.CreateRegisteredObject<Kingdom>("kingdom2");

            // Act
            var disabledMethods = new[]
            {
                typeof(PeacePursuitCleaner).GetMethod(nameof(PeacePursuitCleaner.HoldAiPartiesPursuingEachOther))!
            };

            server.Call(() =>
            {
                Assert.True(MakePeaceActionPatch.Prefix(
                    kingdom1,
                    kingdom2,
                    dailyTributeFrom1To2: 50,
                    dailyTributeDuration: 30,
                    detail: MakePeaceAction.MakePeaceDetail.ByKingdomDecision));

                MakePeaceActionPatch.Postfix(
                    kingdom1,
                    kingdom2,
                    dailyTributeFrom1To2: 50,
                    dailyTributeDuration: 30,
                    detail: MakePeaceAction.MakePeaceDetail.ByKingdomDecision,
                    __runOriginal: true);
            }, disabledMethods);

            // Assert
            Assert.Single(server.NetworkSentMessages.GetMessages<NetworkMakePeace>(),
                message => message.Faction1Id == "kingdom1"
                           && message.Faction2Id == "kingdom2"
                           && message.DailyTribute == 50
                           && message.DailyTributeDuration == 30
                           && message.Detail == (int)MakePeaceAction.MakePeaceDetail.ByKingdomDecision);

            foreach (EnvironmentInstance client in TestEnvironment.Clients)
            {
                Assert.Single(client.InternalMessages.GetMessages<MakePeaceChanged>(),
                    message => message.Faction1Id == "kingdom1"
                               && message.Faction2Id == "kingdom2"
                               && message.DailyTribute == 50
                               && message.DailyTributeDuration == 30
                               && message.Detail == (int)MakePeaceAction.MakePeaceDetail.ByKingdomDecision);
            }
        }

        [Fact]
        public void ServerFaction_PeaceRefusedByAnotherPrefix_PublishesNothing()
        {
            // Arrange
            var server = TestEnvironment.Server;
            var kingdom1 = server.CreateRegisteredObject<Kingdom>("kingdom1");
            var kingdom2 = server.CreateRegisteredObject<Kingdom>("kingdom2");

            // Act: another mod's prefix returned false, so Harmony skipped the original but still runs the postfix.
            server.Call(() =>
            {
                MakePeaceActionPatch.Postfix(
                    kingdom1,
                    kingdom2,
                    dailyTributeFrom1To2: 50,
                    dailyTributeDuration: 30,
                    detail: MakePeaceAction.MakePeaceDetail.ByKingdomDecision,
                    __runOriginal: false);
            });

            // Assert
            Assert.Empty(server.NetworkSentMessages.GetMessages<NetworkMakePeace>());
            foreach (EnvironmentInstance client in TestEnvironment.Clients)
            {
                Assert.Empty(client.InternalMessages.GetMessages<MakePeaceChanged>());
            }
        }
    }
}
