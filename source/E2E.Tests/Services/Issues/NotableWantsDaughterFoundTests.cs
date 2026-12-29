using Autofac;
using Common.Messaging;
using Common.Util;
using Coop.Api.Messaging;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Services.GameState.Messages;
using GameInterface.Services.Issues.Framework.AcceptCoordination;
using GameInterface.Services.Issues.Framework.Dismissal;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Framework.Registries;
using GameInterface.Services.Issues.Quests.NotableWantsDaughterFound;
using GameInterface.Tests.Services.Issues;
using HarmonyLib;
using Helpers;
using Moq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Encyclopedia;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Settlements;
using Xunit.Abstractions;
using Issue = SandBox.Issues.NotableWantsDaughterFoundIssueBehavior.NotableWantsDaughterFoundIssue;
using Quest = SandBox.Issues.NotableWantsDaughterFoundIssueBehavior.NotableWantsDaughterFoundIssueQuest;

namespace E2E.Tests.Services.Issues;

/// <summary>Use different village rolls on the two machines and real server-created heroes.</summary>
public sealed class NotableWantsDaughterFoundTests : IDisposable
{
    private readonly E2ETestEnvironment environment;
    private readonly QuestScenario scenario;
    private readonly Harmony templates = new($"daughter-templates-{Guid.NewGuid()}");
    private readonly MethodCallRecorder presentation;
    private readonly StubIssuePreconditions preconditions = new(typeof(Issue));
    private readonly string townId;
    private readonly string targetId;

    public NotableWantsDaughterFoundTests(ITestOutputHelper output)
    {
        environment = new E2ETestEnvironment(output);
        var boundId = environment.CreateRegisteredObject<Settlement>();
        townId = environment.CreateRegisteredObject<Town>();
        var home = environment.CreateRegisteredObject<Settlement>();
        targetId = environment.CreateRegisteredObject<Settlement>();
        var other = environment.CreateRegisteredObject<Settlement>();
        var villages = new[] { home, targetId, other };
        var components = villages.Select(_ => environment.CreateRegisteredObject<Village>()).ToArray();

        scenario = new QuestScenario(environment, (EnvironmentInstance instance, Hero giver) =>
        {
            Campaign.Current.EncyclopediaManager ??= new EncyclopediaManager();
            Campaign.Current.EncyclopediaManager.CreateEncyclopediaPages();
            var bound = instance.GetRegisteredObject<Settlement>(boundId);
            var town = instance.GetRegisteredObject<Town>(townId);
            bound.SetSettlementComponent(town);
            town.Security = 50f;
            town.Prosperity = 1000f;
            for (var i = 0; i < villages.Length; i++)
            {
                var village = instance.GetRegisteredObject<Village>(components[i]);
                instance.GetRegisteredObject<Settlement>(villages[i]).SetSettlementComponent(village);
                if (i == 0 || i == (instance == environment.Server ? 1 : 2)) village.Bound = bound;
            }
            town._ownerClan = giver.Clan;
            giver.Clan = null;
            giver.StayingInSettlement = instance.GetRegisteredObject<Settlement>(home);
            giver.Occupation = Occupation.RuralNotable;
            return new Issue(giver);
        });

        // The test campaign has no wanderer or bandit templates, dialogue assets or obituaries.
        var useTemplate = new HarmonyMethod(typeof(NotableWantsDaughterFoundTests), nameof(UseGiverTemplate));
        templates.Patch(AccessTools.Method(typeof(CharacterHelper), nameof(CharacterHelper.GetRandomCompanionTemplateWithPredicate)), prefix: useTemplate);
        templates.Patch(AccessTools.Method(typeof(Quest), nameof(Quest.GetRogueCharacterBasedOnCulture)), prefix: useTemplate);
        presentation = new MethodCallRecorder(Priority.First,
            AccessTools.Method(typeof(Quest), nameof(Quest.SetDialogs)),
            AccessTools.Method(typeof(StringHelpers), nameof(StringHelpers.SetCharacterProperties)),
            AccessTools.Method(typeof(KillCharacterAction), nameof(KillCharacterAction.CreateObituary)),
            AccessTools.Method(typeof(GainRenownAction), nameof(GainRenownAction.ApplyInternal)));
    }

    private static bool UseGiverTemplate(ref CharacterObject __result)
    {
        __result = Campaign.Current.IssueManager.Issues.Values.OfType<Issue>().Single().IssueOwner.Template;
        return false;
    }

