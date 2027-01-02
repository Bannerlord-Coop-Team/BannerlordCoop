using System.Reflection;
using Common.Util;
using Coop.Api.Messaging;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.Tournaments;
using GameInterface.Services.Tournaments.Data;
using GameInterface.Services.Tournaments.Messages;
using Missions;
using Missions.Tournaments;
using Missions.Tournaments.Messages;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions.Tournaments;

public class TournamentPacketOrderingTests : MissionTestEnvironment
{
    public TournamentPacketOrderingTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void SpectatorJoinsBeforeManifestIsStored_HostRetriesWithSameAgentsOnce()
    {
        using var fixture = new MissionEngineFixture();
        var host = Clients.First();
        SetControllerId(host, "host");
        var live = TournamentMissionRulesTests.Snapshot(new[]
        {
            TournamentMissionRulesTests.Contestant("npc", "npc-character", 11),
            TournamentMissionRulesTests.Contestant("human", "human-character", 22, "host", true)
        });
        var sessions = new TournamentSessionRegistry();
        Assert.True(sessions.ApplySnapshot(live));

        host.Call(() =>
        {
            var (controller, _, _) = StageStartedBout(host, fixture, live);
            controller.TrySubmitSpawnManifest();
            var first = Assert.Single(
                host.NetworkSentMessages.GetMessages<NetworkSubmitTournamentSpawnManifest>()).Manifest;
            host.NetworkSentMessages.Clear();

            Assert.Equal(TournamentMutationStatus.Applied,
                sessions.TryRequestSpectate(live.SessionId, live.Revision, "watcher", out var updated));
            Assert.Equal(TournamentMutationStatus.StaleRevision,
                sessions.TryStoreSpawnManifest(first, "host", out var canonical));
            host.Resolve<IMessageBroker>().Publish(this, new TournamentSessionUpdated(canonical));
            controller.TrySubmitSpawnManifest();
            controller.TrySubmitSpawnManifest();

            var retry = Assert.Single(
                host.NetworkSentMessages.GetMessages<NetworkSubmitTournamentSpawnManifest>()).Manifest;
            Assert.Equal(updated.Revision, retry.Revision);
            Assert.True(retry.Sequence > first.Sequence);
            Assert.Equal(first.Agents.Select(a => a.AgentId), retry.Agents.Select(a => a.AgentId));
            Assert.Equal(TournamentMutationStatus.Applied, sessions.TryStoreSpawnManifest(retry, "host", out _));
        });
    }

    [Fact]
    public void FighterLeavesBeforeManifestIsStored_HostRejoinsSameBoutWithReplacement()
    {
        using var fixture = new MissionEngineFixture();
        var host = Clients.First();
        SetControllerId(host, "host");
        var sessions = new TournamentSessionRegistry();
        var live = StartTwoPlayerBout(sessions);

        host.Call(() =>
        {
            var (controller, behavior, fight) = StageStartedBout(host, fixture, live);
            controller.TrySubmitSpawnManifest();
            var first = Assert.Single(
                host.NetworkSentMessages.GetMessages<NetworkSubmitTournamentSpawnManifest>()).Manifest;
            host.NetworkSentMessages.Clear();

            Assert.Equal(TournamentMutationStatus.Applied, sessions.TryLeaveActive(
                live.SessionId, live.Revision, "other", 33, "Recruit", out var ballot, out var outcome));
            Assert.Equal(TournamentBallotOutcome.Open, outcome);
            Assert.Equal(TournamentSessionPhase.AwaitingChoices, ballot.Phase);
            Assert.Equal(live.CurrentMatchId, ballot.CurrentMatchId);
            Assert.Equal(live.BracketRevision + 1, ballot.BracketRevision);
            Assert.Empty(ballot.Choices);
            Assert.Empty(ballot.Rounds[0].Matches[0].WinnerSlotIds);
            Assert.Equal("recruit", Assert.Single(ballot.Contestants, slot => slot.IsReplaced).CharacterId);
            Assert.Equal(TournamentMutationStatus.StaleRevision, sessions.TryStoreSpawnManifest(first, "host", out _));

            var recruit = host.CreateRegisteredObject<CharacterObject>("recruit");
            recruit.HeroObject = ObjectHelper.SkipConstructor<Hero>();
            recruit.HeroObject._health = 100;
            var broker = host.Resolve<IMessageBroker>();
            broker.Publish(this, new TournamentSessionUpdated(ballot));
            Assert.Empty(fight._currentTournamentAgents);

            // Stage the replacement now so a stale startedMatchId would submit a manifest during the ballot.
            fight._currentTournamentAgents = behavior.CurrentMatch.Participants
                .Select(TournamentMissionRulesTests.SpawnTournamentAgent).ToList();
            controller.TrySubmitSpawnManifest();
            Assert.Empty(host.NetworkSentMessages.GetMessages<NetworkSubmitTournamentSpawnManifest>());

            Assert.Equal(TournamentMutationStatus.Applied, sessions.TryChoose(
                ballot.SessionId, ballot.Revision, ballot.CurrentMatchId, "host",
                TournamentPlayerChoice.Join, out var restarted, out _));
            Assert.Equal(TournamentSessionPhase.LiveMatch, restarted.Phase);

            SetField(controller, "startedMatchId", restarted.CurrentMatchId);
            broker.Publish(this, new TournamentSessionUpdated(restarted));
            controller.TrySubmitSpawnManifest();
            var fresh = Assert.Single(
                host.NetworkSentMessages.GetMessages<NetworkSubmitTournamentSpawnManifest>()).Manifest;
            Assert.Equal(TournamentMutationStatus.Applied, sessions.TryStoreSpawnManifest(fresh, "host", out _));
        });
    }

