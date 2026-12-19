using Common.Commands;
using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.Entity;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using GameInterface.Services.Tournaments;
using GameInterface.Services.Tournaments.Data;
using Missions.Tournaments;
using System.Reflection;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.TournamentGames;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;
using static E2E.Tests.Services.Missions.Tournaments.TournamentMissionRulesTests;

namespace E2E.Tests.Services.Missions.Tournaments;

/// <summary>Exercises the server stall command and match host recovery together.</summary>
public class TournamentAiStallCommandTests
{
    private readonly ITestOutputHelper output;

    public TournamentAiStallCommandTests(ITestOutputHelper output) => this.output = output;

    [Fact]
    public void StallCommand_PausesHostAiUntilResume()
    {
        using var environment = new E2ETestEnvironment(output, numClients: 1);
        using var engine = new MissionEngineFixture();
        var server = environment.Server;
        var host = environment.Clients.First();
        var snapshot = Snapshot(new[]
        {
            Contestant("npc", "npc-character", 11),
            Contestant("human", "human-character", 22, "host", true)
        });
        var manifest = new TournamentSpawnManifestData("session", "match", 8, 4, 1, new[]
        {
            Agent(Guid.NewGuid(), "npc", "npc-character", 11, "red", 1, "host"),
            Agent(Guid.NewGuid(), "human", "human-character", 22, "blue", 2, "host")
        });
        var fight = ObjectHelper.SkipConstructor<CoopTournamentFightMissionController>();
        CoopTournamentController controller = null!;
        host.Call(() =>
        {
            host.Resolve<IControllerIdProvider>().SetControllerId("host");
            controller = host.Resolve<CoopTournamentController>();
            Assert.True(controller.Session.TryApplyState("session", "mission", 8, 4, "match", "host", Array.Empty<string>()));
            StageStartedBout(controller, snapshot, manifest, fight);
            fight._match = ObjectHelper.SkipConstructor<TournamentMatch>();
            var npc = Fighter(new MockTeam(BattleSideEnum.Attacker).Shell, AgentControllerType.AI);
            var player = Fighter(new MockTeam(BattleSideEnum.Defender).Shell, AgentControllerType.Player);
            fight._currentTournamentAgents = new List<Agent> { npc, player };
            npc.SetTargetAgent(player);
        });

        server.Call(() =>
        {
            Assert.True(server.ObjectManager.AddExisting("town", ObjectHelper.SkipConstructor<Town>()));
            var sessions = server.Resolve<ITournamentSessionRegistry>();
            Assert.True(sessions.ApplySnapshot(snapshot));
            Assert.Equal(TournamentMutationStatus.Applied, sessions.TryStoreSpawnManifest(manifest, "host", out _));
            var players = server.Resolve<IPlayerManager>();
            var player = new Player("host", "hero", "party", "clan", "human-character");
            Assert.True(players.AddPlayer(player));
            Assert.True(players.TrySetPeer(player, host.NetPeer));
            var args = new CoopCommandArgsFactory().FromValues(new[] { "town" });
            var result = server.Resolve<ICoopCommandRegistry>().ProcessCommand("coop.debug.tournaments.stall_ai", args);
            Assert.True(result.Succeeded, result.Output);
        });

        host.PumpGameThread();
        host.Call(() =>
        {
            Assert.True(AgentMirror.TryGet(fight._currentTournamentAgents[0], out var npc));
            Assert.True(AgentMirror.TryGet(fight._currentTournamentAgents[1], out var player));
            controller.TryReengageIdleContestants(CoopTournamentFightMissionController.AiStallSeconds - 1f);
            Assert.True(npc.IsAiPaused);
            Assert.Null(npc.TargetAgent);
            Assert.False(player.IsAiPaused);

            // A hit during the stall must not delay the resume.
            fight.OnScoreHit(
                fight._currentTournamentAgents[1], fight._currentTournamentAgents[0], null,
                false, false, default, default, 5f, 0f, 0f);
            controller.TryReengageIdleContestants(1f);
            Assert.False(npc.IsAiPaused);
            Assert.Same(fight._currentTournamentAgents[1], npc.TargetAgent);
        });
    }

    private static void StageStartedBout(
        CoopTournamentController controller,
        TournamentSessionSnapshot snapshot,
        TournamentSpawnManifestData manifest,
        CoopTournamentFightMissionController fight)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(CoopTournamentController).GetField("snapshot", flags)!.SetValue(controller, snapshot);
        typeof(CoopTournamentController).GetField("latestManifest", flags)!.SetValue(controller, manifest);
        typeof(CoopTournamentController).GetField("fightController", flags)!.SetValue(controller, fight);
        typeof(CoopTournamentController).GetField("startedMatchId", flags)!.SetValue(controller, snapshot.CurrentMatchId);
    }
}
