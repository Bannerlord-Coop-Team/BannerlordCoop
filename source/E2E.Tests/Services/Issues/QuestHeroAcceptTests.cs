using Autofac;
using Common;
using Common.Network.Messages;
using Common.Util;
using Coop.Api.Messaging;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using GameInterface.Services.Issues.Framework.AcceptCoordination;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Players;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Conversation;
using TaleWorlds.CampaignSystem.Encyclopedia;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.Core;
using TaleWorlds.Localization;
using Xunit.Abstractions;
using BaseIssue = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsToOffloadStolenGoodsIssueBehavior.GangLeaderNeedsToOffloadStolenGoodsIssue;

namespace E2E.Tests.Services.Issues;

/// <summary>Exercises the real hero factory, registry and dialogue across a delayed accept.</summary>
public sealed class QuestHeroAcceptTests : IDisposable
{
    // The test campaign has no encyclopedia data for obituaries.
    private static readonly System.Reflection.MethodBase[] Obituary =
        { AccessTools.Method(typeof(KillCharacterAction), nameof(KillCharacterAction.CreateObituary)) };

    private readonly StubIssuePreconditions preconditions = new(typeof(BaseIssue));
    private readonly E2ETestEnvironment environment;
    private readonly QuestScenario scenario;

    public QuestHeroAcceptTests(ITestOutputHelper output)
    {
        environment = new E2ETestEnvironment(output, configureDependencies: builder =>
            builder.RegisterType<Descriptor>().As<IQuestTypeDescriptor>());
        scenario = new QuestScenario(environment, giver => new HeroIssue(giver));
    }

    public void Dispose()
    {
        environment.Dispose();
        preconditions.Dispose();
    }

