using Autofac;
using E2E.Tests.Services.MapEvents;
using E2E.Tests.Util;
using GameInterface;
using GameInterface.Services.Issues.Framework.Dismissal;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Quests.RivalGangMovingIn;
using GameInterface.Services.MapEvents;
using HarmonyLib;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using Xunit.Abstractions;
using GangIssue = SandBox.Issues.RivalGangMovingInIssueBehavior.RivalGangMovingInIssue;
using GangQuest = SandBox.Issues.RivalGangMovingInIssueBehavior.RivalGangMovingInIssueQuest;
using Issue = TaleWorlds.CampaignSystem.Issues.LandlordNeedsAccessToVillageCommonsIssueBehavior.LandlordNeedsAccessToVillageCommonsIssue;
using Quest = TaleWorlds.CampaignSystem.Issues.LandlordNeedsAccessToVillageCommonsIssueBehavior.LandlordNeedsAccessToVillageCommonsIssueQuest;

namespace E2E.Tests.Services.Issues;

/// <summary>Checks saved cleanup independently of the dismissed quest and its original session.</summary>
public class QuestPartyCleanupTests : MapEventTestBase
{
    public QuestPartyCleanupTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BothHenchmenAreRemovedEvenIfOneGangIsAlreadyGone(bool restart)
    {
        var leaderId = TestEnvironment.CreateRegisteredObject<Hero>();
        var scenario = new QuestScenario(TestEnvironment, (instance, giver) =>
            new GangIssue(giver, instance.GetRegisteredObject<Hero>(leaderId)));
        var quest = (GangQuest)scenario.AttachQuest(Server,
            _ => (GangQuest)RuntimeHelpers.GetUninitializedObject(typeof(GangQuest)));
        var disabled = MapEventDisabledMethods
            .Append(AccessTools.Method(typeof(KillCharacterAction), nameof(KillCharacterAction.CreateObituary)))
            .ToList();

        Server.Call(() =>
        {
            var giver = Server.GetRegisteredObject<Hero>(scenario.NotableId);
            giver.Issue._issueState = IssueBase.IssueState.SolvingWithQuestSolution;
            var owner = Server.GetRegisteredObject<Hero>(scenario.OwnerHeroId);
            var rival = GameObjectCreator.CreateInitializedObject<Hero>();
            var ally = GameObjectCreator.CreateInitializedObject<Hero>();
            // Like the quest's special heroes, neither henchman belongs to a clan.
            rival._clan = null;
            ally._clan = null;
            quest._rivalGangLeaderHenchmanHero = rival;
            quest._allyGangLeaderHenchmanHero = ally;
            quest._rivalGangLeaderParty = GameObjectCreator.CreateInitializedObject<MobileParty>();
            quest._allyGangLeaderParty = GameObjectCreator.CreateInitializedObject<MobileParty>();
            quest._rivalGangLeaderParty.MemberRoster.AddToCounts(rival.CharacterObject, 1);
            quest._allyGangLeaderParty.MemberRoster.AddToCounts(ally.CharacterObject, 1);
            var service = Assert.IsType<RivalGangBattleService>(Server.Resolve<IRivalGangBattleService>());
            service.TrackFight(quest, owner, owner.PartyBelongedTo, battle: null);

            DestroyPartyAction.Apply(null, quest._rivalGangLeaderParty);
            Assert.False(quest._rivalGangLeaderParty.IsActive);
            Assert.True(rival.IsAlive && ally.IsAlive);
            if (restart)
            {
                var saved = new CampaignBehaviorDataStore.BehaviorSaveData(true);
                var behavior = new QuestPartyCleanupBehavior();
                behavior.SyncData(saved);
                behavior.SyncData(new CampaignBehaviorDataStore.BehaviorSaveData(false) { _records = saved._records });
                Server.Resolve<IQuestPartyCleanup>().RemoveLoadedParties();
            }
            else
            {
                Server.Resolve<IIssueDismisser>().Dismiss(giver.Issue);
            }

            Assert.True(rival.IsDead);
            Assert.True(ally.IsDead);
            Assert.True(owner.IsAlive);
            Assert.True(Server.GetRegisteredObject<Hero>(leaderId).IsAlive);
        }, disabled);
    }

    [Fact]
    public void PartiesOfADismissedQuestInAnotherPlayersBattleAreRemovedAfterALoad()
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
                builder.RegisterType<QuestPartyCleanup>().As<IQuestPartyCleanup>().SingleInstance();
            });
            ContainerProvider.SetContainer(loaded);
            try
            {
                var data = new CampaignBehaviorDataStore.BehaviorSaveData(false) { _records = saved._records };
                new QuestPartyCleanupBehavior().SyncData(data);
                Assert.True(rival.IsActive && herders.IsActive);
                loaded.Resolve<IMapEventLoadCleaner>().CleanUpLoadedMapEvents();
                loaded.Resolve<IQuestPartyCleanup>().RemoveLoadedParties();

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