    public void Dispose()
    {
        presentation.Dispose();
        templates.UnpatchAll(templates.Id);
        environment.Dispose();
        preconditions.Dispose();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MissionEndUsesTheServersPairAndAppliesOneOutcomeToAllThreeMachines(bool persuaded)
    {
        var server = scenario.Server;
        var owner = scenario.ClientA;
        scenario.Accept(owner);
        environment.FlushCoalescer();
        var accepted = Assert.Single(server.NetworkSentMessages.GetMessages<NetworkQuestSolutionAccepted>(),
            message => message.CreatedHeroIds != null);
        var local = Assert.IsType<Quest>(scenario.QuestOf(owner));
        var mirror = Assert.IsType<Quest>(scenario.QuestOf(server));
        foreach (var instance in new[] { server, owner, scenario.ClientB })
        {
            instance.Call(() =>
            {
                var giver = instance.GetRegisteredObject<Hero>(scenario.NotableId);
                var daughter = instance.GetRegisteredObject<Hero>(accepted.CreatedHeroIds[0]);
                var rogue = instance.GetRegisteredObject<Hero>(accepted.CreatedHeroIds[1]);
                Assert.Same(daughter, Assert.Single(giver.Children, child => child == daughter));
                Assert.True(daughter.HiddenInEncyclopedia);
                Assert.True(rogue.HiddenInEncyclopedia);
                if (instance == scenario.ClientB)
                {
                    Assert.Null(giver.Issue.IssueQuest);
                    return;
                }
                var quest = Assert.IsType<Quest>(giver.Issue.IssueQuest);
                Assert.Same(daughter, quest._daughterHero);
                Assert.Same(rogue, quest._rogueHero);
                Assert.Same(instance.GetRegisteredObject<Settlement>(targetId).Village, quest._targetVillage);
            });
        }

        var player = server.GetRegisteredObject<Hero>(scenario.OwnerHeroId);
        var before = player.Gold;
        owner.Call(() =>
        {
            using (new AllowedThread()) local.StartQuest();
            local._isQuestTargetMission = true;
            if (persuaded) local._isDaughterPersuaded = true;
            else local.PlayerAcceptedDaughtersEscape();
            local.OnMissionEnded(null!);
        });
        var request = Assert.Single(owner.NetworkSentMessages.GetMessages<RequestQuestBranch>());
        server.SimulateMessage(owner.NetPeer, request);
        environment.FlushCoalescer();

        Assert.Equal(persuaded ? IssueOutcome.QuestSuccess : IssueOutcome.QuestFail,
            Assert.Single(server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        Assert.True(mirror.IsFinalized);
        Assert.True(local.IsFinalized);
        Assert.Equal(before + (persuaded ? mirror.RewardGold : 0), player.Gold);
        Assert.Single(local.JournalEntries, entry => entry.LogText.GetID() == (persuaded ? "asVE53ac" : "ak2EMWWR"));
        foreach (var instance in new[] { server, owner, scenario.ClientB })
        {
            instance.Call(() =>
            {
                Assert.Null(instance.GetRegisteredObject<Hero>(scenario.NotableId).Issue);
                var town = instance.GetRegisteredObject<Town>(townId);
                Assert.Equal(persuaded ? 60f : 45f, town.Security);
                Assert.Equal(persuaded ? 1000f : 995f, town.Prosperity);
                Assert.All(accepted.CreatedHeroIds, id => Assert.True(instance.GetRegisteredObject<Hero>(id).IsDead));
            });
        }
    }

    [Fact]
    public void LoadingWithQuestsOffRemovesBothSavedHeroesBeforeThePurgerDetachesTheQuest()
    {
        scenario.Accept(scenario.ClientA);
        var server = scenario.Server;
        var search = Assert.IsType<Quest>(scenario.QuestOf(server));
        server.Call(() =>
        {
            // Quest patches are still installed in this process. Observe the pair before IssueFinalized can help.
            var removedBeforeDismissal = false;
            var dismisser = new Mock<IIssueDismisser>();
            dismisser.Setup(d => d.Dismiss(It.IsAny<IssueBase>())).Callback<IssueBase>(issue =>
            {
                removedBeforeDismissal = search._daughterHero.IsDead && search._rogueHero.IsDead;
                server.Resolve<IIssueDismisser>().Dismiss(issue);
            });

            // Isolate startup from unrelated CampaignReady handlers that need the engine.
            using var restart = server.Container.BeginLifetimeScope(builder =>
            {
                builder.RegisterType<MessageBroker>().As<IMessageBroker>().SingleInstance();
                builder.RegisterInstance(TestQuestFeatureFlag.Off).As<IQuestFeatureFlag>();
                builder.RegisterInstance(dismisser.Object).As<IIssueDismisser>();
                builder.RegisterType<NotableWantsDaughterFoundDescriptor>().As<IQuestTypeDescriptor>();
                builder.RegisterType<QuestTypeRegistry>().As<IQuestTypeRegistry>();
                builder.RegisterType<UnregisteredIssuePurger>().AutoActivate();
            });

            restart.Resolve<IMessageBroker>().Publish(this, new CampaignReady());

            Assert.True(removedBeforeDismissal);
            Assert.Null(search.QuestGiver.Issue);
        });
    }
}
