using Coop.Api.Messaging;
using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Quests.BettingFraud;
using GameInterface.Services.Tournaments;
using GameInterface.Services.Tournaments.Data;
using GameInterface.Services.Tournaments.Messages;
using GameInterface.Services.Tournaments.UI;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encyclopedia;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.TournamentGames;
using TaleWorlds.ObjectSystem;
using Xunit.Abstractions;
using ConversationState = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudQuest.AfterTournamentConversationState;
using Directives = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudQuest.Directives;
using Issue = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudIssue;
using Quest = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudQuest;

namespace E2E.Tests.Services.Issues;

public class BettingFraudTests : IDisposable
{
    private const string OwnerSlot = "owner-slot";
    private const int LoseAt3RdRoundIndex = 2;
    private const float StartingSecurity = 40f;

    private readonly E2ETestEnvironment environment;
    private readonly QuestScenario scenario;
    private readonly string counterOfferNotableId;
    private readonly string settlementId;
    private readonly string townId;
    private readonly StubIssuePreconditions preconditions = new(typeof(Issue));
    private readonly MethodCallRecorder menus = new(Priority.First, AccessTools.Method(typeof(GameMenu), nameof(GameMenu.SwitchToMenu)));

    public BettingFraudTests(ITestOutputHelper output)
    {
        environment = new E2ETestEnvironment(output);
        scenario = new QuestScenario(environment, (_, hero) => new Issue(hero));
        counterOfferNotableId = environment.CreateRegisteredObject<Hero>();
        settlementId = environment.CreateRegisteredObject<Settlement>();
        townId = environment.CreateRegisteredObject<Town>();
        foreach (var instance in environment.Clients.Prepend(environment.Server))
        {
            instance.Call(() =>
            {
                Campaign.Current.EncyclopediaManager ??= new EncyclopediaManager();
                Campaign.Current.EncyclopediaManager.CreateEncyclopediaPages();
                var giver = instance.GetRegisteredObject<Hero>(scenario.NotableId);
                var settlement = instance.GetRegisteredObject<Settlement>(settlementId);
                var town = instance.GetRegisteredObject<Town>(townId);
                using (new AllowedThread())
                {
                    settlement.SetSettlementComponent(town);
                    town.OwnerClan = giver.Clan;
                    town.Security = StartingSecurity;
                    giver.StayingInSettlement = settlement;
                }
            });
        }
    }

    public void Dispose()
    {
        menus.Dispose();
        preconditions.Dispose();
        environment.Dispose();
    }

    [Fact]
    public void ATournamentIsJudgedOnceAcrossRepeatedSessionUpdates()
    {
        var ownerQuest = AcceptAndBrief(Directives.LoseAt3RdRound);

        scenario.Server.Call(() =>
        {
            var broker = scenario.Server.Resolve<IMessageBroker>();
            broker.Publish(this, new TournamentSessionUpdated(Snapshot("session", lostRound: null)));
            broker.Publish(this, new TournamentSessionUpdated(Snapshot("session", LoseAt3RdRoundIndex)));
            broker.Publish(this, new TournamentSessionUpdated(Snapshot("session", LoseAt3RdRoundIndex)));
        });
        environment.FlushCoalescer();

        var progress = Assert.Single(scenario.Server.NetworkSentMessages.GetMessages<NetworkBettingFraudProgress>());
        Assert.Equal(1, progress.FixedTournamentCount);
        Assert.Equal((int)ConversationState.SmallReward, progress.ConversationState);
        scenario.Server.Call(() =>
        {
            Assert.Equal(1, ServerQuest()._fixedTournamentCount);
            Assert.Equal(1, ServerQuest()._startLog.CurrentProgress);
        });
        scenario.ClientA.Call(() =>
        {
            Assert.Equal(1, ownerQuest._fixedTournamentCount);
            Assert.Equal(0, ownerQuest._minorOffensiveCount);
            Assert.Equal(Directives.None, ownerQuest._currentDirective);
            Assert.Equal(ConversationState.SmallReward, ownerQuest._afterTournamentConversationState);
            Assert.True(ownerQuest._startTournamentEndConversation);
            Assert.Equal(1, ownerQuest._startLog.CurrentProgress);
        });
    }

