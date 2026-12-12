using Common.Messaging;
using Common.Network;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Quests.BettingFraud;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Tournaments.Data;
using Moq;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem.TournamentGames;
using Xunit;
using ConversationState = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudQuest.AfterTournamentConversationState;
using Directives = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudQuest.Directives;

namespace GameInterface.Tests.Services.Issues;

public class BettingFraudTournamentJudgeTests
{
    private const string OwnerSlot = "owner-slot";
    private const string OtherSlot = "other-slot";
    private const string NpcSlot = "npc-slot";

    [Theory]
    [InlineData(2, Directives.LoseAt3RdRound, ConversationState.SmallReward)]
    [InlineData(3, Directives.LoseAt4ThRound, ConversationState.SmallReward)]
    [InlineData(1, Directives.LoseAt3RdRound, ConversationState.MinorOffense)]
    [InlineData(3, Directives.WinTheTournament, ConversationState.MinorOffense)]
    [InlineData(3, Directives.LoseAt3RdRound, ConversationState.MajorOffense)]
    public void AnEliminationIsJudgedAgainstTheDirectiveRound(int lostRoundIndex, Directives directive, ConversationState expected)
    {
        var snapshot = Snapshot(roundsPlayed: lostRoundIndex + 1, ownerLostRound: lostRoundIndex);

        Assert.Equal(expected, BettingFraudTournamentJudge.Classify(snapshot, "owner", directive));
    }

    [Theory]
    [InlineData(Directives.WinTheTournament, ConversationState.SmallReward)]
    [InlineData(Directives.LoseAt3RdRound, ConversationState.MajorOffense)]
    public void WinningTheTournamentIsJudgedAgainstTheDirective(Directives directive, ConversationState expected)
    {
        var snapshot = Snapshot(roundsPlayed: 4, ownerLostRound: null, isCompleted: true);

        Assert.Equal(expected, BettingFraudTournamentJudge.Classify(snapshot, "owner", directive));
    }

    [Fact]
    public void TheOwnerIsNotJudgedWhileStillInTheTournament()
    {
        var snapshot = Snapshot(roundsPlayed: 3, ownerLostRound: null);

        Assert.Equal(ConversationState.None, BettingFraudTournamentJudge.Classify(snapshot, "owner", Directives.WinTheTournament));
    }

    [Fact]
    public void AnEliminationWithoutABriefingIsNotJudged()
    {
        var snapshot = Snapshot(roundsPlayed: 3, ownerLostRound: 2);

        Assert.Equal(ConversationState.None, BettingFraudTournamentJudge.Classify(snapshot, "owner", Directives.None));
    }

    [Fact]
    public void AnotherPlayersEliminationDoesNotJudgeTheOwner()
    {
        var snapshot = Snapshot(roundsPlayed: 2, ownerLostRound: null, otherLostRound: 1);

        Assert.Equal(ConversationState.None, BettingFraudTournamentJudge.Classify(snapshot, "owner", Directives.LoseAt3RdRound));
        Assert.Equal(ConversationState.MinorOffense, BettingFraudTournamentJudge.Classify(snapshot, "other", Directives.LoseAt3RdRound));
    }

    [Fact]
    public void TheNpcReplacingADepartedOwnerIsNotJudged()
    {
        var snapshot = Snapshot(roundsPlayed: 3, ownerLostRound: 2, ownerReplaced: true);

        Assert.Equal(ConversationState.None, BettingFraudTournamentJudge.Classify(snapshot, "owner", Directives.LoseAt3RdRound));
    }

    [Fact]
    public void AMatchStillBeingFoughtIsNotJudgedAsALoss()
    {
        var slots = new List<string> { OwnerSlot, NpcSlot };
        var round = Round(0, slots, new List<string>(), TournamentMatch.MatchState.Started);
        var snapshot = Snapshot(new[] { round }, isCompleted: false, winnerSlotId: null, ownerReplaced: false);

        Assert.Equal(ConversationState.None, BettingFraudTournamentJudge.Classify(snapshot, "owner", Directives.LoseAt3RdRound));
    }

    [Fact]
    public void AFinishedMatchTheOwnerIsNotInIsNotTheirLoss()
    {
        var ownerMatch = Match("match-owner", "round-0", new List<string> { OwnerSlot, NpcSlot }, new List<string> { OwnerSlot });
        var otherMatch = Match("match-other", "round-0", new List<string> { OtherSlot, NpcSlot }, new List<string> { NpcSlot });
        var round = new TournamentRoundData(roundId: "round-0", roundIndex: 0, currentMatchIndex: 1,
            matches: new[] { ownerMatch, otherMatch });
        var snapshot = Snapshot(new[] { round }, isCompleted: false, winnerSlotId: null, ownerReplaced: false);

        Assert.Equal(ConversationState.None, BettingFraudTournamentJudge.Classify(snapshot, "owner", Directives.LoseAt3RdRound));
    }

    [Fact]
    public void ATournamentIsSettledOnceAndNeverWhenMarkedAtTheBriefing()
    {
        using var broker = new MessageBroker();
        using var judge = CreateJudge(broker);

        judge.MarkSettled("issue", new[] { "joined-before" });

        Assert.False(judge.TrySettle("issue", "joined-before"));
        Assert.True(judge.TrySettle("issue", "session"));
        Assert.False(judge.TrySettle("issue", "session"));
        Assert.True(judge.TrySettle("other-issue", "session"));
    }

