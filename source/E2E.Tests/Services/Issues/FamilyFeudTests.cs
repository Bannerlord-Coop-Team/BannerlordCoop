using Autofac;
using Common.Messaging;
using Common.Util;
using Coop.Api.Messaging;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Services.GameState.Messages;
using GameInterface.Services.Issues.Framework.Dismissal;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Framework.Registries;
using GameInterface.Services.Issues.Quests.FamilyFeud;
using GameInterface.Services.ObjectManager;
using GameInterface.Tests.Services.Issues;
using HarmonyLib;
using Helpers;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;
using Xunit.Abstractions;
using Issue = SandBox.Issues.FamilyFeudIssueBehavior.FamilyFeudIssue;
using Quest = SandBox.Issues.FamilyFeudIssueBehavior.FamilyFeudIssueQuest;

namespace E2E.Tests.Services.Issues;

/// <summary>Exercise creation on different registries and removal before the disabled quest purge drops the mirror.</summary>
public sealed class FamilyFeudTests : IDisposable
{
    private readonly E2ETestEnvironment environment;
    private readonly QuestScenario scenario;
    private readonly string notableId;
    private readonly string villageId;
    private readonly string counterId;

    public FamilyFeudTests(ITestOutputHelper output)
    {
        environment = new E2ETestEnvironment(output);
        notableId = environment.CreateRegisteredObject<Hero>();
        villageId = environment.CreateRegisteredObject<Settlement>();
        counterId = environment.CreateRegisteredObject<Hero>();
        byte[] captured = null!;
        scenario = new QuestScenario(environment, (EnvironmentInstance instance, Hero giver) =>
        {
            Assert.True(instance.Resolve<IQuestTypeRegistry>().TryGet(typeof(Issue), out var descriptor));
            var strategy = descriptor.CreationCaptureStrategy;
            if (instance == environment.Server)
            {
                var issue = new Issue(giver, instance.GetRegisteredObject<Hero>(notableId),
                    instance.GetRegisteredObject<Settlement>(villageId))
                {
                    CounterOfferHero = instance.GetRegisteredObject<Hero>(counterId)
                };
                captured = strategy.Capture(issue);
                return issue;
            }

            var mirror = (Issue)strategy.CreateIssue(giver, captured);
            strategy.ApplyAfterCreation(mirror, captured);
            return mirror;
        });
    }

    public void Dispose() => environment.Dispose();

    [Fact]
    public void TheServerChoosesBothNotablesAndTheVillage()
    {
        foreach (var client in environment.Clients)
        {
            client.Call(() =>
            {
                var issue = Assert.IsType<Issue>(client.GetRegisteredObject<Hero>(scenario.NotableId).Issue);
                Assert.Same(client.GetRegisteredObject<Hero>(notableId), issue._targetNotable);
                Assert.Same(client.GetRegisteredObject<Settlement>(villageId), issue._targetVillage);
                Assert.Same(client.GetRegisteredObject<Hero>(counterId), issue.CounterOfferHero);
            });
        }
    }

