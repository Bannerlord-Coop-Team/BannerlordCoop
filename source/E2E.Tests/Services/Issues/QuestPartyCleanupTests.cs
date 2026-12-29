using Autofac;
using E2E.Tests.Services.MapEvents;
using E2E.Tests.Util;
using GameInterface;
using GameInterface.Services.Issues.Framework.Dismissal;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Framework.Registries;
using GameInterface.Services.MapEvents;
using GameInterface.Tests.Services.Issues;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using Xunit.Abstractions;
using Issue = TaleWorlds.CampaignSystem.Issues.LandlordNeedsAccessToVillageCommonsIssueBehavior.LandlordNeedsAccessToVillageCommonsIssue;
using Quest = TaleWorlds.CampaignSystem.Issues.LandlordNeedsAccessToVillageCommonsIssueBehavior.LandlordNeedsAccessToVillageCommonsIssueQuest;

namespace E2E.Tests.Services.Issues;

/// <summary>Checks saved cleanup independently of the dismissed quest and its original session.</summary>
public class QuestPartyCleanupTests : MapEventTestBase
{
    public QuestPartyCleanupTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void DismissDuringAnotherPlayersBattleThenLoadWithQuestsOffRemovesBothSurvivors()
    {
        var scenario = new QuestScenario(TestEnvironment, giver => new Issue(giver));
        var battle = CreateServerMapEvent();
        var troop = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        // Empty parties would be destroyed by vanilla on detach even without the saved cleanup.
        SeedPartyTroopOnAll(battle.AttackerPartyId, troop, 5);
        SeedPartyTroopOnAll(battle.DefenderPartyId, troop, 5);
        JoinServerPartyToSide(battle.MapEventId, scenario.OtherPartyId, BattleSideEnum.Defender);
        var quest = (Quest)scenario.AttachQuest(Server, _ => (Quest)RuntimeHelpers.GetUninitializedObject(typeof(Quest)));

        Server.Call(() =>
        {
            var rival = Server.GetRegisteredObject<MobileParty>(battle.AttackerPartyId);
            var herders = Server.GetRegisteredObject<MobileParty>(battle.DefenderPartyId);
            var mapEvent = Server.GetRegisteredObject<MapEvent>(battle.MapEventId);
            var giver = Server.GetRegisteredObject<Hero>(scenario.NotableId);
            giver.Issue._issueState = IssueBase.IssueState.SolvingWithQuestSolution;
            quest._rivalMobileParty = rival;
            quest._herdersMobileParty = herders;
            var cleanup = Server.Resolve<QuestPartyCleanup>();
            cleanup.Track(rival);
            cleanup.Track(herders);

            Server.Resolve<IIssueDismisser>().Dismiss(giver.Issue);
            Assert.Null(giver.Issue);
            Assert.Null(quest._rivalMobileParty);
            Assert.Null(quest._herdersMobileParty);
            Assert.Same(mapEvent, rival.MapEvent);
            Assert.Same(mapEvent, herders.MapEvent);
            Assert.True(rival.IsActive && herders.IsActive);

            var saved = new CampaignBehaviorDataStore.BehaviorSaveData(true);
            new QuestPartyCleanupBehavior().SyncData(saved);
            cleanup.Dispose();

            // Keep the harness's registered world, but restore the behavior records into a fresh service.
            using var loaded = Server.Container.BeginLifetimeScope(builder =>
            {
                builder.RegisterInstance(TestQuestFeatureFlag.Off).As<IQuestFeatureFlag>();
                builder.RegisterType<QuestTypeRegistry>().As<IQuestTypeRegistry>().SingleInstance();
                builder.RegisterType<QuestPartyCleanup>().SingleInstance();
            });
            ContainerProvider.SetContainer(loaded);
            try
            {
                Assert.Empty(loaded.Resolve<IQuestTypeRegistry>().Descriptors);
                var data = new CampaignBehaviorDataStore.BehaviorSaveData(false) { _records = saved._records };
                new QuestPartyCleanupBehavior().SyncData(data);
                Assert.True(rival.IsActive && herders.IsActive);
                loaded.Resolve<IMapEventLoadCleaner>().CleanUpLoadedMapEvents();

                Assert.True(mapEvent.IsFinalized);
                Assert.False(rival.IsActive);
                Assert.False(herders.IsActive);
            }
            finally
            {
                ContainerProvider.SetContainer(Server.Container);
            }
        }, MapEventDisabledMethods);

        // Finalizing the battle queues a later drain.
        Server.PumpGameThread();
    }
}
