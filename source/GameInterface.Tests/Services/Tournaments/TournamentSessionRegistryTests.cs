using GameInterface.Services.Tournaments;
using GameInterface.Services.Tournaments.Data;
using GameInterface.Services.Tournaments.Handlers;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem.TournamentGames;
using TaleWorlds.Core;
using TaleWorlds.Library;
using Xunit;

namespace GameInterface.Tests.Services.Tournaments;

public class TournamentSessionRegistryTests
{
    [Fact]
    public void HitProgressionRevision_AcceptsHitStampedBeforeSpectatorEntry()
    {
        var registry = new TournamentSessionRegistry();
        TournamentSessionSnapshot snapshot = CreateLiveSession(registry);
        long hitRevision = snapshot.Revision;

        Assert.Equal(TournamentMutationStatus.Applied, registry.TryRequestSpectate(
            snapshot.SessionId,
            snapshot.Revision,
            "late-spectator",
            out snapshot));
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryEnterMission(
            snapshot.SessionId,
            snapshot.Revision,
            "late-spectator",
            out snapshot));

        Assert.True(snapshot.Revision > hitRevision);
        Assert.True(TournamentSessionHandler.IsAcceptedProgressionRevision(
            snapshot.Revision,
            hitRevision));
        Assert.False(TournamentSessionHandler.IsAcceptedProgressionRevision(
            snapshot.Revision,
            snapshot.Revision + 1));
        Assert.False(TournamentSessionHandler.IsAcceptedProgressionRevision(
            snapshot.Revision,
            -1));
    }

    [Fact]
    public void Join_ReplacesLowestPriorityNonLordBeforeLord()
    {
        var registry = new TournamentSessionRegistry();
        TournamentSessionSnapshot snapshot = CreateSession(registry, "session-1", "town-1");

        var status = registry.TryJoin(
            snapshot.SessionId,
            snapshot.Revision,
            "player-1",
            "player-character",
            "Player One",
            500,
            true,
            out snapshot);

        Assert.Equal(TournamentMutationStatus.Applied, status);
        TournamentContestantData player = Assert.Single(snapshot.Contestants.Where(contestant => contestant.IsHuman));
        Assert.Equal("session-1:slot:14", player.SlotId);
        Assert.Equal("npc-14", player.DisplacedCharacterId);
        Assert.False(snapshot.Contestants.Single(contestant => contestant.SlotId == "session-1:slot:15").IsHuman);
    }

    [Fact]
    public void Join_RejectsSeventeenthHuman()
    {
        var registry = new TournamentSessionRegistry();
        TournamentSessionSnapshot snapshot = CreateSession(registry, "session-1", "town-1");

        for (int i = 0; i < TournamentSessionRegistry.MaximumCompetitorCount; i++)
        {
            Assert.Equal(TournamentMutationStatus.Applied, registry.TryJoin(
                snapshot.SessionId,
                snapshot.Revision,
                $"player-{i}",
                $"player-character-{i}",
                $"Player {i}",
                500 + i,
                false,
                out snapshot));
        }

        Assert.Equal(TournamentMutationStatus.Full, registry.TryJoin(
            snapshot.SessionId,
            snapshot.Revision,
            "player-17",
            "player-character-17",
            "Player 17",
            999,
            false,
            out _));
    }

    [Fact]
    public void LastPreparationLeave_RemovesSessionAndRestoresNativeTournamentAvailability()
    {
        var registry = new TournamentSessionRegistry();
        TournamentSessionSnapshot snapshot = CreateSession(registry, "session-1", "town-1");
        registry.TryJoin(
            snapshot.SessionId,
            snapshot.Revision,
            "player-1",
            "player-character",
            "Player One",
            500,
            false,
            out snapshot);

        var status = registry.TryLeavePreparation(
            snapshot.SessionId,
            snapshot.Revision,
            "player-1",
            out var removedSnapshot,
            out var removed);

        Assert.Equal(TournamentMutationStatus.Applied, status);
        Assert.True(removed);
        Assert.Null(removedSnapshot);
        Assert.False(registry.TryGetByTown("town-1", out _));
    }

    [Fact]
    public void Registry_AllowsConcurrentSessionsInDifferentTowns()
    {
        var registry = new TournamentSessionRegistry();

        CreateSession(registry, "session-1", "town-1");
        CreateSession(registry, "session-2", "town-2");

        Assert.Equal(2, registry.GetAll().Length);
        Assert.True(registry.TryGetByTown("town-1", out var first));
        Assert.True(registry.TryGetByTown("town-2", out var second));
        Assert.NotEqual(first.SessionId, second.SessionId);
    }

    [Fact]
    public void StaleRevision_DoesNotMutateSession()
    {
        var registry = new TournamentSessionRegistry();
        TournamentSessionSnapshot snapshot = CreateSession(registry, "session-1", "town-1");
        registry.TryJoin(
            snapshot.SessionId,
            snapshot.Revision,
            "player-1",
            "player-character",
            "Player One",
            500,
            false,
            out snapshot);

        var status = registry.TryJoin(
            snapshot.SessionId,
            snapshot.Revision - 1,
            "player-2",
            "player-character-2",
            "Player Two",
            501,
            false,
            out var canonical);

        Assert.Equal(TournamentMutationStatus.StaleRevision, status);
        Assert.Equal(snapshot.Revision, canonical.Revision);
        Assert.Single(canonical.Contestants.Where(contestant => contestant.IsHuman));
    }

    [Fact]
    public void HumanMatch_DisablesSkipAndRequiresAllVotersReady()
    {
        var registry = new TournamentSessionRegistry();
        TournamentSessionSnapshot snapshot = CreateStartedSession(registry, humanInMatch: true);

        Assert.False(snapshot.SkipAllowed);
        Assert.Equal(TournamentMutationStatus.InvalidChoice, registry.TryChoose(
            snapshot.SessionId,
            snapshot.Revision,
            snapshot.CurrentMatchId,
            "player-2",
            TournamentPlayerChoice.Skip,
            out _,
            out _));

        Assert.Equal(TournamentMutationStatus.InvalidChoice, registry.TryChoose(
            snapshot.SessionId,
            snapshot.Revision,
            snapshot.CurrentMatchId,
            "player-1",
            TournamentPlayerChoice.Watch,
            out _,
            out _));

        Assert.Equal(TournamentMutationStatus.Applied, registry.TryChoose(
            snapshot.SessionId,
            snapshot.Revision,
            snapshot.CurrentMatchId,
            "player-1",
            TournamentPlayerChoice.Join,
            out snapshot,
            out var firstOutcome));
        Assert.Equal(TournamentBallotOutcome.Open, firstOutcome);

        Assert.Equal(TournamentMutationStatus.Applied, registry.TryChoose(
            snapshot.SessionId,
            snapshot.Revision,
            snapshot.CurrentMatchId,
            "player-2",
            TournamentPlayerChoice.Watch,
            out snapshot,
            out var outcome));
        Assert.Equal(TournamentBallotOutcome.StartLiveMatch, outcome);
        Assert.Equal(TournamentSessionPhase.LiveMatch, snapshot.Phase);
    }

    [Fact]
    public void WatchingAnAbsentEntrant_KeepsTheBallotOpen()
    {
        var registry = new TournamentSessionRegistry();
        var snapshot = CreateStartedSession(registry, humanInMatch: true);
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryDisconnect(
            snapshot.SessionId, snapshot.Revision, "player-1", out snapshot, out _));
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryRequestSpectate(
            snapshot.SessionId, snapshot.Revision, "spectator", out snapshot));
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryChoose(
            snapshot.SessionId, snapshot.Revision, snapshot.CurrentMatchId, "player-2",
            TournamentPlayerChoice.Watch, out snapshot, out _));

        Assert.Equal(TournamentMutationStatus.Applied, registry.TryChoose(
            snapshot.SessionId, snapshot.Revision, snapshot.CurrentMatchId, "spectator",
            TournamentPlayerChoice.Watch, out snapshot, out var outcome));
        Assert.Equal(TournamentBallotOutcome.Open, outcome);
        Assert.Equal(TournamentSessionPhase.AwaitingChoices, snapshot.Phase);
        Assert.Equal(snapshot.VoterCount, snapshot.ReadyCount);
    }

    [Theory]
    [InlineData(2, 1, 1, 1, 1, 1, true)]
    [InlineData(2, 1, 1, 2, 1, 0, false)]
    [InlineData(4, 1, 2, 2, 2, 2, true)]
    [InlineData(4, 1, 2, 3, 2, 1, false)]
    [InlineData(2, 2, 2, 1, 1, 1, true)]
    [InlineData(4, 2, 4, 2, 2, 2, true)]
    public void SkipRequiresEnoughTeamsWithoutAbsentEntrants(
        int teamCount,
        int teamSize,
        int winnerParticipants,
        int absentTeamCount,
        int winnerTeamCount,
        int eligibleTeamCount,
        bool skipAllowed)
    {
        var registry = new TournamentSessionRegistry();
        var snapshot = CreateStartedSession(registry, (teamCount, teamSize, winnerParticipants), absentTeamCount);
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryRequestSpectate(
            snapshot.SessionId, snapshot.Revision, "spectator", out snapshot));
        var entrants = snapshot.Contestants.Where(contestant => contestant.IsHuman).ToArray();
        foreach (var entrant in entrants)
        {
            Assert.Equal(TournamentMutationStatus.Applied, registry.TryDisconnect(
                snapshot.SessionId, snapshot.Revision, entrant.ControllerId, out snapshot, out _));
        }

        Assert.Equal(skipAllowed, snapshot.SkipAllowed);
        Assert.True(registry.TryGetSimulationInput(snapshot.SessionId, snapshot.Revision, out var input));
        Assert.Equal(skipAllowed, input.HasEnoughEligibleTeams);
        Assert.Equal(winnerTeamCount, input.WinnerTeamCount);
        Assert.Equal(eligibleTeamCount, input.EligibleTeams.Length);
        Assert.Equal(Enumerable.Range(absentTeamCount + 1, eligibleTeamCount).Select(team => $"team-{team}"),
            input.EligibleTeams.Select(team => team.TeamId));
        var status = registry.TryChoose(snapshot.SessionId, snapshot.Revision, snapshot.CurrentMatchId, "spectator",
            TournamentPlayerChoice.Skip, out _, out var outcome);
        Assert.Equal(skipAllowed ? TournamentMutationStatus.Applied : TournamentMutationStatus.InvalidChoice, status);
        Assert.Equal(skipAllowed ? TournamentBallotOutcome.SimulateMatch : TournamentBallotOutcome.Open, outcome);
    }

    [Fact]
    public void DisconnectLoss_CanBeTakenOnceBeforeTheBracketCompletes()
    {
        var registry = new TournamentSessionRegistry();
        var snapshot = ResolveMatchWithAbsentEntrant(registry, complete: false);

        AssertDisconnectLossCanBeTakenOnce(registry, snapshot);
    }

    [Fact]
    public void DisconnectLoss_SurvivesFinalRetirement()
    {
        var registry = new TournamentSessionRegistry();
        var snapshot = ResolveMatchWithAbsentEntrant(registry, complete: true);
        Assert.True(registry.Remove(snapshot.SessionId));

        AssertDisconnectLossCanBeTakenOnce(registry, snapshot);
    }

    private static TournamentSessionSnapshot ResolveMatchWithAbsentEntrant(
        TournamentSessionRegistry registry, bool complete)
    {
        var snapshot = CreateStartedSession(registry, humanInMatch: true);
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryRequestSpectate(
            snapshot.SessionId, snapshot.Revision, "spectator", out snapshot));
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryDisconnect(
            snapshot.SessionId, snapshot.Revision, "player-1", out snapshot, out _));
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryDisconnect(
            snapshot.SessionId, snapshot.Revision, "player-2", out snapshot, out _));
        Assert.False(registry.TryTakeDisconnectLoss("player-1", out _));
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryChoose(
            snapshot.SessionId, snapshot.Revision, snapshot.CurrentMatchId, "spectator",
            TournamentPlayerChoice.Skip, out snapshot, out var outcome));
        Assert.Equal(TournamentBallotOutcome.SimulateMatch, outcome);

        return ApplyFinishedMatch(registry, snapshot, complete);
    }

    private static void AssertDisconnectLossCanBeTakenOnce(
        TournamentSessionRegistry registry, TournamentSessionSnapshot snapshot)
    {
        Assert.True(registry.TryTakeDisconnectLoss("player-1", out var townId));
        Assert.Equal(snapshot.TownId, townId);
        Assert.False(registry.TryTakeDisconnectLoss("player-1", out _));
    }

    [Fact]
    public void EliminatedAbsentEntrant_NoLongerReservesBracket()
    {
        var registry = new TournamentSessionRegistry();
        var snapshot = CreateStartedSession(registry, humanInMatch: true);
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryLeaveActive(
            snapshot.SessionId, snapshot.Revision, "player-2", 900, "Tournament Recruit", out snapshot, out _));
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryEnterMission(
            snapshot.SessionId, snapshot.Revision, "player-1", out snapshot));
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryChoose(
            snapshot.SessionId, snapshot.Revision, snapshot.CurrentMatchId, "player-1",
            TournamentPlayerChoice.Join, out snapshot, out var ready));
        Assert.Equal(TournamentBallotOutcome.StartLiveMatch, ready);
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryDisconnect(
            snapshot.SessionId, snapshot.Revision, "player-1", out snapshot, out var disconnect));
        Assert.Equal(TournamentBallotOutcome.SimulateMatch, disconnect);
        snapshot = ApplyFinishedMatch(registry, snapshot, complete: false);

        Assert.Equal(TournamentMutationStatus.Applied, registry.TryBeginEmptySimulation(
            snapshot.SessionId, snapshot.Revision, out snapshot));
        Assert.True(registry.TryGetSimulationInput(snapshot.SessionId, snapshot.Revision, out var input));
        Assert.Equal("next-match", input.Match.MatchId);
    }

    private static TournamentSessionSnapshot ApplyFinishedMatch(
        TournamentSessionRegistry registry, TournamentSessionSnapshot snapshot, bool complete)
    {
        var match = snapshot.Rounds[0].Matches[0];
        var winners = match.Teams[1].ParticipantSlotIds;
        var finished = new TournamentMatchData(match.MatchId, match.RoundId, (int)TournamentMatch.MatchState.Finished,
            match.TeamSize, match.NumberOfWinnerParticipants, match.Teams, winners, match.QualificationMode);
        var rounds = new List<TournamentRoundData>
        {
            new(match.RoundId, 0, 0, new[] { finished })
        };
        string nextMatchId = null;
        if (!complete)
        {
            nextMatchId = "next-match";
            var nextTeams = new[]
            {
                match.Teams[1],
                new TournamentTeamData("next-opponent", new[] { "session-1:slot:2" }, 0, false, 3, null)
            };
            var nextMatch = new TournamentMatchData(nextMatchId, "round-2", (int)TournamentMatch.MatchState.Ready,
                match.TeamSize, match.NumberOfWinnerParticipants, nextTeams, Array.Empty<string>(), match.QualificationMode);
            rounds.Add(new TournamentRoundData(nextMatch.RoundId, 1, 0, new[] { nextMatch }));
        }
        var scores = snapshot.Contestants.ToDictionary(contestant => contestant.SlotId, contestant => contestant.Score);
        var result = new TournamentMatchResultData(snapshot.SessionId, match.MatchId, snapshot.Revision,
            snapshot.BracketRevision, 1, new[] { match.Teams[1].TeamId }, winners, Array.Empty<TournamentTeamScoreData>());
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryApplyMatchResult(result, snapshot.HostControllerId,
            rounds.ToArray(), scores, nextMatchId, complete ? winners[0] : null, complete,
            out snapshot, out var disconnectedLosers));
        Assert.Equal(new[] { "player-1" }, disconnectedLosers);
        return snapshot;
    }

    [Fact]
    public void LateSpectator_JoinsOpenBallotImmediately()
    {
        var registry = new TournamentSessionRegistry();
        TournamentSessionSnapshot snapshot = CreateStartedSession(registry, humanInMatch: false);

        Assert.Equal(TournamentMutationStatus.Applied, registry.TryRequestSpectate(
            snapshot.SessionId,
            snapshot.Revision,
            "spectator",
            out snapshot));
        Assert.Equal(3, snapshot.VoterCount);
        Assert.Contains("spectator", snapshot.SpectatorControllerIds);

        Assert.Equal(TournamentMutationStatus.Applied, registry.TryChoose(
            snapshot.SessionId,
            snapshot.Revision,
            snapshot.CurrentMatchId,
            "spectator",
            TournamentPlayerChoice.Watch,
            out snapshot,
            out var outcome));
        Assert.Equal(TournamentBallotOutcome.Open, outcome);
        Assert.Equal(1, snapshot.ReadyCount);

        Assert.Equal(TournamentMutationStatus.Applied, registry.TryEnterMission(
            snapshot.SessionId,
            snapshot.Revision,
            "spectator",
            out snapshot));

        Assert.Equal(3, snapshot.VoterCount);
        Assert.Contains("spectator", snapshot.SpectatorControllerIds);
        Assert.Equal("spectator", snapshot.HostControllerId);
    }

    [Fact]
    public void ConcurrentMissionEntries_AcceptSameStartingRevision()
    {
        var registry = new TournamentSessionRegistry();
        TournamentSessionSnapshot snapshot = CreateStartedSession(registry, humanInMatch: true);
        long startingRevision = snapshot.Revision;

        Assert.Equal(TournamentMutationStatus.Applied, registry.TryEnterMission(
            snapshot.SessionId,
            startingRevision,
            "player-1",
            out snapshot));
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryEnterMission(
            snapshot.SessionId,
            startingRevision,
            "player-2",
            out snapshot));

        Assert.Equal("player-1", snapshot.HostControllerId);
        Assert.Contains("player-2", snapshot.SuccessorControllerIds);
    }

    [Fact]
    public void ChoicesRemainMutableUntilUnanimousSkip()
    {
        var registry = new TournamentSessionRegistry();
        TournamentSessionSnapshot snapshot = CreateStartedSession(registry, humanInMatch: false);

        registry.TryChoose(
            snapshot.SessionId,
            snapshot.Revision,
            snapshot.CurrentMatchId,
            "player-1",
            TournamentPlayerChoice.Skip,
            out snapshot,
            out _);
        registry.TryChoose(
            snapshot.SessionId,
            snapshot.Revision,
            snapshot.CurrentMatchId,
            "player-1",
            TournamentPlayerChoice.Watch,
            out snapshot,
            out _);
        registry.TryChoose(
            snapshot.SessionId,
            snapshot.Revision,
            snapshot.CurrentMatchId,
            "player-2",
            TournamentPlayerChoice.Skip,
            out snapshot,
            out var mixedOutcome);

        Assert.Equal(TournamentBallotOutcome.Open, mixedOutcome);
        Assert.Equal(TournamentSessionPhase.AwaitingChoices, snapshot.Phase);

        registry.TryChoose(
            snapshot.SessionId,
            snapshot.Revision,
            snapshot.CurrentMatchId,
            "player-1",
            TournamentPlayerChoice.Skip,
            out snapshot,
            out var outcome);
        Assert.Equal(TournamentBallotOutcome.SimulateMatch, outcome);
        Assert.Equal(TournamentSessionPhase.SimulatingMatch, snapshot.Phase);
    }

    [Fact]
    public void ConcurrentChoices_AcceptSameStartingRevision()
    {
        var registry = new TournamentSessionRegistry();
        TournamentSessionSnapshot snapshot = CreateStartedSession(registry, humanInMatch: true);
        long startingRevision = snapshot.Revision;

        Assert.Equal(TournamentMutationStatus.Applied, registry.TryChoose(
            snapshot.SessionId,
            startingRevision,
            snapshot.CurrentMatchId,
            "player-1",
            TournamentPlayerChoice.Join,
            out snapshot,
            out var firstOutcome));
        Assert.Equal(TournamentBallotOutcome.Open, firstOutcome);

        Assert.Equal(TournamentMutationStatus.Applied, registry.TryChoose(
            snapshot.SessionId,
            startingRevision,
            snapshot.CurrentMatchId,
            "player-2",
            TournamentPlayerChoice.Watch,
            out snapshot,
            out var secondOutcome));
        Assert.Equal(TournamentBallotOutcome.StartLiveMatch, secondOutcome);
        Assert.Equal(2, snapshot.ReadyCount);
    }

    [Fact]
    public void ActiveLeave_PermanentlyReplacesHumanAndPromotesHostSuccessor()
    {
        var registry = new TournamentSessionRegistry();
        TournamentSessionSnapshot snapshot = CreateStartedSession(registry, humanInMatch: true);
        registry.TryEnterMission(snapshot.SessionId, snapshot.Revision, "player-1", out snapshot);
        registry.TryEnterMission(snapshot.SessionId, snapshot.Revision, "player-2", out snapshot);

        Assert.Equal("player-1", snapshot.HostControllerId);
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryLeaveActive(
            snapshot.SessionId,
            snapshot.Revision,
            "player-1",
            900,
            "Tournament Recruit",
            out snapshot,
            out _));

        Assert.Equal("player-2", snapshot.HostControllerId);
        TournamentContestantData replacement = snapshot.Contestants.Single(contestant => contestant.IsReplaced);
        Assert.Equal("basic-troop", replacement.CharacterId);
        Assert.Null(replacement.ControllerId);
        Assert.False(replacement.IsHuman);
    }

    [Fact]
    public void ActiveLeave_AfterTwoHostMigrations_PersistsCanonicalManifestAuthorityRevision()
    {
        var registry = new TournamentSessionRegistry();
        TournamentSessionSnapshot snapshot = CreateStartedSession(registry, humanInMatch: true);
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryRequestSpectate(
            snapshot.SessionId,
            snapshot.Revision,
            "player-3",
            out snapshot));
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryEnterMission(
            snapshot.SessionId, snapshot.Revision, "player-1", out snapshot));
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryEnterMission(
            snapshot.SessionId, snapshot.Revision, "player-2", out snapshot));
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryEnterMission(
            snapshot.SessionId, snapshot.Revision, "player-3", out snapshot));
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryChoose(
            snapshot.SessionId, snapshot.Revision, snapshot.CurrentMatchId, "player-1",
            TournamentPlayerChoice.Join, out snapshot, out _));
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryChoose(
            snapshot.SessionId, snapshot.Revision, snapshot.CurrentMatchId, "player-2",
            TournamentPlayerChoice.Watch, out snapshot, out _));
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryChoose(
            snapshot.SessionId, snapshot.Revision, snapshot.CurrentMatchId, "player-3",
            TournamentPlayerChoice.Watch, out snapshot, out _));
        Assert.Equal(TournamentSessionPhase.LiveMatch, snapshot.Phase);

        TournamentSpawnManifestData original = CreateManifest(
            snapshot,
            snapshot.Revision,
            snapshot.BracketRevision);
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryStoreSpawnManifest(
            original,
            "player-1",
            out _));

        Assert.Equal(TournamentMutationStatus.Applied, registry.TryLeaveActive(
            snapshot.SessionId,
            snapshot.Revision,
            "player-1",
            900,
            "Tournament Recruit",
            out snapshot,
            out _));
        Assert.Equal("player-2", snapshot.HostControllerId);
        Assert.True(registry.TryGetSpawnManifest(snapshot.SessionId, out var firstMigration));
        Assert.Equal(snapshot.Revision, firstMigration.Revision);
        Assert.All(firstMigration.Agents, data => Assert.Equal("player-2", data.ControllerId));
        Assert.All(firstMigration.Agents, data => Assert.Equal(1, data.AuthorityRevision));

        Assert.Equal(TournamentMutationStatus.Applied, registry.TryLeaveActive(
            snapshot.SessionId,
            snapshot.Revision,
            "player-2",
            901,
            "Tournament Recruit",
            out snapshot,
            out _));
        Assert.Equal("player-3", snapshot.HostControllerId);
        Assert.True(registry.TryGetSpawnManifest(snapshot.SessionId, out var rejoinManifest));
        Assert.Equal(snapshot.Revision, rejoinManifest.Revision);
        Assert.All(rejoinManifest.Agents, data => Assert.Equal("player-3", data.ControllerId));
        Assert.All(rejoinManifest.Agents, data => Assert.Equal(2, data.AuthorityRevision));
    }

    [Fact]
    public void SpawnManifest_RejectsSessionOrBracketRevisionMismatch()
    {
        var registry = new TournamentSessionRegistry();
        TournamentSessionSnapshot snapshot = CreateLiveSession(registry);
        TournamentSpawnManifestData valid = CreateManifest(snapshot, snapshot.Revision, snapshot.BracketRevision);

        Assert.Equal(TournamentMutationStatus.StaleRevision, registry.TryStoreSpawnManifest(
            CreateManifest(snapshot, snapshot.Revision - 1, snapshot.BracketRevision),
            snapshot.HostControllerId,
            out _));
        Assert.Equal(TournamentMutationStatus.Rejected, registry.TryStoreSpawnManifest(
            CreateManifest(snapshot, snapshot.Revision, snapshot.BracketRevision + 1),
            snapshot.HostControllerId,
            out _));
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryStoreSpawnManifest(
            valid,
            snapshot.HostControllerId,
            out _));
    }

    [Fact]
    public void Join_RejectsControllerAlreadyCompetingInAnotherTown()
    {
        var registry = new TournamentSessionRegistry();
        TournamentSessionSnapshot first = CreateSession(registry, "session-1", "town-1");
        TournamentSessionSnapshot second = CreateSession(registry, "session-2", "town-2");

        Assert.Equal(TournamentMutationStatus.Applied, registry.TryJoin(
            first.SessionId,
            first.Revision,
            "player-1",
            "player-character",
            "Player One",
            500,
            false,
            out first));
        Assert.Equal(TournamentMutationStatus.Rejected, registry.TryJoin(
            second.SessionId,
            second.Revision,
            "player-1",
            "player-character",
            "Player One",
            500,
            false,
            out second));
        Assert.DoesNotContain(second.Contestants, contestant => contestant.IsHuman);
    }

    [Fact]
    public void ForceSimulation_PreservesHumanSlotsForOrderlyShutdown()
    {
        var registry = new TournamentSessionRegistry();
        TournamentSessionSnapshot snapshot = CreateStartedSession(registry, humanInMatch: true);

        Assert.Equal(TournamentMutationStatus.Applied, registry.TryForceSimulation(
            snapshot.SessionId,
            snapshot.Revision,
            out snapshot));

        Assert.Equal(TournamentSessionPhase.SimulatingMatch, snapshot.Phase);
        Assert.Equal(2, snapshot.Contestants.Count(contestant => contestant.IsHuman));
        Assert.DoesNotContain(snapshot.Contestants, contestant => contestant.IsReplaced);
    }

    [Fact]
    public void ActiveLeave_ReevaluatesDepartureDenominator()
    {
        var registry = new TournamentSessionRegistry();
        TournamentSessionSnapshot snapshot = CreateStartedSession(registry, humanInMatch: false);
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryChoose(
            snapshot.SessionId,
            snapshot.Revision,
            snapshot.CurrentMatchId,
            "player-1",
            TournamentPlayerChoice.Skip,
            out snapshot,
            out _));

        Assert.Equal(TournamentMutationStatus.Applied, registry.TryLeaveActive(
            snapshot.SessionId,
            snapshot.Revision,
            "player-2",
            900,
            "Tournament Recruit",
            out snapshot,
            out var outcome));

        Assert.Equal(TournamentBallotOutcome.SimulateMatch, outcome);
        Assert.Equal(TournamentSessionPhase.SimulatingMatch, snapshot.Phase);
    }

    [Fact]
    public void MatchResult_PersistsCanonicalContestantScores()
    {
        var registry = new TournamentSessionRegistry();
        TournamentSessionSnapshot snapshot = CreateLiveSession(registry);
        var scores = snapshot.Contestants.ToDictionary(
            contestant => contestant.SlotId,
            contestant => contestant.SlotId == snapshot.Contestants[0].SlotId ? 7 : contestant.Score);
        var result = new TournamentMatchResultData(
            snapshot.SessionId,
            snapshot.CurrentMatchId,
            snapshot.Revision,
            snapshot.BracketRevision,
            1,
            new[] { snapshot.Rounds[0].Matches[0].Teams[0].TeamId },
            snapshot.Rounds[0].Matches[0].Teams[0].ParticipantSlotIds,
            new[]
            {
                new TournamentTeamScoreData(snapshot.Rounds[0].Matches[0].Teams[0].TeamId, 1),
                new TournamentTeamScoreData(snapshot.Rounds[0].Matches[0].Teams[1].TeamId, 0)
            });

        Assert.Equal(TournamentMutationStatus.Applied, registry.TryApplyMatchResult(
            result,
            snapshot.HostControllerId,
            snapshot.Rounds,
            scores,
            "next-match",
            null,
            false,
            out snapshot,
            out _));
        Assert.Equal(7, snapshot.Contestants[0].Score);
    }

    [Fact]
    public void MatchResult_RejectsBracketRevisionMismatch()
    {
        var registry = new TournamentSessionRegistry();
        TournamentSessionSnapshot snapshot = CreateLiveSession(registry);
        var result = new TournamentMatchResultData(
            snapshot.SessionId,
            snapshot.CurrentMatchId,
            snapshot.Revision,
            snapshot.BracketRevision + 1,
            1,
            new[] { snapshot.Rounds[0].Matches[0].Teams[0].TeamId },
            snapshot.Rounds[0].Matches[0].Teams[0].ParticipantSlotIds,
            Array.Empty<TournamentTeamScoreData>());

        Assert.Equal(TournamentMutationStatus.Rejected, registry.TryApplyMatchResult(
            result,
            snapshot.HostControllerId,
            snapshot.Rounds,
            new Dictionary<string, int>(),
            null,
            null,
            false,
            out _,
            out _));
    }

    [Fact]
    public void Start_ClosesRosterAgainstLateJoin()
    {
        var registry = new TournamentSessionRegistry();
        TournamentSessionSnapshot snapshot = CreateStartedSession(registry, humanInMatch: true);

        Assert.Equal(TournamentMutationStatus.InvalidPhase, registry.TryJoin(
            snapshot.SessionId,
            snapshot.Revision,
            "late-player",
            "late-character",
            "Late Player",
            700,
            false,
            out _));
    }

    [Fact]
    public void ActiveLeave_DoesNotReplaceSameControllerTwice()
    {
        var registry = new TournamentSessionRegistry();
        TournamentSessionSnapshot snapshot = CreateStartedSession(registry, humanInMatch: true);

        Assert.Equal(TournamentMutationStatus.Applied, registry.TryLeaveActive(
            snapshot.SessionId,
            snapshot.Revision,
            "player-1",
            900,
            "Tournament Recruit",
            out snapshot,
            out _));
        Assert.Equal(TournamentMutationStatus.NoChange, registry.TryLeaveActive(
            snapshot.SessionId,
            snapshot.Revision,
            "player-1",
            901,
            "Another Recruit",
            out snapshot,
            out _));

        Assert.Single(snapshot.Contestants.Where(contestant => contestant.IsReplaced));
    }

    [Fact]
    public void ActiveLeave_SpectatorDuringLiveMatch_DropsFromSession()
    {
        var registry = new TournamentSessionRegistry();
        TournamentSessionSnapshot snapshot = CreateStartedSession(registry, humanInMatch: true);
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryRequestSpectate(
            snapshot.SessionId, snapshot.Revision, "spectator", out snapshot));
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryEnterMission(
            snapshot.SessionId, snapshot.Revision, "player-1", out snapshot));
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryEnterMission(
            snapshot.SessionId, snapshot.Revision, "player-2", out snapshot));
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryChoose(
            snapshot.SessionId, snapshot.Revision, snapshot.CurrentMatchId, "player-1",
            TournamentPlayerChoice.Join, out snapshot, out _));
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryChoose(
            snapshot.SessionId, snapshot.Revision, snapshot.CurrentMatchId, "player-2",
            TournamentPlayerChoice.Watch, out snapshot, out _));
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryChoose(
            snapshot.SessionId, snapshot.Revision, snapshot.CurrentMatchId, "spectator",
            TournamentPlayerChoice.Watch, out snapshot, out _));
        Assert.Equal(TournamentSessionPhase.LiveMatch, snapshot.Phase);
        Assert.Contains("spectator", snapshot.SpectatorControllerIds);

        TournamentMutationStatus status = registry.TryLeaveActive(
            snapshot.SessionId,
            snapshot.Revision,
            "spectator",
            900,
            "Tournament Recruit",
            out snapshot,
            out var outcome);

        Assert.Equal(TournamentMutationStatus.Applied, status);
        Assert.Equal(TournamentBallotOutcome.Open, outcome);
        Assert.DoesNotContain("spectator", snapshot.SpectatorControllerIds);
        Assert.Equal(TournamentSessionPhase.LiveMatch, snapshot.Phase);
        Assert.Equal(2, snapshot.Contestants.Count(contestant => contestant.IsHuman));
        Assert.DoesNotContain(snapshot.Contestants, contestant => contestant.IsReplaced);
    }

    [Fact]
    public void Disconnect_WatchingEntrantDuringLiveMatch_KeepsFightRunning()
    {
        var registry = new TournamentSessionRegistry();
        var snapshot = CreateLiveSession(registry);

        Assert.Equal(TournamentMutationStatus.Applied, registry.TryDisconnect(
            snapshot.SessionId, snapshot.Revision, "player-2", out snapshot, out var outcome));

        Assert.Equal(TournamentBallotOutcome.Open, outcome);
        Assert.Equal(TournamentSessionPhase.LiveMatch, snapshot.Phase);
        Assert.Equal("player-1", snapshot.HostControllerId);
    }

    [Fact]
    public void Disconnect_OnlyMissionHostWatchingNpcMatch_SimulatesMatch()
    {
        var registry = new TournamentSessionRegistry();
        var snapshot = CreateStartedSession(registry, humanInMatch: false);
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryEnterMission(
            snapshot.SessionId, snapshot.Revision, "player-1", out snapshot));
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryChoose(
            snapshot.SessionId, snapshot.Revision, snapshot.CurrentMatchId, "player-1",
            TournamentPlayerChoice.Watch, out snapshot, out _));
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryChoose(
            snapshot.SessionId, snapshot.Revision, snapshot.CurrentMatchId, "player-2",
            TournamentPlayerChoice.Watch, out snapshot, out _));
        Assert.Equal(TournamentSessionPhase.LiveMatch, snapshot.Phase);
        Assert.Equal("player-1", snapshot.HostControllerId);
        Assert.Empty(snapshot.SuccessorControllerIds);

        Assert.Equal(TournamentMutationStatus.Applied, registry.TryDisconnect(
            snapshot.SessionId, snapshot.Revision, "player-1", out snapshot, out var outcome));

        Assert.Equal(TournamentBallotOutcome.SimulateMatch, outcome);
        Assert.Equal(TournamentSessionPhase.SimulatingMatch, snapshot.Phase);
    }

    [Fact]
    public void MatchResult_RejectsAuthenticatedNonHost()
    {
        var registry = new TournamentSessionRegistry();
        TournamentSessionSnapshot snapshot = CreateLiveSession(registry);
        var result = new TournamentMatchResultData(
            snapshot.SessionId,
            snapshot.CurrentMatchId,
            snapshot.Revision,
            snapshot.BracketRevision,
            1,
            new[] { snapshot.Rounds[0].Matches[0].Teams[0].TeamId },
            snapshot.Rounds[0].Matches[0].Teams[0].ParticipantSlotIds,
            new[]
            {
                new TournamentTeamScoreData(snapshot.Rounds[0].Matches[0].Teams[0].TeamId, 1),
                new TournamentTeamScoreData(snapshot.Rounds[0].Matches[0].Teams[1].TeamId, 0)
            });
        Dictionary<string, int> scores = snapshot.Contestants.ToDictionary(
            contestant => contestant.SlotId,
            contestant => contestant.Score);

        Assert.Equal(TournamentMutationStatus.Rejected, registry.TryApplyMatchResult(
            result,
            "player-2",
            snapshot.Rounds,
            scores,
            null,
            null,
            true,
            out _,
            out _));
    }

    [Fact]
    public void Remove_AllowsSequentialSessionInSameTown()
    {
        var registry = new TournamentSessionRegistry();
        TournamentSessionSnapshot first = CreateSession(registry, "session-1", "town-1");

        Assert.True(registry.Remove(first.SessionId));
        TournamentSessionSnapshot second = CreateSession(registry, "session-2", "town-1");

        Assert.Equal("session-2", second.SessionId);
        Assert.True(registry.TryGetByTown("town-1", out var current));
        Assert.Equal(second.SessionId, current.SessionId);
    }

    private static TournamentSessionSnapshot CreateSession(
        TournamentSessionRegistry registry,
        string sessionId,
        string townId)
    {
        TournamentContestantData[] contestants = Enumerable.Range(0, 16)
            .Select(index => new TournamentContestantData(
                $"{sessionId}:slot:{index}",
                $"npc-{index}",
                index + 1,
                null,
                $"NPC {index}",
                false,
                false,
                index == 15,
                null,
                0))
            .ToArray();
        var seed = new TournamentSessionSeed(
            sessionId,
            sessionId,
            townId,
            "arena-scene",
            "prize-item",
            "basic-troop",
            contestants);
        Assert.Equal(TournamentMutationStatus.Applied, registry.TryCreate(seed, out var snapshot));
        return snapshot;
    }

    private static TournamentSessionSnapshot CreateStartedSession(
        TournamentSessionRegistry registry,
        bool humanInMatch) =>
        CreateStartedSession(registry, (2, 1, 1), humanInMatch ? 1 : 0);

    private static TournamentSessionSnapshot CreateStartedSession(
        TournamentSessionRegistry registry,
        (int TeamCount, int TeamSize, int WinnerParticipants) matchShape,
        int humanTeamCount)
    {
        TournamentSessionSnapshot snapshot = CreateSession(registry, "session-1", "town-1");
        int playerCount = Math.Max(2, humanTeamCount);
        for (int player = 1; player <= playerCount; player++)
        {
            Assert.Equal(TournamentMutationStatus.Applied, registry.TryJoin(
                snapshot.SessionId,
                snapshot.Revision,
                $"player-{player}",
                $"player-character-{player}",
                $"Player {player}",
                499 + player,
                false,
                out snapshot));
        }

        var npcSlots = new Queue<string>(snapshot.Contestants
            .Where(contestant => !contestant.IsHuman)
            .Select(contestant => contestant.SlotId));
        var teams = new TournamentTeamData[matchShape.TeamCount];
        for (int team = 0; team < teams.Length; team++)
        {
            var slots = new List<string>(matchShape.TeamSize);
            if (team < humanTeamCount)
            {
                string controllerId = $"player-{team + 1}";
                slots.Add(snapshot.Contestants.Single(contestant => contestant.ControllerId == controllerId).SlotId);
            }
            while (slots.Count < matchShape.TeamSize)
                slots.Add(npcSlots.Dequeue());
            teams[team] = new TournamentTeamData($"team-{team + 1}", slots.ToArray(), 0, false, (uint)(team + 1), null);
        }
        var match = new TournamentMatchData(
            "match-1",
            "round-1",
            (int)TournamentMatch.MatchState.Ready,
            matchShape.TeamSize,
            matchShape.WinnerParticipants,
            teams,
            Array.Empty<string>(),
            1);
        var rounds = new[] { new TournamentRoundData("round-1", 0, 0, new[] { match }) };

        Assert.Equal(TournamentMutationStatus.Applied, registry.TryStart(
            snapshot.SessionId,
            snapshot.Revision,
            "player-1",
            rounds,
            match.MatchId,
            out snapshot));
        return snapshot;
    }

    private static TournamentSessionSnapshot CreateLiveSession(TournamentSessionRegistry registry)
    {
        TournamentSessionSnapshot snapshot = CreateStartedSession(registry, humanInMatch: true);
        registry.TryEnterMission(snapshot.SessionId, snapshot.Revision, "player-1", out snapshot);
        registry.TryEnterMission(snapshot.SessionId, snapshot.Revision, "player-2", out snapshot);
        registry.TryChoose(
            snapshot.SessionId, snapshot.Revision, snapshot.CurrentMatchId, "player-1",
            TournamentPlayerChoice.Join, out snapshot, out _);
        registry.TryChoose(
            snapshot.SessionId, snapshot.Revision, snapshot.CurrentMatchId, "player-2",
            TournamentPlayerChoice.Watch, out snapshot, out _);
        Assert.Equal(TournamentSessionPhase.LiveMatch, snapshot.Phase);
        return snapshot;
    }

    private static TournamentSpawnManifestData CreateManifest(
        TournamentSessionSnapshot snapshot,
        long revision,
        long bracketRevision)
    {
        TournamentMatchData match = snapshot.Rounds.SelectMany(round => round.Matches)
            .Single(candidate => candidate.MatchId == snapshot.CurrentMatchId);
        TournamentAgentSpawnData[] agents = match.Teams
            .SelectMany(team => team.ParticipantSlotIds.Select(slotId => (team, slotId)))
            .Select(entry =>
            {
                TournamentContestantData contestant = snapshot.Contestants
                    .Single(candidate => candidate.SlotId == entry.slotId);
                string owner = contestant.IsHuman && !contestant.IsReplaced
                    ? contestant.ControllerId
                    : snapshot.HostControllerId;
                return new TournamentAgentSpawnData(
                    Guid.NewGuid(), contestant.SlotId, contestant.CharacterId, contestant.DescriptorSeed,
                    entry.team.TeamId, entry.team.TeamColor, entry.team.BannerCode, owner,
                    new[] { new EquipmentElement(new ItemObject("weapon")) },
                    Vec3.Zero, new Vec2(0, 1), 100,
                    Guid.Empty, null, 0, Array.Empty<EquipmentElement>(), 0);
            })
            .ToArray();
        return new TournamentSpawnManifestData(
            snapshot.SessionId,
            snapshot.CurrentMatchId,
            revision,
            bracketRevision,
            1,
            agents);
    }
}
