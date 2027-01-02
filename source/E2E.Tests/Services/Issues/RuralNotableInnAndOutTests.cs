using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using GameInterface.CoopSessionData;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.AcceptCoordination;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Quests.RuralNotableInnAndOut;
using GameInterface.Services.Locations.BoardGames.Messages;
using GameInterface.Services.Players.Data;
using GameInterface.Services.Villages.Interfaces;
using GameInterface.Tests.Utils;
using HarmonyLib;
using SandBox.CampaignBehaviors;
using SandBox.Issues;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using TaleWorlds.CampaignSystem.Encyclopedia;
using TaleWorlds.CampaignSystem.LogEntries;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Siege;
using TaleWorlds.Core;
using TaleWorlds.Localization;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.Missions;
using Xunit.Abstractions;
using static Helpers.BoardGameHelper;
using Issue = SandBox.Issues.RuralNotableInnAndOutIssueBehavior.RuralNotableInnAndOutIssue;
using Quest = SandBox.Issues.RuralNotableInnAndOutIssueBehavior.RuralNotableInnAndOutIssueQuest;

namespace E2E.Tests.Services.Issues;

/// <summary>
/// The owner plays the Game Host on their own client, and the server moves the wager, settles the deed and decides every other ending.
/// </summary>
public class RuralNotableInnAndOutTests : IDisposable
{
    private const int StartingGold = 10000;
    private const int DeedStake = 1000;
    private const float StartingLoyalty = 50f;
    // Enough at any difficulty, vanilla asks for 1 + ceiling(3 * difficulty)
    private const int CompanionTroops = 4;
    private const string HonorId = "inn_and_out_honor";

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
        environment = new E2ETestEnvironment(output);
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
        SetServerGold(serverGold);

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
        scenario.ExpireQuest(Owner);

        Owner.Call(() => quest.CompleteQuestWithTimeOut(), Texts);
        environment.FlushCoalescer();

        Assert.Equal(IssueOutcome.QuestTimeOut, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        AssertEnded(StartingGold, relation: -5, renown: 0f, loyalty: 45f);
    }