    [Fact]
    public void ATournamentTheOwnerWasInBeforeTheBriefingIsNotJudged()
    {
        scenario.Server.Call(() =>
            Assert.True(scenario.Server.Resolve<ITournamentSessionRegistry>().ApplySnapshot(Snapshot("earlier", lostRound: null))));

        AcceptAndBrief(Directives.LoseAt3RdRound);
        scenario.Server.Call(() => scenario.Server.Resolve<IMessageBroker>().Publish(this,
            new TournamentSessionUpdated(Snapshot("earlier", LoseAt3RdRoundIndex))));

        Assert.Empty(scenario.Server.NetworkSentMessages.GetMessages<NetworkBettingFraudProgress>());
        scenario.Server.Call(() =>
        {
            Assert.Equal(0, ServerQuest()._fixedTournamentCount);
            Assert.Equal(Directives.LoseAt3RdRound, ServerQuest()._currentDirective);
        });
    }

    [Theory]
    [InlineData(0, Quest.SmallReward, ConversationState.SmallReward)]
    [InlineData(Quest.TournamentFixCount - 1, 0, ConversationState.BigReward)]
    public void AFixedTournamentPaysTheOwnerOnlyBeforeTheFinalFix(int fixedCount, int goldChange, ConversationState expected)
    {
        var ownerQuest = AcceptAndBrief(Directives.LoseAt3RdRound);
        var initialGold = 0;
        scenario.Server.Call(() =>
        {
            using (new AllowedThread())
            {
                ServerQuest()._fixedTournamentCount = fixedCount;
            }

            initialGold = OwnerOnServer().Gold;
            scenario.Server.Resolve<IMessageBroker>().Publish(this,
                new TournamentSessionUpdated(Snapshot("session", LoseAt3RdRoundIndex)));
        });
        environment.FlushCoalescer();

        scenario.Server.Call(() =>
        {
            Assert.Equal(initialGold + goldChange, OwnerOnServer().Gold);
            Assert.Equal(fixedCount + 1, ServerQuest()._fixedTournamentCount);
            Assert.Equal(expected, ServerQuest()._afterTournamentConversationState);
        });
        scenario.ClientA.Call(() =>
        {
            Assert.Equal(fixedCount + 1, ownerQuest._fixedTournamentCount);
            Assert.Equal(expected, ownerQuest._afterTournamentConversationState);
        });
    }

    [Theory]
    [InlineData(LoseAt3RdRoundIndex - 1, 2, 2, ConversationState.SecondMinorOffense)]
    [InlineData(LoseAt3RdRoundIndex + 1, 1, 0, ConversationState.MajorOffense)]
    public void AnOffenseIsJudgedOnTheServerAndMirroredToTheOwner(int lostRound, int tournaments, int minorOffenses,
        ConversationState expected)
    {
        var ownerQuest = AcceptAndBrief(Directives.LoseAt3RdRound);
        for (var tournament = 0; tournament < tournaments; tournament++)
        {
            if (tournament > 0)
            {
                Brief(Directives.LoseAt3RdRound);
            }

            var sessionId = $"session-{tournament}";
            scenario.Server.Call(() => scenario.Server.Resolve<IMessageBroker>().Publish(this,
                new TournamentSessionUpdated(Snapshot(sessionId, lostRound))));
            environment.FlushCoalescer();
        }

        scenario.Server.Call(() =>
        {
            Assert.Equal(expected, ServerQuest()._afterTournamentConversationState);
            Assert.Equal(minorOffenses, ServerQuest()._minorOffensiveCount);
            Assert.Equal(0, ServerQuest()._fixedTournamentCount);
            Assert.Equal(Directives.None, ServerQuest()._currentDirective);
        });
        scenario.ClientA.Call(() =>
        {
            Assert.Equal(expected, ownerQuest._afterTournamentConversationState);
            Assert.Equal(minorOffenses, ownerQuest._minorOffensiveCount);
            Assert.Equal(0, ownerQuest._fixedTournamentCount);
            Assert.Equal(Directives.None, ownerQuest._currentDirective);
            Assert.True(ownerQuest._startTournamentEndConversation);
        });
    }