    [Fact]
    public void AForgottenTournamentOrIssueCanBeSettledAgain()
    {
        using var broker = new MessageBroker();
        using var judge = CreateJudge(broker);
        judge.MarkSettled("issue", new[] { "session" });
        judge.MarkSettled("other-issue", new[] { "session" });

        judge.ForgetSession("session");

        Assert.True(judge.TrySettle("issue", "session"));
        Assert.True(judge.TrySettle("other-issue", "session"));

        judge.ForgetIssue("issue");

        Assert.True(judge.TrySettle("issue", "session"));
        Assert.False(judge.TrySettle("other-issue", "session"));
    }

    [Fact]
    public void ATournamentStillInProgressIsJudgedOnceItFinishes()
    {
        using var broker = new MessageBroker();
        using var judge = CreateJudge(broker);

        Assert.Equal(ConversationState.None,
            judge.JudgeSession("issue", Snapshot(roundsPlayed: 1, ownerLostRound: null), "owner", Directives.LoseAt3RdRound));
        Assert.Equal(ConversationState.SmallReward,
            judge.JudgeSession("issue", Snapshot(roundsPlayed: 3, ownerLostRound: 2), "owner", Directives.LoseAt3RdRound));
        Assert.Equal(ConversationState.None,
            judge.JudgeSession("issue", Snapshot(roundsPlayed: 3, ownerLostRound: 2), "owner", Directives.LoseAt3RdRound));
    }

    private static BettingFraudTournamentJudge CreateJudge(MessageBroker broker)
    {
        return new BettingFraudTournamentJudge(broker, Mock.Of<INetwork>(), Mock.Of<IObjectManager>(),
            Mock.Of<IIssueOwnerResolver>(), Mock.Of<IOutcomeDispatcher>(), Mock.Of<IPlayerManager>());
    }

    private static TournamentSessionSnapshot Snapshot(int roundsPlayed, int? ownerLostRound, bool isCompleted = false,
        bool ownerReplaced = false, int? otherLostRound = null)
    {
        var rounds = new List<TournamentRoundData>();
        for (var index = 0; index < roundsPlayed; index++)
        {
            var slots = new List<string> { NpcSlot };
            var winners = new List<string>();
            AddPlayerToRound(slots, winners, OwnerSlot, ownerLostRound, index);
            AddPlayerToRound(slots, winners, OtherSlot, otherLostRound, index);
            rounds.Add(Round(index, slots, winners, TournamentMatch.MatchState.Finished));
        }

        string winnerSlotId = null;
        if (isCompleted)
        {
            winnerSlotId = ownerLostRound == null ? OwnerSlot : OtherSlot;
        }

        return Snapshot(rounds.ToArray(), isCompleted, winnerSlotId, ownerReplaced);
    }

    private static TournamentSessionSnapshot Snapshot(TournamentRoundData[] rounds, bool isCompleted, string winnerSlotId,
        bool ownerReplaced)
    {
        var contestants = new[]
        {
            Contestant(OwnerSlot, controllerId: "owner", isHuman: true, isReplaced: ownerReplaced),
            Contestant(OtherSlot, controllerId: "other", isHuman: true, isReplaced: false),
            Contestant(NpcSlot, controllerId: null, isHuman: false, isReplaced: false),
        };

        var phase = isCompleted ? TournamentSessionPhase.Completed : TournamentSessionPhase.AwaitingChoices;
        return new TournamentSessionSnapshot(sessionId: "session", missionInstanceId: "mission", townId: "town",
            sceneName: "arena", prizeItemId: "prize", phase: phase, revision: 1, bracketRevision: 1,
            currentMatchId: null, hostControllerId: "owner", successorControllerIds: Array.Empty<string>(),
            contestants: contestants, spectatorControllerIds: Array.Empty<string>(),
            choices: Array.Empty<TournamentPlayerChoiceData>(), rounds: rounds, readyCount: 1, skipCount: 0,
            voterCount: 1, skipAllowed: false, isCompleted: isCompleted, winnerSlotId: winnerSlotId);
    }

    private static void AddPlayerToRound(List<string> slots, List<string> winners, string slot, int? lostRound, int round)
    {
        var stillIn = lostRound == null || lostRound >= round;
        if (!stillIn)
        {
            return;
        }

        slots.Add(slot);
        var won = lostRound != round;
        if (won)
        {
            winners.Add(slot);
        }
    }

    private static TournamentContestantData Contestant(string slotId, string controllerId, bool isHuman, bool isReplaced)
    {
        return new TournamentContestantData(slotId: slotId, characterId: slotId + "-hero", descriptorSeed: 1,
            controllerId: controllerId, displayName: slotId, isHuman: isHuman, isReplaced: isReplaced, isLord: false,
            displacedCharacterId: null);
    }

    private static TournamentRoundData Round(int index, List<string> slots, List<string> winners, TournamentMatch.MatchState state)
    {
        var match = Match("match-" + index, "round-" + index, slots, winners, state);
        return new TournamentRoundData(roundId: "round-" + index, roundIndex: index, currentMatchIndex: 0, matches: new[] { match });
    }

    private static TournamentMatchData Match(string matchId, string roundId, List<string> slots, List<string> winners,
        TournamentMatch.MatchState state = TournamentMatch.MatchState.Finished)
    {
        var teams = slots.ConvertAll(slot => new TournamentTeamData(teamId: "team-" + slot, participantSlotIds: new[] { slot },
            score: 0, isWinner: winners.Contains(slot), teamColor: 0, bannerCode: null));
        return new TournamentMatchData(matchId: matchId, roundId: roundId,
            state: (int)state, teamSize: 1, numberOfWinnerParticipants: winners.Count,
            teams: teams.ToArray(), winnerSlotIds: winners.ToArray());
    }
}