    [Theory]
    [InlineData(QuestScenario.ControllerA, IssueOutcome.QuestFail)]
    [InlineData(QuestScenario.ControllerB, IssueOutcome.QuestCancel)]
    public void AWarWithTheGiversFaction_FailsTheQuestOnlyForThePlayerWhoCausedIt(string instigator, IssueOutcome outcome)
    {
        Accept();

        Server.Call(() =>
        {
            var player = instigator == QuestScenario.ControllerA ? scenario.PlayerA : scenario.PlayerB;
            var hero = Get<Hero>(Server, player.HeroId);
            var (ownerFaction, giverFaction) = PutTheOwnerAtWarWithTheGiver(Server);

            using (new MainHeroSubstitutionScope(hero, hero.PartyBelongedTo))
            {
                CampaignEventDispatcher.Instance.OnWarDeclared(ownerFaction, giverFaction, DeclareWarAction.DeclareWarDetail.CausedByPlayerHostility);
            }
        }, Texts);
        environment.FlushCoalescer();

        Assert.Equal(outcome, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        AssertEnded(StartingGold, relation: 0, renown: 0f, StartingLoyalty);
    }

    public enum WorldEvent
    {
        KingdomChange,
        Raid,
        Siege,
    }

    [Theory]
    [InlineData(WorldEvent.KingdomChange)]
    [InlineData(WorldEvent.Raid)]
    [InlineData(WorldEvent.Siege)]
    public void AKingdomChangeRaidOrSiegeThatEndsTheAgreement_CancelsTheQuestWithoutAPenalty(WorldEvent worldEvent)
    {
        Accept();

        Server.Call(() =>
        {
            switch (worldEvent)
            {
                case WorldEvent.KingdomChange:
                    PutTheOwnerAtWarWithTheGiver(Server);
                    CampaignEventDispatcher.Instance.OnClanChangedKingdom(Get<Clan>(Server, ownerClanId), null, null,
                        ChangeKingdomAction.ChangeKingdomActionDetail.JoinKingdom, false);
                    break;
                case WorldEvent.Raid:
                    CampaignEventDispatcher.Instance.OnVillageBeingRaided(Get<Village>(Server, villageId));
                    break;
                case WorldEvent.Siege:
                    CampaignEventDispatcher.Instance.OnSiegeEventStarted(SiegeOfTheTown(Server));
                    break;
            }
        }, Texts);
        environment.FlushCoalescer();

        Assert.Equal(IssueOutcome.QuestCancel, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        AssertEnded(StartingGold, relation: 0, renown: 0f, StartingLoyalty);
    }

    [Fact]
    public void ForcingSuppliesFromTheGiversVillage_FailsTheQuestAndCostsRelationPowerAndHonor()
    {
        foreach (var instance in Instances)
        {
            // The server sends the owner's lost Honor by the trait's id
            instance.Call(() => Assert.True(instance.ObjectManager.AddExisting(HonorId, DefaultTraits.Honor,
                instance.Resolve<TestNetworkRouter>().GetOrCreateFixtureHandle(HonorId))));
        }
        Accept();
        var powerBefore = 0f;
        Server.Call(() => powerBefore = Get<Hero>(Server, scenario.NotableId).Power);

        Server.Call(() => CampaignEventDispatcher.Instance.OnMapEventStarted(ForcedSupplies(Server),
            Get<MobileParty>(Server, scenario.OwnerPartyId).Party, null), Texts);
        environment.FlushCoalescer();

        Assert.Equal(IssueOutcome.QuestFail, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        AssertEnded(StartingGold, relation: -5, renown: 0f, StartingLoyalty);
        AssertEverywhere(instance => Assert.Equal(powerBefore - 10f, Get<Hero>(instance, scenario.NotableId).Power));
        Server.Call(() =>
        {
            var traitXp = Server.Resolve<ICoopSessionProvider>().CoopSession.PlayerTraitData.PlayerTraitXp;
            Assert.Equal(-50, traitXp[scenario.OwnerHeroId][HonorId]);
        });
    }

    [Fact]
    public void WorldEventsSeenByTheQuestOnTheOwnersClient_AreLeftToTheServer()
    {
        var quest = Accept();

        Owner.Call(() =>
        {
            var (ownerFaction, giverFaction) = PutTheOwnerAtWarWithTheGiver(Owner);

            quest.OnWarDeclared(ownerFaction, giverFaction, DeclareWarAction.DeclareWarDetail.Default);
            quest.OnClanChangedKingdom(Get<Clan>(Owner, ownerClanId), null, null, ChangeKingdomAction.ChangeKingdomActionDetail.JoinKingdom, false);
            quest.OnVillageBeingRaided(Get<Village>(Owner, villageId));
            quest.OnSiegeStarted(SiegeOfTheTown(Owner));
            quest.OnMapEventStarted(ForcedSupplies(Owner), PartyBase.MainParty, null);
        }, Texts);

        Assert.Empty(Owner.NetworkSentMessages.GetMessages<RequestQuestOutcome>());
        Owner.Call(() =>
        {
            Assert.True(quest.IsOngoing);
            Assert.Equal(0, Get<Hero>(Owner, scenario.OwnerHeroId).GetRelation(quest.QuestGiver));
        });
    }

    [Fact]
    public void EndingInsideABattle_DoesNotLookForTheGameHost()
    {
        var quest = Accept();

        Owner.Call(() =>
        {
            var battle = ObjectHelper.SkipConstructor<Mission>();
            battle._activeAgents = new AgentList(new[] { ObjectHelper.SkipConstructor<Agent>() });
            var previousMission = Mission._current;

            try
            {
                Mission._current = battle;
                Assert.Null(Record.Exception(() => quest.OnFinalize()));
            }
            finally
            {
                Mission._current = previousMission;
            }
        });
    }

    [Theory]
    [InlineData(true, StartingGold + 1000, 5, 5f, 55f)]
    [InlineData(false, StartingGold, -5, 0f, 45f)]
    public void SendingACompanionInstead_TheServerSettlesItForTheOwner(bool success, int gold, int relation, float renown, float loyalty)
    {
        SendCompanion();

        Server.Call(() =>
        {
            var issue = Get<Hero>(Server, scenario.NotableId).Issue;
            // Below or above every roll vanilla compares it with
            issue._failureChance = success ? -1f : 1f;
            issue.CompleteIssueWithAlternativeSolution();
        }, Texts);
        environment.FlushCoalescer();

        Assert.Equal(IssueOutcome.AlternativeSolution, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        AssertEnded(gold, relation, renown, loyalty);
    }

    [Fact]
    public void SendingACompanionWithoutTheGold_IsRefusedByTheServer()
    {
        SetServerGold(DeedStake - 1);

        SendCompanion();

        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkAlternativeSolutionAcceptRejected>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkAlternativeSolutionAccepted>());
        Server.Call(() => Assert.True(Get<Hero>(Server, scenario.NotableId).Issue.IsOngoingWithoutQuest));
    }

    [Theory]
    [InlineData(true, -1, true)]
    [InlineData(true, 0, false)]
    [InlineData(false, -1, false)]
    public void TheGiveCommand_OnlyTakesADishonorableHeadmanInATownsVillage(bool inTheVillage, int honor, bool offered)
    {
        Server.Call(() =>
        {
            var giver = Get<Hero>(Server, scenario.NotableId);
            using (new AllowedThread())
            {
                giver.SetTraitLevel(DefaultTraits.Honor, honor);
                if (!inTheVillage) giver.StayingInSettlement = null;
            }

            Assert.Equal(offered, new RuralNotableInnAndOutCreationCaptureStrategy().TryBuildDebugCapture(giver, out _));
        });
    }

    // The owner's client sends a companion with enough troops
    private void SendCompanion()
    {
        var companionId = environment.CreateRegisteredObject<Hero>();
        var troopId = environment.CreateRegisteredObject<CharacterObject>();

        foreach (var instance in Instances)
        {
            instance.Call(() =>
            {
                using (new AllowedThread())
                {
                    var companion = Get<Hero>(instance, companionId);
                    companion.Clan = Get<Clan>(instance, ownerClanId);
                    companion.HeroDeveloper.SetInitialSkillLevel(DefaultSkills.Charm, 120);
                    Get<CharacterObject>(instance, troopId).UpgradeTargets = Array.Empty<CharacterObject>();
                    Get<Hero>(instance, scenario.NotableId).Issue.AlternativeSolutionSentTroops.AddToCounts(companion.CharacterObject, 1);
                }
            });
        }

        Server.Call(() => Get<MobileParty>(Server, scenario.OwnerPartyId).MemberRoster
            .AddToCounts(Get<CharacterObject>(Server, troopId), CompanionTroops));
        environment.FlushCoalescer();

        Owner.Call(() =>
        {
            var issue = Get<Hero>(Owner, scenario.NotableId).Issue;
            var owner = Get<Hero>(Owner, scenario.OwnerHeroId);
            AlternativeSolutionPickerDriver.Commit(Owner, issue, owner, owner.PartyBelongedTo, Get<CharacterObject>(Owner, troopId), CompanionTroops);
            issue.StartIssueWithAlternativeSolution();
        }, Texts);
        environment.FlushCoalescer();
    }

    private void SetServerGold(int gold)
    {
        Server.Call(() =>
        {
            using (new AllowedThread()) Get<Hero>(Server, scenario.OwnerHeroId).Gold = gold;
        });
    }

    // Runs inside the instance's Call and tells no listener
    private (IFaction Owner, IFaction Giver) PutTheOwnerAtWarWithTheGiver(EnvironmentInstance instance)
    {
        var ownerFaction = Get<Hero>(instance, scenario.OwnerHeroId).MapFaction;
        var giverFaction = Get<Hero>(instance, scenario.NotableId).MapFaction;
        VillageHostileFactionStanceHelper.ApplyWarStance(ownerFaction, giverFaction);

        return (ownerFaction, giverFaction);
    }

    private SiegeEvent SiegeOfTheTown(EnvironmentInstance instance)
    {
        var siege = ObjectHelper.SkipConstructor<SiegeEvent>();
        AccessTools.Field(typeof(SiegeEvent), nameof(SiegeEvent.BesiegedSettlement)).SetValue(siege, Get<Settlement>(instance, townSettlementId));

        return siege;
    }

    private MapEvent ForcedSupplies(EnvironmentInstance instance)
    {
        using (new AllowedThread())
        {
            var mapEvent = new MapEvent();
            mapEvent.SetBattleType(MapEvent.BattleTypes.IsForcingSupplies);
            mapEvent.SetMapEventSettlement(Get<Settlement>(instance, villageSettlementId));

            return mapEvent;
        }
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
        clan._kingdom.Name = new TextObject("Test kingdom");
        town.OwnerClan = clan;
        town.Loyalty = StartingLoyalty;
        giver.Clan = null;
        giver.Occupation = Occupation.Headman;
        giver.StayingInSettlement = villageSettlement;

        Campaign.Current.AddCampaignBehaviorManager(new CampaignBehaviorManager(new CampaignBehaviorBase[]
        {
            new BoardGameCampaignBehavior(),
            new RuralNotableInnAndOutIssueBehavior(),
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
}