    [Theory]
    [InlineData((byte)BettingFraudBranch.Success, ConversationState.BigReward, false, true, StartingSecurity - 20f, Quest.BigReward)]
    [InlineData((byte)BettingFraudBranch.Success, ConversationState.SmallReward, false, false, StartingSecurity, 0)]
    [InlineData((byte)BettingFraudBranch.Fail, ConversationState.SecondMinorOffense, false, true, StartingSecurity + 10f, 0)]
    [InlineData((byte)BettingFraudBranch.NotFixed, ConversationState.MajorOffense, false, true, StartingSecurity + 15f, 0)]
    [InlineData((byte)BettingFraudBranch.CounterOffer, ConversationState.MajorOffense, true, true, StartingSecurity + 15f, Quest.CounterOfferReward)]
    public void ABranchRunsOnlyWhenTheServersStateLeadsToIt(byte branch, ConversationState state,
        bool counterOffer, bool runs, float expectedSecurity, int goldChange)
    {
        var ownerQuest = AcceptAndBrief(Directives.LoseAt3RdRound);
        var serverQuest = ServerQuest();
        var initialGold = 0;
        scenario.Server.Call(() =>
        {
            initialGold = OwnerOnServer().Gold;
            using (new AllowedThread())
            {
                serverQuest._afterTournamentConversationState = state;
                serverQuest._counterOfferAccepted = counterOffer;
                if (counterOffer)
                {
                    serverQuest._counterOfferNotable = scenario.Server.GetRegisteredObject<Hero>(counterOfferNotableId);
                }
            }
        });

        scenario.ClientA.Call(() =>
        {
            ownerQuest._counterOfferNotable = scenario.ClientA.GetRegisteredObject<Hero>(counterOfferNotableId);
            switch ((BettingFraudBranch)branch)
            {
                case BettingFraudBranch.Success:
                    ownerQuest.MainHeroSuccessfullyFixedTournaments();
                    break;
                case BettingFraudBranch.Fail:
                    ownerQuest.MainHeroFailToFixTournaments();
                    break;
                case BettingFraudBranch.NotFixed:
                    ownerQuest.MainHeroChooseNotToFixTournaments();
                    break;
                case BettingFraudBranch.CounterOffer:
                    ownerQuest.MainHeroAcceptsCounterOffer();
                    break;
            }
        });

        Assert.Equal(runs ? 1 : 0, scenario.Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>().Count());
        scenario.Server.Call(() =>
        {
            Assert.Equal(!runs, serverQuest.IsOngoing);
            Assert.Equal(initialGold + goldChange, OwnerOnServer().Gold);
            Assert.Equal(expectedSecurity, scenario.Server.GetRegisteredObject<Town>(townId).Security);
        });
        scenario.ClientA.Call(() => Assert.Equal(expectedSecurity, scenario.ClientA.GetRegisteredObject<Town>(townId).Security));
    }

    [Fact]
    public void TheServerKeepsACounterOfferForTheLastTournament()
    {
        AcceptAndBrief(Directives.LoseAt3RdRound, Quest.TournamentFixCount - 1, counterOfferNotableId, counterOfferAccepted: true);

        scenario.Server.Call(() =>
        {
            Assert.Same(scenario.Server.GetRegisteredObject<Hero>(counterOfferNotableId), ServerQuest()._counterOfferNotable);
            Assert.True(ServerQuest()._counterOfferAccepted);
        });
    }

    [Fact]
    public void JoiningAtTheArenaMasterMeetsTheThugUntilTheOwnerIsEnrolled()
    {
        scenario.Accept(scenario.ClientA);
        scenario.ClientA.Call(() =>
        {
            ((Quest)scenario.QuestOf(scenario.ClientA)).OfferDialogFlowConsequence();
            PutOwnerInTournamentTown();

            Assert.Equal(BettingFraudIssueBehavior.JoinTournamentForBettingFraudQuestMenuId,
                CoopTournamentCampaignBehavior.EnterTournamentAndGetMenuId());
            Assert.Empty(scenario.ClientA.NetworkSentMessages.GetMessages<NetworkRequestJoinTournament>());

            Assert.True(scenario.ClientA.Resolve<TournamentUIController>().CacheSnapshot(Snapshot("session", lostRound: null, townId)));
            Assert.Equal(CoopTournamentCampaignBehavior.PreparationMenuId,
                CoopTournamentCampaignBehavior.EnterTournamentAndGetMenuId());
            Assert.Empty(scenario.ClientA.NetworkSentMessages.GetMessages<NetworkRequestJoinTournament>());
        });
    }

