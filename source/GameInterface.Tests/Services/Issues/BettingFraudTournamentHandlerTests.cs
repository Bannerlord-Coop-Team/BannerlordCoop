using GameInterface.Services.Issues.Quests.BettingFraud;
using GameInterface.Services.Tournaments.Data;
using System;
using System.Linq;
using TaleWorlds.CampaignSystem.TournamentGames;
using Xunit;
using ConversationState = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudQuest.AfterTournamentConversationState;
using Directives = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudQuest.Directives;

namespace GameInterface.Tests.Services.Issues;

public class BettingFraudTournamentHandlerTests
{
    [Theory]
    [InlineData(2, Directives.LoseAt3RdRound, ConversationState.SmallReward)]
    [InlineData(3, Directives.LoseAt4ThRound, ConversationState.SmallReward)]
    [InlineData(0, Directives.LoseAt3RdRound, ConversationState.MinorOffense)]
    [InlineData(1, Directives.LoseAt3RdRound, ConversationState.MinorOffense)]
    [InlineData(2, Directives.LoseAt4ThRound, ConversationState.MinorOffense)]
    [InlineData(3, Directives.WinTheTournament, ConversationState.MinorOffense)]
    [InlineData(3, Directives.LoseAt3RdRound, ConversationState.MajorOffense)]
    public void AnEliminationIsJudgedAgainstTheDirectiveRound(int lostRound, Directives directive, ConversationState expected)
    {
        var snapshot = Snapshot(lostRound + 1, lostRound);

        Assert.Equal(expected, BettingFraudTournamentHandler.Classify(snapshot, "owner", directive));
    }

    [Theory]
    [InlineData(Directives.WinTheTournament, ConversationState.SmallReward)]
    [InlineData(Directives.LoseAt3RdRound, ConversationState.MajorOffense)]
    [InlineData(Directives.LoseAt4ThRound, ConversationState.MajorOffense)]
    public void WinningTheTournamentIsJudgedAgainstTheDirective(Directives directive, ConversationState expected)
    {
        var snapshot = Snapshot(4, null, completed: true);

        Assert.Equal(expected, BettingFraudTournamentHandler.Classify(snapshot, "owner", directive));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void TheOwnerIsNotJudgedWhileStillInTheTournament(int roundsPlayed)
    {
        var snapshot = Snapshot(roundsPlayed, null);

        Assert.Equal(ConversationState.None, BettingFraudTournamentHandler.Classify(snapshot, "owner", Directives.WinTheTournament));
    }

    [Fact]
    public void AnotherPlayersEliminationDoesNotJudgeTheOwner()
    {
        var snapshot = Snapshot(2, null, otherLostRound: 1);

        Assert.Equal(ConversationState.None, BettingFraudTournamentHandler.Classify(snapshot, "owner", Directives.LoseAt3RdRound));
        Assert.Equal(ConversationState.MinorOffense, BettingFraudTournamentHandler.Classify(snapshot, "other", Directives.LoseAt3RdRound));
    }

    [Fact]
    public void TheNpcReplacingADepartedOwnerIsNotJudged()
    {
        var snapshot = Snapshot(3, 2, replaced: true);

        Assert.Equal(ConversationState.None, BettingFraudTournamentHandler.Classify(snapshot, "owner", Directives.LoseAt3RdRound));
    }

    private static TournamentSessionSnapshot Snapshot(int roundsPlayed, int? lostRound, bool completed = false,
        bool replaced = false, int? otherLostRound = null)
    {
        var owner = new TournamentContestantData("owner-slot", replaced ? "npc" : "hero", 1,
            "owner", "Owner", true, replaced, false, null);
        var other = new TournamentContestantData("other-slot", "other-hero", 2,
            "other", "Other", true, false, false, null);
        var npc = new TournamentContestantData("npc-slot", "npc-hero", 3,
            null, "Npc", false, false, false, null);

        var rounds = Enumerable.Range(0, roundsPlayed).Select(index =>
        {
            var slots = new[] { "owner-slot", "other-slot", "npc-slot" }
                .Where(slot => !(slot == "owner-slot" && lostRound < index) && !(slot == "other-slot" && otherLostRound < index))
                .ToArray();
            var winners = slots.Where(slot => !(slot == "owner-slot" && lostRound == index) &&
                !(slot == "other-slot" && otherLostRound == index) && slot != "npc-slot").ToArray();
            var teams = slots.Select(slot => new TournamentTeamData("team-" + slot, new[] { slot }, 0,
                winners.Contains(slot), 0, null)).ToArray();
            var match = new TournamentMatchData("match-" + index, "round-" + index,
                (int)TournamentMatch.MatchState.Finished, 1, winners.Length, teams, winners);
            return new TournamentRoundData("round-" + index, index, 0, new[] { match });
        }).ToArray();

        return new TournamentSessionSnapshot("session", "mission", "town", "arena", "prize",
            completed ? TournamentSessionPhase.Completed : TournamentSessionPhase.AwaitingChoices,
            1, 1, null, "owner", Array.Empty<string>(), new[] { owner, other, npc },
            Array.Empty<string>(), Array.Empty<TournamentPlayerChoiceData>(), rounds, 1, 0, 1, false, completed,
            completed ? (lostRound == null ? "owner-slot" : "other-slot") : null);
    }
}
