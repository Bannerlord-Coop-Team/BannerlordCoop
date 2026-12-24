using Autofac;
using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Quests.RuralNotableInnAndOut;
using GameInterface.Services.Locations.BoardGames.Messages;
using GameInterface.Services.Players.Data;
using HarmonyLib;
using SandBox.CampaignBehaviors;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encyclopedia;
using TaleWorlds.CampaignSystem.LogEntries;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using Xunit.Abstractions;
using static Helpers.BoardGameHelper;
using Issue = SandBox.Issues.RuralNotableInnAndOutIssueBehavior.RuralNotableInnAndOutIssue;
using Quest = SandBox.Issues.RuralNotableInnAndOutIssueBehavior.RuralNotableInnAndOutIssueQuest;

namespace E2E.Tests.Services.Issues;

/// <summary>
/// The owner plays the Game Host on their own client, and the server moves the wager and settles the deed.
/// </summary>
public class RuralNotableInnAndOutTests : IDisposable
{
    private const int StartingGold = 10000;
    private const int DeedStake = 1000;
    private const float StartingLoyalty = 50f;

    // The test world has no conversations and no log entry history
    private static readonly MethodBase[] Texts =
    {
        AccessTools.Method(typeof(Quest), nameof(Quest.SetDialogs)),
        AccessTools.Method(typeof(LogEntry), nameof(LogEntry.AddLogEntry), new[] { typeof(LogEntry) }),
    };

    private readonly E2ETestEnvironment environment;
    private readonly QuestScenario scenario;
    private readonly string villageSettlementId;
    private readonly string villageId;
    private readonly string townSettlementId;
    private readonly string townId;
    private readonly string cultureId;
    private readonly string kingdomId;
    private readonly string giverClanId;
    private readonly string ownerClanId;
    private readonly string otherClanId;

    private EnvironmentInstance Server => scenario.Server;
    private EnvironmentInstance Owner => scenario.ClientA;
    private EnvironmentInstance[] Instances => new[] { Server, scenario.ClientA, scenario.ClientB };

    public RuralNotableInnAndOutTests(ITestOutputHelper output)
    {
        environment = new E2ETestEnvironment(output, configureDependencies: builder =>
            builder.RegisterType<StandInDescriptor>().As<IQuestTypeDescriptor>().SingleInstance());
        villageSettlementId = environment.CreateRegisteredObject<Settlement>();
        villageId = environment.CreateRegisteredObject<Village>();
        townSettlementId = environment.CreateRegisteredObject<Settlement>();
        townId = environment.CreateRegisteredObject<Town>();
        cultureId = environment.CreateRegisteredObject<CultureObject>();
        kingdomId = environment.CreateRegisteredObject<Kingdom>();
        giverClanId = environment.CreateRegisteredObject<Clan>();
        ownerClanId = environment.CreateRegisteredObject<Clan>();
        otherClanId = environment.CreateRegisteredObject<Clan>();
        scenario = new QuestScenario(environment, (instance, giver) =>
        {
            SettleTheGiver(instance, giver);
            return new Issue(giver);
        });

        foreach (var instance in Instances)
        {
            instance.Call(() => SetUpPlayers(instance));
        }

        environment.FlushCoalescer();
    }

    public void Dispose() => environment.Dispose();

    [Theory]
    [InlineData(QuestScenario.ControllerA, true, BoardGameState.Win, StartingGold + DeedStake)]
    [InlineData(QuestScenario.ControllerA, true, BoardGameState.Loss, StartingGold - DeedStake)]
    [InlineData(QuestScenario.ControllerA, false, BoardGameState.Win, StartingGold)]
    [InlineData(QuestScenario.ControllerB, true, BoardGameState.Win, StartingGold)]
    public void TheDeedsWager_MovesOnlyForItsOwnerInTheGameHostsTown(string controllerId, bool inTown, BoardGameState result, int expectedGold)
    {
        var player = controllerId == QuestScenario.ControllerA ? scenario.PlayerA : scenario.PlayerB;
        var client = controllerId == QuestScenario.ControllerA ? scenario.ClientA : scenario.ClientB;
        Accept();
        if (inTown) EnterTheTown(player);

        Server.SimulateMessage(client.NetPeer, new NetworkBoardGameTavernResult(DeedStake, result));
        environment.FlushCoalescer();

        AssertEverywhere(instance => Assert.Equal(expectedGold, Get<Hero>(instance, player.HeroId).Gold));
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
    }