    private static TournamentSessionSnapshot StartTwoPlayerBout(TournamentSessionRegistry sessions)
    {
        // Snapshot fixes the slot ids to "npc" and "human". Both are players here.
        var bracket = TournamentMissionRulesTests.Snapshot(new[]
        {
            TournamentMissionRulesTests.Contestant("npc", "other-character", 11, "other", true),
            TournamentMissionRulesTests.Contestant("human", "human-character", 22, "host", true)
        });
        var seed = new TournamentSessionSeed(bracket.SessionId, bracket.MissionInstanceId, bracket.TownId,
            bracket.SceneName, bracket.PrizeItemId, "recruit", bracket.Contestants);
        Assert.Equal(TournamentMutationStatus.Applied, sessions.TryCreate(seed, out var state));
        Assert.Equal(TournamentMutationStatus.Applied, sessions.TryStart(
            state.SessionId, state.Revision, "host", bracket.Rounds, bracket.CurrentMatchId, out state));
        foreach (var player in new[] { "host", "other" })
        {
            Assert.Equal(TournamentMutationStatus.Applied,
                sessions.TryEnterMission(state.SessionId, state.Revision, player, out state));
            Assert.Equal(TournamentMutationStatus.Applied, sessions.TryChoose(
                state.SessionId, state.Revision, state.CurrentMatchId, player, TournamentPlayerChoice.Join,
                out state, out _));
        }
        Assert.Equal(TournamentSessionPhase.LiveMatch, state.Phase);
        return state;
    }