    [Fact]
    public void TheBriefingIsSentBeforeTheJoin()
    {
        scenario.Accept(scenario.ClientA);
        scenario.ClientA.Call(() =>
        {
            ((Quest)scenario.QuestOf(scenario.ClientA)).OfferDialogFlowConsequence();
            PutOwnerInTournamentTown();
        });

        Brief(Directives.LoseAt3RdRound);

        var sent = scenario.ClientA.NetworkSentMessages.Messages
            .Where(message => message is RequestBettingFraudBriefing || message is NetworkRequestJoinTournament)
            .Select(message => message.GetType());
        Assert.Equal(new[] { typeof(RequestBettingFraudBriefing), typeof(NetworkRequestJoinTournament) }, sent);
    }

    [Fact]
    public void ARepeatedJoinOpensThePreparationMenuOnceTheOwnerIsEnrolled()
    {
        scenario.Accept(scenario.ClientA);
        scenario.ClientA.Call(() =>
        {
            ((Quest)scenario.QuestOf(scenario.ClientA)).OfferDialogFlowConsequence();
            PutOwnerInTournamentTown();
            Assert.True(scenario.ClientA.Resolve<TournamentUIController>().CacheSnapshot(Snapshot("session", lostRound: null, townId)));
        });

        Brief(Directives.LoseAt3RdRound);

        Assert.Empty(scenario.ClientA.NetworkSentMessages.GetMessages<NetworkRequestJoinTournament>());
        Assert.Equal(CoopTournamentCampaignBehavior.PreparationMenuId, menus.MenusFor(scenario.ClientA).Last());
    }

    [Fact]
    public void ASecondBriefingForTheSameTournamentStillJudgesIt()
    {
        var ownerQuest = AcceptAndBrief(Directives.WinTheTournament);
        scenario.Server.Call(() =>
            Assert.True(scenario.Server.Resolve<ITournamentSessionRegistry>().ApplySnapshot(Snapshot("session", lostRound: null))));

        Brief(Directives.LoseAt3RdRound);
        scenario.Server.Call(() => scenario.Server.Resolve<IMessageBroker>().Publish(this,
            new TournamentSessionUpdated(Snapshot("session", LoseAt3RdRoundIndex))));
        environment.FlushCoalescer();

        scenario.ClientA.Call(() => Assert.Equal(1, ownerQuest._fixedTournamentCount));
    }

    [Fact]
    public void TheOwnerTakesTheThugTheServerPicked()
    {
        var thugIds = new[] { "betting_fraud_thug_male", "betting_fraud_thug_female" };
        var thugObjectIds = thugIds.Select(_ => environment.CreateRegisteredObject<CharacterObject>()).ToArray();
        foreach (var instance in environment.Clients.Prepend(environment.Server))
        {
            instance.Call(() =>
            {
                for (var index = 0; index < thugIds.Length; index++)
                {
                    var thug = instance.GetRegisteredObject<CharacterObject>(thugObjectIds[index]);
                    using (new AllowedThread())
                    {
                        thug.StringId = thugIds[index];
                    }

                    MBObjectManager.Instance.RegisterObject(thug);
                }
            });
        }

        scenario.Accept(scenario.ClientA);

        string? serverThugId = null;
        byte[] captured = null!;
        scenario.Server.Call(() =>
        {
            serverThugId = ServerQuest()._thug.StringId;
            captured = Descriptor(scenario.Server).QuestSolutionAcceptStrategy.Capture(IssueOf(scenario.Server));
        });
        Assert.NotNull(serverThugId);

        var otherThugId = thugIds.Single(thugId => thugId != serverThugId);
        scenario.ClientA.Call(() =>
        {
            var quest = (Quest)scenario.QuestOf(scenario.ClientA);
            AccessTools.Field(typeof(Quest), nameof(Quest._thug))
                .SetValue(quest, MBObjectManager.Instance.GetObject<CharacterObject>(otherThugId));
            Descriptor(scenario.ClientA).QuestSolutionAcceptStrategy.Apply(IssueOf(scenario.ClientA), captured);
            Assert.Equal(serverThugId, quest._thug.StringId);
        });
    }