    [Fact]
    public void OnlyTheWinnerAnswersTheOfferWithTheTwoRegisteredHeroesAndDisconnectRemovesThem()
    {
        var server = scenario.Server;
        var owner = scenario.ClientA;
        var other = scenario.ClientB;
        var router = server.Resolve<TestNetworkRouter>();
        router.PauseLink(server.NetPeer, owner.NetPeer);
        router.PauseLink(server.NetPeer, other.NetPeer);
        ChooseQuest(owner);
        ChooseQuest(other);
        var quest = Assert.IsType<HeroQuest>(scenario.QuestOf(server));
        owner.Call(() =>
        {
            Assert.False(Campaign.Current.ConversationManager.IsConversationFlowActive);
            Assert.Null(owner.GetRegisteredObject<Hero>(scenario.NotableId).Issue.IssueQuest);
        });

        router.ResumeLink(server.NetPeer, owner.NetPeer);
        router.ResumeLink(server.NetPeer, other.NetPeer);
        environment.FlushCoalescer();

        var accepted = Assert.Single(server.NetworkSentMessages.GetMessages<NetworkQuestSolutionAccepted>(),
            message => message.CreatedHeroIds != null);
        Assert.Single(server.NetworkSentMessages.GetMessages<NetworkQuestSolutionAcceptRejected>());
        Assert.Equal(2, accepted.CreatedHeroIds.Length);
        var local = Assert.IsType<HeroQuest>(scenario.QuestOf(owner));
        owner.Call(() =>
        {
            Assert.Same(local, Assert.Single(Campaign.Current.QuestManager.Quests));
            Assert.Equal(42, local.RollAtStart);
            for (var i = 0; i < quest.Heroes.Length; i++)
            {
                Assert.True(server.ObjectManager.TryGetId(quest.Heroes[i], out var id));
                Assert.Same(owner.GetRegisteredObject<Hero>(id), local.Heroes[i]);
            }
            Campaign.Current.ConversationManager.EndConversation();
        });
        other.Call(() =>
        {
            Assert.False(Campaign.Current.ConversationManager.IsConversationInProgress);
            var issue = other.GetRegisteredObject<Hero>(scenario.NotableId).Issue;
            Assert.True(issue.IsSolvingWithQuest);
            Assert.Null(issue.IssueQuest);
        });

        server.Call(() =>
        {
            server.Resolve<IPlayerManager>().ClearPeer(owner.NetPeer);
            server.Resolve<IMessageBroker>().Publish(this, new PlayerDisconnected(owner.NetPeer, default));
            Assert.True(quest.FinalizedBeforeRemoval);
            Assert.All(quest.Heroes, hero => Assert.True(hero.IsDead));
        }, Obituary);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClosingOrTimingOutBeforeTheReplyCancelsOnceWithoutStartingTheQuest(bool timeOut)
    {
        var server = scenario.Server;
        var owner = scenario.ClientA;
        var issue = (HeroIssue)owner.GetRegisteredObject<Hero>(scenario.NotableId).Issue;
        var router = server.Resolve<TestNetworkRouter>();
        router.PauseLink(server.NetPeer, owner.NetPeer);

        var coordinator = Assert.IsType<QuestHeroAcceptCoordinator>(owner.Resolve<IQuestHeroAcceptCoordinator>());
        Action expire = null!;
        TimeSpan delay = default;
        coordinator.Schedule = (after, callback) => (delay, expire) = (after, callback);
        ChooseQuest(owner);
        var serverQuest = scenario.QuestOf(server);
        Assert.Equal(TimeSpan.FromSeconds(15), delay);
        owner.Call(() =>
        {
            if (timeOut) expire();
            else Campaign.Current.ConversationManager.EndConversation();
            Assert.False(Campaign.Current.ConversationManager.IsConversationInProgress);
        });
        ChooseQuest(owner, reopen: true);
        Assert.Single(owner.NetworkSentMessages.GetMessages<RequestQuestSolutionAccept>());
        owner.Call(() => Assert.False(Campaign.Current.ConversationManager.IsConversationInProgress));

        router.ResumeLink(server.NetPeer, owner.NetPeer);
        environment.FlushCoalescer();
        router.DrainReady();

        var cancel = Assert.Single(owner.NetworkSentMessages.GetMessages<RequestQuestOutcome>());
        Assert.Equal(IssueOutcome.QuestCancel, cancel.Outcome);
        Assert.True(serverQuest.IsFinalized);
        Assert.Null(issue.FirstHero);
        Assert.Null(owner.GetRegisteredObject<Hero>(scenario.NotableId).Issue);
    }

    [Fact]
    public void ThrowingBetweenHeroCreationsRemovesTheFirstAndReopensTheOffer()
    {
        var server = scenario.Server;
        var issue = (HeroIssue)server.GetRegisteredObject<Hero>(scenario.NotableId).Issue;
        issue.FailAfterFirstHero = true;
        var due = issue.IssueDueTime;

        scenario.Accept(scenario.ClientA, Obituary);

        Assert.Single(server.NetworkSentMessages.GetMessages<NetworkQuestSolutionAcceptRejected>());
        Assert.NotNull(issue.FirstHero);
        Assert.True(issue.FirstHero.IsDead);
        Assert.True(issue.IsOngoingWithoutQuest);
        Assert.Equal(due, issue.IssueDueTime);
        Assert.Null(issue.IssueQuest);
        Assert.Null(scenario.ClientA.GetRegisteredObject<Hero>(scenario.NotableId).Issue.IssueQuest);
    }

    private void ChooseQuest(EnvironmentInstance client, bool reopen = false)
    {
        client.Call(() =>
        {
            Campaign.Current.EncyclopediaManager ??= new EncyclopediaManager();
            Campaign.Current.EncyclopediaManager.CreateEncyclopediaPages();
            var character = ObjectHelper.SkipConstructor<CharacterObject>();
            character.HeroObject = client.GetRegisteredObject<Hero>(scenario.NotableId);
            var conversation = Campaign.Current.ConversationManager;
            conversation.SetupAndStartMapConversation(null, new MapConversationAgent(character),
                new MapConversationAgent(CharacterObject.PlayerCharacter));
            if (!reopen)
                conversation.AddDialogLine(new ConversationSentence("accept", new TextObject("accept"), "test_offer",
                    "issue_classic_quest_start", null, null,
                    () => Campaign.Current.IssueManager.StartIssueQuest(Hero.OneToOneConversationHero), flags: 1u));
            conversation.ActiveToken = conversation.GetStateIndex("test_offer");
            conversation.GetPlayerSentenceOptions();
            conversation.DoOption(0);
        }, new[] { AccessTools.Method(typeof(ConversationManager), nameof(ConversationManager.StartNew)) });
    }

    /// <summary>Uses the scenario giver's initialized character as the special hero template.</summary>
    private sealed class HeroIssue : BaseIssue
    {
        public bool FailAfterFirstHero;
        public Hero? FirstHero;

        public HeroIssue(Hero giver) : base(giver, null) { }

        public override QuestBase GenerateIssueQuest(string questId) => new HeroQuest(questId, this);
    }

    /// <summary>The offer reads the constructor's heroes and starts only when its consequence runs.</summary>
    private sealed class HeroQuest : UnstartedQuest
    {
        public readonly Hero[] Heroes;
        public bool FinalizedBeforeRemoval;
        public int Roll;
        public int RollAtStart;

        public HeroQuest(string id, HeroIssue issue) : base(id, issue.IssueOwner)
        {
            var first = HeroCreator.CreateSpecialHero(QuestGiver.Template);
            issue.FirstHero = first;
            if (issue.FailAfterFirstHero) throw new InvalidOperationException("second hero unavailable");
            Heroes = new[] { first, HeroCreator.CreateSpecialHero(QuestGiver.Template) };
            Roll = ModInformation.IsServer ? 42 : 0;
            Campaign.Current.ConversationManager.AddDialogLine(new ConversationSentence("answer", first.Name,
                "issue_classic_quest_start", "close_window", null, null, () =>
                {
                    RollAtStart = Roll;
                    StartQuest();
                }, relatedObject: this));
        }
    }

    /// <summary>Uses the server's roll to check Apply precedes the owner's offer consequence.</summary>
    private sealed class Descriptor : IQuestTypeDescriptor, IQuestHeroAcceptStrategy
    {
        private readonly IQuestHeroCleanup cleanup;
        public Descriptor(IQuestHeroCleanup cleanup) => this.cleanup = cleanup;

        public void RemoveCreatedHeroes(QuestBase quest)
        {
            ((HeroQuest)quest).FinalizedBeforeRemoval = quest.IsFinalized;
            cleanup.Remove(GetCreatedHeroes(quest));
        }

        public Type IssueType => typeof(HeroIssue);
        public ICreationCaptureStrategy CreationCaptureStrategy => null!;
        public IQuestSolutionAcceptStrategy QuestSolutionAcceptStrategy => this;
        public IAlternativeSolutionAcceptStrategy AlternativeSolutionAcceptStrategy => null!;
        public IFinalizationProofStrategy FinalizationProofStrategy => null!;
        public Hero[] GetCreatedHeroes(QuestBase quest) => ((HeroQuest)quest).Heroes;
        public byte[] Capture(IssueBase issue) => BitConverter.GetBytes(((HeroQuest)issue.IssueQuest).Roll);
        public void Apply(IssueBase issue, byte[] captured) => ((HeroQuest)issue.IssueQuest).Roll = BitConverter.ToInt32(captured);
    }
}