    // Paying costs 1000 and rewards 800, winning rewards 1000 on top of the wager
    [Theory]
    [InlineData(nameof(Quest.PlayerPaid1000QuestSuccess), IssueOutcome.QuestSuccess, StartingGold - 200, 5, 1f, 55f)]
    [InlineData(nameof(Quest.PlayerWonTheBoardGame), IssueOutcome.QuestSuccess, StartingGold + 1000, 5, 1f, 55f)]
    [InlineData(nameof(Quest.PlayerFailAfterBoardGame), IssueOutcome.QuestFail, StartingGold, -5, 0f, 45f)]
    public void SettlingWithTheGameHost_EndsTheQuestOnceOnTheServer(
        string choice, IssueOutcome outcome, int gold, int relation, float renown, float loyalty)
    {
        var quest = Accept();
        EnterTheTown(scenario.PlayerA);

        Choose(quest, choice);

        Assert.Single(Owner.NetworkSentMessages.GetMessages<RequestQuestBranch>());
        Assert.Equal(outcome, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        AssertEnded(gold, relation, renown, loyalty);
        // The accept's entry and the ending's
        Owner.Call(() => Assert.Equal(2, quest.JournalEntries.Count));
    }

    [Theory]
    [InlineData(nameof(Quest.PlayerPaid1000QuestSuccess), true, DeedStake - 1)]
    [InlineData(nameof(Quest.PlayerPaid1000QuestSuccess), false, StartingGold)]
    [InlineData(nameof(Quest.PlayerWonTheBoardGame), false, StartingGold)]
    public void SettlingWithoutTheGoldOrAwayFromTheTown_LeavesTheQuestRunning(string choice, bool inTown, int serverGold)
    {
        var quest = Accept();
        if (inTown) EnterTheTown(scenario.PlayerA);
        Server.Call(() =>
        {
            using (new AllowedThread()) Get<Hero>(Server, scenario.OwnerHeroId).Gold = serverGold;
        });

        Choose(quest, choice);

        Assert.Single(Owner.NetworkSentMessages.GetMessages<RequestQuestBranch>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
        Owner.Call(() => Assert.True(quest.IsOngoing));
        Server.Call(() =>
        {
            Assert.True(scenario.QuestOf(Server).IsOngoing);
            Assert.Equal(serverGold, Get<Hero>(Server, scenario.OwnerHeroId).Gold);
            Assert.Equal(StartingLoyalty, Get<Town>(Server, townId).Loyalty);
        });
    }

    [Fact]
    public void RunningOutOfTime_CostsRelationAndLoyaltyOnce()
    {
        var quest = Accept();

        Owner.Call(() => quest.CompleteQuestWithTimeOut(), Texts);
        environment.FlushCoalescer();

        Assert.Equal(IssueOutcome.QuestTimeOut, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        AssertEnded(StartingGold, relation: -5, renown: 0f, loyalty: 45f);
    }

    private Quest Accept()
    {
        Quest quest = null!;

        Owner.Call(() =>
        {
            var issue = Get<Hero>(Owner, scenario.NotableId).Issue;
            issue.StartIssueWithQuest();
            quest = (Quest)issue.IssueQuest;
            quest.QuestAcceptedConsequences();
        }, Texts);

        Assert.Equal(QuestScenario.ControllerA, scenario.OwnerOnServer());
        return quest;
    }

    // Vanilla runs these as the last line of the talk with the Game Host
    private void Choose(Quest quest, string choice)
    {
        Owner.Call(() => AccessTools.DeclaredMethod(typeof(Quest), choice).Invoke(quest, null), Texts);
        environment.FlushCoalescer();
    }

    private void EnterTheTown(Player player)
    {
        foreach (var instance in Instances)
        {
            instance.Call(() =>
            {
                using (new AllowedThread())
                {
                    Get<MobileParty>(instance, player.MobilePartyId).CurrentSettlement = Get<Settlement>(instance, townSettlementId);
                }
            });
        }
    }

    private void AssertEnded(int gold, int relation, float renown, float loyalty)
    {
        AssertEverywhere(instance =>
        {
            var giver = Get<Hero>(instance, scenario.NotableId);
            var owner = Get<Hero>(instance, scenario.OwnerHeroId);
            var other = Get<Hero>(instance, scenario.OtherHeroId);

            Assert.Null(giver.Issue);
            Assert.Equal(gold, owner.Gold);
            Assert.Equal(relation, owner.GetRelation(giver));
            Assert.Equal(renown, owner.Clan.Renown);
            Assert.Equal(loyalty, Get<Town>(instance, townId).Loyalty);
            Assert.Equal(StartingGold, other.Gold);
            Assert.Equal(0, other.GetRelation(giver));
        });
    }

    private void AssertEverywhere(Action<EnvironmentInstance> check)
    {
        foreach (var instance in Instances)
        {
            instance.Call(() => check(instance));
        }
    }

    // A headman whose village is bound to a town with a board game
    private void SettleTheGiver(EnvironmentInstance instance, Hero giver)
    {
        var villageSettlement = Get<Settlement>(instance, villageSettlementId);
        var village = Get<Village>(instance, villageId);
        var townSettlement = Get<Settlement>(instance, townSettlementId);
        var town = Get<Town>(instance, townId);
        var clan = Get<Clan>(instance, giverClanId);

        villageSettlement.SetSettlementComponent(village);
        townSettlement.SetSettlementComponent(town);
        townSettlement.Culture = Get<CultureObject>(instance, cultureId);
        village.Bound = townSettlement;
        clan._kingdom = Get<Kingdom>(instance, kingdomId);
        town.OwnerClan = clan;
        town.Loyalty = StartingLoyalty;
        giver.Clan = null;
        giver.Occupation = Occupation.Headman;
        giver.StayingInSettlement = villageSettlement;

        Campaign.Current.AddCampaignBehaviorManager(new CampaignBehaviorManager(new CampaignBehaviorBase[]
        {
            new BoardGameCampaignBehavior(),
        }));
    }

    private void SetUpPlayers(EnvironmentInstance instance)
    {
        Campaign.Current.EncyclopediaManager ??= new EncyclopediaManager();
        Campaign.Current.EncyclopediaManager.CreateEncyclopediaPages();
        Campaign.Current.VisualTrackerManager ??= new VisualTrackerManager();

        using (new AllowedThread())
        {
            foreach (var (player, clanId) in new[] { (scenario.PlayerA, ownerClanId), (scenario.PlayerB, otherClanId) })
            {
                var hero = Get<Hero>(instance, player.HeroId);
                hero.Clan = Get<Clan>(instance, clanId);
                hero.Clan.SetLeader(hero);
                hero.Clan.Renown = 0;
                hero.Gold = StartingGold;
            }

            if (instance != Server)
            {
                var player = instance == Owner ? scenario.PlayerA : scenario.PlayerB;
                var hero = Get<Hero>(instance, player.HeroId);
                Game.Current.PlayerTroop = hero.CharacterObject;
                Campaign.Current.MainParty = Get<MobileParty>(instance, player.MobilePartyId);
                Campaign.Current.PlayerDefaultFaction = hero.Clan;
            }
        }

        // Applies a finished quest's relation change
        new IssuesCampaignBehavior().RegisterEvents();
    }

    private static T Get<T>(EnvironmentInstance instance, string id) where T : class => instance.GetRegisteredObject<T>(id);

    /// <summary>
    /// The quest stays off until its world events are handled too, so these tests register what they need of it themselves.
    /// </summary>
    private sealed class StandInDescriptor : IQuestTypeDescriptor
    {
        public Type IssueType => typeof(Issue);
        public ICreationCaptureStrategy CreationCaptureStrategy => null!;
        public IQuestSolutionAcceptStrategy QuestSolutionAcceptStrategy { get; }
        public IAlternativeSolutionAcceptStrategy AlternativeSolutionAcceptStrategy => null!;
        public IFinalizationProofStrategy FinalizationProofStrategy { get; }

        public StandInDescriptor(
            RuralNotableInnAndOutQuestSolutionAcceptStrategy questSolutionAcceptStrategy,
            RuralNotableInnAndOutFinalizationProofStrategy finalizationProofStrategy)
        {
            QuestSolutionAcceptStrategy = questSolutionAcceptStrategy;
            FinalizationProofStrategy = finalizationProofStrategy;
        }
    }
}