    private Quest AcceptAndBrief(Directives directive, int fixedTournamentCount = 0, string? notableId = null,
        bool counterOfferAccepted = false)
    {
        scenario.Accept(scenario.ClientA);
        Assert.Equal(QuestScenario.ControllerA, scenario.OwnerOnServer());
        scenario.Server.Call(() =>
        {
            using (new AllowedThread())
            {
                ServerQuest()._fixedTournamentCount = fixedTournamentCount;
            }
        });

        scenario.ClientA.Call(() => ((Quest)scenario.QuestOf(scenario.ClientA)).OfferDialogFlowConsequence());
        Brief(directive, notableId, counterOfferAccepted);
        return (Quest)scenario.QuestOf(scenario.ClientA);
    }

    private void Brief(Directives directive, string? notableId = null, bool counterOfferAccepted = false)
    {
        scenario.ClientA.Call(() =>
        {
            var quest = (Quest)scenario.QuestOf(scenario.ClientA);
            quest._currentDirective = directive;
            if (notableId != null)
            {
                quest._counterOfferNotable = scenario.ClientA.GetRegisteredObject<Hero>(notableId);
                quest._counterOfferAccepted = counterOfferAccepted;
            }

            quest.StartTournamentMission();
        });
        scenario.Server.Call(() => Assert.Equal(directive, ServerQuest()._currentDirective));
    }

    private void PutOwnerInTournamentTown()
    {
        var town = scenario.ClientA.GetRegisteredObject<Town>(townId);
        var party = scenario.ClientA.GetRegisteredObject<MobileParty>(scenario.OwnerPartyId);
        var tournamentGame = ObjectHelper.SkipConstructor<FightTournamentGame>();
        using (new AllowedThread())
        {
            Campaign.Current.MainParty = party;
            party._currentSettlement = scenario.ClientA.GetRegisteredObject<Settlement>(settlementId);
            tournamentGame.Town = town;
            Campaign.Current.TournamentManager = new TournamentManager();
            ((TournamentManager)Campaign.Current.TournamentManager)._activeTournaments.Add(tournamentGame);
        }
    }

    private Quest ServerQuest() => (Quest)scenario.QuestOf(scenario.Server);

    private IssueBase IssueOf(EnvironmentInstance instance) => instance.GetRegisteredObject<Hero>(scenario.NotableId).Issue;

    private static IQuestTypeDescriptor Descriptor(EnvironmentInstance instance)
    {
        Assert.True(instance.Resolve<IQuestTypeRegistry>().TryGet(typeof(Issue), out var descriptor));
        return descriptor;
    }

    private Hero OwnerOnServer() => scenario.Server.GetRegisteredObject<Hero>(scenario.OwnerHeroId);

    private static TournamentSessionSnapshot Snapshot(string sessionId, int? lostRound, string snapshotTownId = "town")
    {
        var owner = new TournamentContestantData(slotId: OwnerSlot, characterId: "hero", descriptorSeed: 1,
            controllerId: QuestScenario.ControllerA, displayName: "Owner", isHuman: true, isReplaced: false, isLord: false,
            displacedCharacterId: null);
        var rounds = Array.Empty<TournamentRoundData>();
        var phase = TournamentSessionPhase.Preparation;
        if (lostRound != null)
        {
            var team = new TournamentTeamData(teamId: "team", participantSlotIds: new[] { OwnerSlot }, score: 0,
                isWinner: false, teamColor: 0, bannerCode: null);
            var match = new TournamentMatchData(matchId: "match", roundId: "round",
                state: (int)TournamentMatch.MatchState.Finished, teamSize: 1, numberOfWinnerParticipants: 1,
                teams: new[] { team }, winnerSlotIds: new[] { "opponent-slot" });
            rounds = new[] { new TournamentRoundData(roundId: "round", roundIndex: lostRound.Value, currentMatchIndex: 0, matches: new[] { match }) };
            phase = TournamentSessionPhase.AwaitingChoices;
        }

        return new TournamentSessionSnapshot(sessionId: sessionId, missionInstanceId: "mission", townId: snapshotTownId,
            sceneName: "arena", prizeItemId: "prize", phase: phase, revision: 1, bracketRevision: 1,
            currentMatchId: null, hostControllerId: QuestScenario.ControllerA, successorControllerIds: Array.Empty<string>(),
            contestants: new[] { owner }, spectatorControllerIds: Array.Empty<string>(),
            choices: Array.Empty<TournamentPlayerChoiceData>(), rounds: rounds, readyCount: 0, skipCount: 0,
            voterCount: 1, skipAllowed: false, isCompleted: false, winnerSlotId: null);
    }
}
