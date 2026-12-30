using Autofac;
using Common.Network.Messages;
using Coop.Api.Messaging;
using E2E.Tests.Services.MapEvents;
using E2E.Tests.Util;
using GameInterface;
using GameInterface.Services.Issues.Framework.Dismissal;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MobileParties.Messages.Lifetime;
using GameInterface.Services.Players;
using HarmonyLib;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using Xunit.Abstractions;
using Extortion = TaleWorlds.CampaignSystem.Issues.ExtortionByDesertersIssueBehavior;
using Issue = TaleWorlds.CampaignSystem.Issues.LandlordNeedsAccessToVillageCommonsIssueBehavior.LandlordNeedsAccessToVillageCommonsIssue;
using Quest = TaleWorlds.CampaignSystem.Issues.LandlordNeedsAccessToVillageCommonsIssueBehavior.LandlordNeedsAccessToVillageCommonsIssueQuest;
using Revolt = TaleWorlds.CampaignSystem.Issues.LesserNobleRevoltIssueBehavior;
using Smuggling = TaleWorlds.CampaignSystem.Issues.SmugglersIssueBehavior;

namespace E2E.Tests.Services.Issues;

/// <summary>Checks saved cleanup independently of the dismissed quest and its original session.</summary>
public class QuestPartyCleanupTests : MapEventTestBase
{
    public QuestPartyCleanupTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData(typeof(Extortion.ExtortionByDesertersIssueQuest))]
    [InlineData(typeof(Smuggling.SmugglersIssueQuest))]
    [InlineData(typeof(Revolt.LesserNobleRevoltIssueQuest))]
    public void DisconnectingTheOwnerLeavesAnotherPlayersBattleIntactUntilItEnds(Type questType)
    {
        var scenario = new QuestScenario(TestEnvironment, giver =>
        {
            if (questType == typeof(Extortion.ExtortionByDesertersIssueQuest))
                return new Extortion.ExtortionByDesertersIssue(giver);
            if (questType == typeof(Smuggling.SmugglersIssueQuest))
                return new Smuggling.SmugglersIssue(giver, default);
            giver.Culture._maleNameList = new MBList<TextObject> { new TextObject("Chaghan") };
            return new Revolt.LesserNobleRevoltIssue(giver);
        });
        var battle = CreateServerMapEvent();
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        SeedPartyTroopOnAll(battle.AttackerPartyId, troopId, 5);
        SeedPartyTroopOnAll(battle.DefenderPartyId, troopId, 7);
        JoinServerPartyToSide(battle.MapEventId, scenario.OtherPartyId, BattleSideEnum.Defender);
        var quest = scenario.AttachQuest(Server, giver =>
        {
            var mirror = (QuestBase)RuntimeHelpers.GetUninitializedObject(questType);
            mirror.QuestGiver = giver;
            return mirror;
        });

        MobileParty attacker = null!;
        MobileParty defender = null!;
        Server.Call(() =>
        {
            attacker = Server.GetRegisteredObject<MobileParty>(battle.AttackerPartyId);
            defender = Server.GetRegisteredObject<MobileParty>(battle.DefenderPartyId);
            var giver = Server.GetRegisteredObject<Hero>(scenario.NotableId);
            giver.Issue._issueState = IssueBase.IssueState.SolvingWithQuestSolution;
            Assert.True(Server.Resolve<IIssueOwnershipRegistry>().TrySetOwner(
                scenario.NotableId, QuestScenario.IssueId, QuestScenario.ControllerA));
            attacker.SetPartyUsedByQuest(true);
            switch (quest)
            {
                case Extortion.ExtortionByDesertersIssueQuest extortion:
                    extortion._deserterMobileParty = attacker;
                    extortion._defenderMobileParty = defender;
                    defender.SetPartyUsedByQuest(true);
                    break;
                case Smuggling.SmugglersIssueQuest smugglers:
                    smugglers._smugglerParty = attacker;
                    break;
                case Revolt.LesserNobleRevoltIssueQuest revolt:
                    revolt._lesserNobleParty = attacker;
                    break;
            }

            Server.Resolve<IPlayerManager>().ClearPeer(scenario.ClientA.NetPeer);
            Server.Resolve<IMessageBroker>().Publish(this, new PlayerDisconnected(scenario.ClientA.NetPeer, default));
        // The mirror has the battle parties but no journal entries or settlements for its title.
        }, new[] { AccessTools.Method(typeof(IssueJournalCloser), nameof(IssueJournalCloser.CancelOwnerJournal)) });

        Server.PumpGameThread();
        Server.Call(() =>
        {
            var fight = Server.GetRegisteredObject<MapEvent>(battle.MapEventId);
            var other = Server.GetRegisteredObject<MobileParty>(scenario.OtherPartyId);
            var troop = Server.GetRegisteredObject<CharacterObject>(troopId);
            Assert.Null(Server.GetRegisteredObject<Hero>(scenario.NotableId).Issue);
            Assert.False(fight.IsFinalized);
            Assert.Same(fight, other.MapEvent);
            Assert.Same(fight, attacker.MapEvent);
            Assert.Same(fight, defender.MapEvent);
            Assert.True(attacker.IsActive && defender.IsActive);
            Assert.Equal(5, attacker.MemberRoster.GetTroopCount(troop));
            Assert.Equal(7, defender.MemberRoster.GetTroopCount(troop));
            Assert.True(attacker.IsCurrentlyUsedByAQuest);
            Assert.True(fight.ContainsPlayerParty());

            fight.FinalizeEvent();
            Assert.True(fight.IsFinalized);
        }, MapEventDisabledMethods);

        Server.PumpGameThread();
        Assert.Equal(IssueOutcome.QuestCancel, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        var removals = Server.InternalMessages.GetMessages<DestroyPartyApplied>();
        Assert.Single(removals, message => message.DefeatedParty == attacker);
        Assert.False(attacker.IsActive);
        if (quest is Extortion.ExtortionByDesertersIssueQuest)
        {
            Assert.Single(removals, message => message.DefeatedParty == defender);
            Assert.False(defender.IsActive);
        }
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