    [Theory]
    [InlineData(false, IssueOutcome.QuestSuccess, 1250, 60f, 1000f)]
    [InlineData(true, IssueOutcome.QuestFail, 0, 45f, 995f)]
    public void TheOwnerReportsTheFightOnceAndBothClientsSeeTheTownChange(
        bool knockedOut, IssueOutcome outcome, int reward, float security, float prosperity)
    {
        var server = scenario.Server;
        var owner = scenario.ClientA;
        var culpritId = environment.CreateRegisteredObject<Hero>();
        var townId = environment.CreateRegisteredObject<Town>();
        var boundId = environment.CreateRegisteredObject<Settlement>();
        var giverVillageId = environment.CreateRegisteredObject<Village>();
        var settlementId = environment.CreateRegisteredObject<Settlement>();
        foreach (var instance in new[] { server, owner, scenario.ClientB })
        {
            instance.Call(() =>
            {
                using var allowed = new AllowedThread();
                var giver = instance.GetRegisteredObject<Hero>(scenario.NotableId);
                var town = instance.GetRegisteredObject<Town>(townId);
                var bound = instance.GetRegisteredObject<Settlement>(boundId);
                bound.SetSettlementComponent(town);
                town.Security = 50f;
                town.Prosperity = 1000f;
                var village = instance.GetRegisteredObject<Village>(giverVillageId);
                var settlement = instance.GetRegisteredObject<Settlement>(settlementId);
                settlement.SetSettlementComponent(village);
                village.Bound = bound;
                giver.StayingInSettlement = settlement;
                giver.Issue._issueState = IssueBase.IssueState.SolvingWithQuestSolution;
                Assert.True(instance.Resolve<IIssueOwnershipRegistry>().TrySetOwner(
                    scenario.NotableId, QuestScenario.IssueId, QuestScenario.ControllerA));
                if (instance == scenario.ClientB) return;

                // The native constructor requires settlement cultures, equipment and conversation assets.
                var quest = (Quest)RuntimeHelpers.GetUninitializedObject(typeof(Quest));
                quest.StringId = "family_feud";
                quest.QuestGiver = giver;
                quest._targetNotable = instance.GetRegisteredObject<Hero>(notableId);
                quest._culprit = instance.GetRegisteredObject<Hero>(culpritId);
                quest._culpritJoinedPlayerParty = true;
                quest._rewardGold = 1250;
                quest._taskList = new MBList<QuestTaskBase>();
                AccessTools.Field(typeof(QuestBase), nameof(QuestBase._journalEntries)).SetValue(quest, new MBList<JournalLog>());
                giver.Issue.IssueQuest = quest;
                giver.Issue.IsTriedToSolveBefore = true;
                if (instance != owner) return;
                Campaign.Current.VisualTrackerManager ??= new VisualTrackerManager();
                quest.StartQuest();
            });
        }

        using var effects = new MethodCallRecorder(Priority.First,
            AccessTools.Method(typeof(StringHelpers), nameof(StringHelpers.SetCharacterProperties)),
            AccessTools.Method(typeof(GainRenownAction), nameof(GainRenownAction.ApplyInternal)),
            AccessTools.Method(typeof(ChangeRelationAction), nameof(ChangeRelationAction.ApplyPlayerRelation)),
            AccessTools.Method(typeof(KillCharacterAction), nameof(KillCharacterAction.ApplyByRemove)));
        var player = server.GetRegisteredObject<Hero>(scenario.OwnerHeroId);
        var observer = server.GetRegisteredObject<Hero>(scenario.OtherHeroId);
        var gold = player.Gold;
        var otherGold = observer.Gold;
        var localQuest = (Quest)scenario.QuestOf(owner);
        owner.Call(() =>
        {
            if (knockedOut)
            {
                // No main agent in the test mission. The owner's knockout takes priority over a knockdown.
                localQuest._checkForMissionEvents = true;
                localQuest._isNotableKnockedDownInMissionFight = true;
                localQuest.OnMissionEnd(null!);
            }
            else
            {
                // The culprit won while the player watched. The server has no Agent.Main either.
                owner.Resolve<IOutcomeDispatcher>().BeforeQuestBranch(localQuest,
                    (byte)(FamilyFeudBranch.Betrayed | FamilyFeudBranch.NotableKnockedDown));
            }
        });
        var request = Assert.Single(owner.NetworkSentMessages.GetMessages<RequestQuestBranch>());
        server.SimulateMessage(owner.NetPeer, request);
        environment.FlushCoalescer();

        Assert.Equal(outcome, Assert.Single(server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        Assert.Equal(gold + reward, player.Gold);
        Assert.Equal(otherGold, observer.Gold);
        foreach (var instance in new[] { server, owner, scenario.ClientB })
        {
            var town = instance.GetRegisteredObject<Town>(townId);
            Assert.Equal(security, town.Security);
            Assert.Equal(prosperity, town.Prosperity);
        }
        Assert.True(localQuest.IsFinalized);
    }

    [Fact]
    public void LoadingWithQuestsOffRemovesTheSavedCompanionBeforeThePurgeDetachesTheQuest()
    {
        var server = scenario.Server;
        var clanId = environment.CreateRegisteredObject<Clan>();
        server.Call(() =>
        {
            var giver = server.GetRegisteredObject<Hero>(scenario.NotableId);
            var culprit = HeroCreator.CreateSpecialHero(giver.Template);
            var party = server.GetRegisteredObject<MobileParty>(scenario.OwnerPartyId);
            var clan = server.GetRegisteredObject<Clan>(clanId);
            var quest = (Quest)RuntimeHelpers.GetUninitializedObject(typeof(Quest));
            using (new AllowedThread())
            {
                culprit.Occupation = Occupation.Wanderer;
                culprit.ChangeState(Hero.CharacterStates.Active);
                culprit.CompanionOf = clan;
                party.MemberRoster.AddToCounts(culprit.CharacterObject, 1);
                quest.QuestGiver = giver;
                quest._culprit = culprit;
                quest._culpritJoinedPlayerParty = true;
                giver.Issue._issueState = IssueBase.IssueState.SolvingWithQuestSolution;
                giver.Issue.IssueQuest = quest;
            }

            // Only the restarted registry and purger should receive CampaignReady in this test.
            var builder = new ContainerBuilder();
            builder.RegisterInstance(TestQuestFeatureFlag.Off).As<IQuestFeatureFlag>();
            builder.RegisterType<MessageBroker>().As<IMessageBroker>().SingleInstance();
            builder.RegisterInstance(server.ObjectManager).As<IObjectManager>().ExternallyOwned();
            builder.RegisterInstance(server.Resolve<IIssueDismisser>()).ExternallyOwned();
            builder.RegisterType<FamilyFeudCreationCaptureStrategy>();
            builder.RegisterType<FamilyFeudQuestSolutionAcceptStrategy>().SingleInstance();
            builder.RegisterType<FamilyFeudAlternativeSolutionAcceptStrategy>();
            builder.RegisterType<FamilyFeudFinalizationProofStrategy>();
            builder.RegisterType<FamilyFeudDescriptor>().As<IQuestTypeDescriptor>();
            builder.RegisterType<QuestTypeRegistry>().As<IQuestTypeRegistry>();
            builder.RegisterType<UnregisteredIssuePurger>().SingleInstance().AutoActivate();
            using var restarted = builder.Build();
            restarted.Resolve<IMessageBroker>().Publish(this, new CampaignReady());

            Assert.Null(giver.Issue);
            Assert.True(culprit.IsDead);
            Assert.Null(culprit.CompanionOf);
            Assert.DoesNotContain(culprit, clan.Companions);
            Assert.False(party.MemberRoster.Contains(culprit.CharacterObject));
        }, new[] { AccessTools.Method(typeof(KillCharacterAction), nameof(KillCharacterAction.CreateObituary)) });
    }
}
