using GameInterface.Services.Tournaments.Data;
using System;
using System.Linq;

namespace GameInterface.Services.Tournaments;

public interface ITournamentMatchResultBuilder
{
    TournamentMatchResultData Build(
        TournamentSessionSnapshot snapshot,
        TournamentSimulationInput input,
        string[] winnerTeamIds,
        long sequence);
}

public sealed class TournamentMatchResultBuilder : ITournamentMatchResultBuilder
{
    public TournamentMatchResultData Build(
        TournamentSessionSnapshot snapshot,
        TournamentSimulationInput input,
        string[] winnerTeamIds,
        long sequence)
    {
        var match = input.Match;
        string[] winnerSlotIds = winnerTeamIds
            .SelectMany(teamId => match.Teams.Single(team => team.TeamId == teamId).ParticipantSlotIds)
            .Take(input.WinnerParticipantCount)
            .ToArray();

        var scores = new TournamentTeamScoreData[match.Teams.Length];
        for (int i = 0; i < match.Teams.Length; i++)
        {
            TournamentTeamData team = match.Teams[i];
            int winnerIndex = Array.IndexOf(winnerTeamIds, team.TeamId);
            // Each match starts at zero. Losers score zero, and winners rank down from the number of winner teams.
            int score = winnerIndex < 0
                ? 0
                : winnerTeamIds.Length - winnerIndex;
            scores[i] = new TournamentTeamScoreData(team.TeamId, score);
        }

        return new TournamentMatchResultData(
            snapshot.SessionId,
            snapshot.CurrentMatchId,
            snapshot.Revision,
            snapshot.BracketRevision,
            sequence,
            winnerTeamIds,
            winnerSlotIds,
            scores);
    }
}