    [Fact]
    public void FutureRevisionDamageWithoutAgents_AppliesAfterSnapshotAndAgentsResolve()
    {
        using var fixture = new MissionEngineFixture();
        var client = Clients.First();

        client.Call(() =>
        {
            var mock = fixture.CreateMission(client);
            var controller = client.Resolve<CoopTournamentController>();
            SetField(controller, "snapshot", CreateSnapshot(1));

            Guid victimId = Guid.NewGuid();
            var message = new NetworkApplyTournamentDamage(
                "session",
                "match",
                2,
                "fighter",
                1,
                victimId,
                Guid.Empty,
                new Blow(0) { InflictedDamage = 30, DamageType = DamageTypes.Cut },
                default,
                isKnockout: false);

            client.Resolve<IMessageBroker>().Publish(this, message);

            Agent victim = mock.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop));
            Assert.True(client.Resolve<INetworkAgentRegistry>().TryRegisterAgent("fighter", victimId, victim));
            SetField(controller, "snapshot", CreateSnapshot(2));
            InvokeDrain(controller);

            Assert.True(AgentMirror.TryGet(victim, out var mirror));
            Assert.Equal(70f, mirror.Health);
        });
    }

    [Fact]
    public void FutureRevisionRuntimeWithoutManifest_AppliesAfterSnapshotAndManifestResolve()
    {
        using var fixture = new MissionEngineFixture();
        var client = Clients.First();
        SetControllerId(client, "observer");

        client.Call(() =>
        {
            var mock = fixture.CreateMission(client);
            var controller = client.Resolve<CoopTournamentController>();
            Assert.True(controller.Session.TryApplyState(
                "session", "mission", 1, 1, "match", "host", Array.Empty<string>()));
            SetField(controller, "snapshot", CreateSnapshot(1));

            Guid agentId = Guid.NewGuid();
            var state = new NetworkTournamentRuntimeState(
                "session",
                "match",
                2,
                "host",
                1,
                Array.Empty<TournamentTeamScoreData>(),
                new[]
                {
                    new TournamentAgentRuntimeData(
                        agentId,
                        55,
                        Array.Empty<TournamentMissionWeaponData>(),
                        currentEquipment: null)
                },
                Array.Empty<TournamentWorldItemRuntimeData>());

            client.Resolve<IMessageBroker>().Publish(this, state);

            Agent agent = mock.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop));
            Assert.True(client.Resolve<INetworkAgentRegistry>().TryRegisterAgent("fighter", agentId, agent));
            SetField(controller, "snapshot", CreateSnapshot(2));
            SetField(controller, "latestManifest", CreateManifest(agentId, "fighter"));
            InvokeDrain(controller);

            Assert.True(AgentMirror.TryGet(agent, out var mirror));
            Assert.Equal(55f, mirror.Health);
        });
    }

    [Fact]
    public void FutureRevisionKnockoutWithoutManifest_AppliesAfterSnapshotAndManifestResolve()
    {
        using var fixture = new MissionEngineFixture();
        var client = Clients.First();
        SetControllerId(client, "observer");

        client.Call(() =>
        {
            var mock = fixture.CreateMission(client);
            var controller = client.Resolve<CoopTournamentController>();
            Assert.True(controller.Session.TryApplyState(
                "session", "mission", 1, 1, "match", "host", Array.Empty<string>()));
            SetField(controller, "snapshot", CreateSnapshot(1));

            Guid agentId = Guid.NewGuid();
            var message = new NetworkTournamentAgentKnockedOut(
                "session",
                "match",
                2,
                "fighter",
                1,
                agentId,
                null,
                0);

            client.Resolve<IMessageBroker>().Publish(this, message);

            Agent agent = mock.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop));
            var registry = client.Resolve<INetworkAgentRegistry>();
            Assert.True(registry.TryRegisterAgent("fighter", agentId, agent));
            SetField(controller, "snapshot", CreateSnapshot(2));
            SetField(controller, "latestManifest", CreateManifest(agentId, "fighter"));
            InvokeDrain(controller);

            Assert.False(registry.TryGetAgentInfo(agentId, out _));
            Assert.True(AgentMirror.TryGet(agent, out var mirror));
            Assert.False(mirror.IsActive);
        });
    }

    private static (CoopTournamentController, CoopTournamentBehavior, CoopTournamentFightMissionController)
        StageStartedBout(EnvironmentInstance host, MissionEngineFixture fixture, TournamentSessionSnapshot live)
    {
        var controller = host.Resolve<CoopTournamentController>();
        controller.Mission = fixture.CreateMission(host).Shell;
        foreach (var contestant in live.Contestants)
        {
            var character = host.CreateRegisteredObject<CharacterObject>(contestant.CharacterId);
            character.HeroObject = ObjectHelper.SkipConstructor<Hero>();
            character.HeroObject._health = 100;
        }
        BannerManager.Initialize();
        var behavior = ObjectHelper.SkipConstructor<CoopTournamentBehavior>();
        SetField(behavior, "snapshot", live);
        SetField(behavior, "bracketHydrator", new TournamentNativeBracketHydrator(host.ObjectManager));
        behavior.AfterStart();
        var fight = ObjectHelper.SkipConstructor<CoopTournamentFightMissionController>();
        fight._currentTournamentAgents = behavior.CurrentMatch.Participants
            .Select(TournamentMissionRulesTests.SpawnTournamentAgent).ToList();
        controller.Initialize(live, behavior, fight, controller.Mission);
        SetField(controller, "startedMatchId", live.CurrentMatchId);
        return (controller, behavior, fight);
    }

    private static TournamentSpawnManifestData CreateManifest(Guid agentId, string controllerId) =>
        new(
            "session",
            "match",
            2,
            1,
            1,
            new[]
            {
                new TournamentAgentSpawnData(
                    agentId,
                    "slot",
                    "character",
                    1,
                    "team",
                    1,
                    null,
                    controllerId,
                    Array.Empty<EquipmentElement>(),
                    Vec3.Zero,
                    new Vec2(0, 1),
                    100,
                    Guid.Empty,
                    null,
                    0,
                    Array.Empty<EquipmentElement>(),
                    0)
            });

    private static TournamentSessionSnapshot CreateSnapshot(long revision) =>
        new(
            "session",
            "mission",
            "town",
            "scene",
            "prize",
            TournamentSessionPhase.LiveMatch,
            revision,
            1,
            "match",
            "host",
            Array.Empty<string>(),
            Array.Empty<TournamentContestantData>(),
            Array.Empty<string>(),
            Array.Empty<TournamentPlayerChoiceData>(),
            Array.Empty<TournamentRoundData>(),
            0,
            0,
            0,
            false,
            false,
            null);

    private static void SetField(object target, string name, object value)
    {
        FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        field.SetValue(target, value);
    }

    private static void InvokeDrain(CoopTournamentController controller)
    {
        MethodInfo drain = typeof(CoopTournamentController).GetMethod(
            "DrainPendingTournamentPackets",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(drain);
        drain.Invoke(controller, null);
    }
}
