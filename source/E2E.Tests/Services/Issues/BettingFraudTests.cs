using Common.Messaging;
using Common.Util;
using E2E.Tests.Environment;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Quests.BettingFraud;
using GameInterface.Services.Tournaments;
using GameInterface.Services.Tournaments.Data;
using GameInterface.Services.Tournaments.Messages;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encyclopedia;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.TournamentGames;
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

    private readonly E2ETestEnvironment environment;
    private readonly QuestScenario scenario;
    private readonly string counterOfferNotableId;
    private readonly StubIssuePreconditions preconditions = new(typeof(Issue));

    public BettingFraudTests(ITestOutputHelper output)
    {
        environment = new E2ETestEnvironment(output);
        scenario = new QuestScenario(environment, (_, hero) => new Issue(hero));
        counterOfferNotableId = environment.CreateRegisteredObject<Hero>();
        var settlementId = environment.CreateRegisteredObject<Settlement>();
        var townId = environment.CreateRegisteredObject<Town>();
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
                    town.Security = 40;
                    giver.StayingInSettlement = settlement;
                }
            });
        }
    }

    public void Dispose()
    {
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
            broker.Publish(this, new TournamentSessionUpdated(Snapshot("session", LoseAt3RdRoundIndex)));
            broker.Publish(this, new TournamentSessionUpdated(Snapshot("session", LoseAt3RdRoundIndex)));
        });
        environment.FlushCoalescer();

        var progress = Assert.Single(scenario.Server.NetworkSentMessages.GetMessages<NetworkBettingFraudProgress>());
        Assert.Equal(1, progress.FixedTournamentCount);
        Assert.Equal((int)ConversationState.SmallReward, progress.ConversationState);
        scenario.Server.Call(() => Assert.Equal(1, ServerQuest()._fixedTournamentCount));
        scenario.ClientA.Call(() =>
        {
            Assert.Equal(1, ownerQuest._fixedTournamentCount);
            Assert.Equal(0, ownerQuest._minorOffensiveCount);
            Assert.Equal(Directives.None, ownerQuest._currentDirective);
            Assert.Equal(ConversationState.SmallReward, ownerQuest._afterTournamentConversationState);
            Assert.True(ownerQuest._startTournamentEndConversation);
        });
    }

    [Fact]
    public void ATournamentTheOwnerWasInBeforeTheBriefingIsNotJudged()
    {
        scenario.ClientA.Call(() =>
            Assert.True(scenario.ClientA.Resolve<ITournamentSessionRegistry>().ApplySnapshot(Snapshot("earlier", lostRound: null))));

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
    [InlineData(0, 250, ConversationState.SmallReward)]
    [InlineData(4, 0, ConversationState.BigReward)]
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
    [InlineData(false, false, true, true)]
    [InlineData(false, true, true, false)]
    [InlineData(true, true, true, true)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, false, false)]
    public void ABranchRunsOnlyWhenTheServersStateLeadsToIt(bool counterOfferBranch, bool counterOfferAccepted,
        bool hasCounterOfferNotable, bool runs)
    {
        var ownerQuest = AcceptAndBrief(Directives.LoseAt3RdRound);
        var serverQuest = ServerQuest();
        scenario.Server.Call(() =>
        {
            using (new AllowedThread())
            {
                serverQuest._afterTournamentConversationState = ConversationState.MajorOffense;
                serverQuest._counterOfferAccepted = counterOfferAccepted;
                if (hasCounterOfferNotable)
                {
                    serverQuest._counterOfferNotable = scenario.Server.GetRegisteredObject<Hero>(counterOfferNotableId);
                }
            }
        });

        scenario.ClientA.Call(() =>
        {
            ownerQuest._counterOfferNotable = scenario.ClientA.GetRegisteredObject<Hero>(counterOfferNotableId);
            if (counterOfferBranch)
            {
                ownerQuest.MainHeroAcceptsCounterOffer();
            }
            else
            {
                ownerQuest.MainHeroChooseNotToFixTournaments();
            }
        });

        Assert.Equal(runs ? 1 : 0, scenario.Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>().Count());
        scenario.Server.Call(() => Assert.Equal(!runs, serverQuest.IsOngoing));
    }

    private Quest AcceptAndBrief(Directives directive)
    {
        scenario.ClientA.Call(() =>
        {
            scenario.Accept(scenario.ClientA);
            var quest = (Quest)scenario.QuestOf(scenario.ClientA);
            quest.OfferDialogFlowConsequence();
            quest._currentDirective = directive;
            scenario.ClientA.Resolve<IBettingFraudTournamentHandler>().SendBriefing(quest);
        });
        Assert.Equal(QuestScenario.ControllerA, scenario.OwnerOnServer());
        scenario.Server.Call(() => Assert.Equal(directive, ServerQuest()._currentDirective));
        return (Quest)scenario.QuestOf(scenario.ClientA);
    }

    private Quest ServerQuest() => (Quest)scenario.QuestOf(scenario.Server);

    private Hero OwnerOnServer() => scenario.Server.GetRegisteredObject<Hero>(scenario.OwnerHeroId);

    private static TournamentSessionSnapshot Snapshot(string sessionId, int? lostRound)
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

        return new TournamentSessionSnapshot(sessionId: sessionId, missionInstanceId: "mission", townId: "town",
            sceneName: "arena", prizeItemId: "prize", phase: phase, revision: 1, bracketRevision: 1,
            currentMatchId: null, hostControllerId: QuestScenario.ControllerA, successorControllerIds: Array.Empty<string>(),
            contestants: new[] { owner }, spectatorControllerIds: Array.Empty<string>(),
            choices: Array.Empty<TournamentPlayerChoiceData>(), rounds: rounds, readyCount: 0, skipCount: 0,
            voterCount: 1, skipAllowed: false, isCompleted: false, winnerSlotId: null);
    }
}
