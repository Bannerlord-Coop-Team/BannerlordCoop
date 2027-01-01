using Common.Util;
using Coop.Api.Messaging;
using E2E.Tests.Environment.Mock;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Tournaments;
using GameInterface.Services.Tournaments.Data;
using GameInterface.Services.Tournaments.Messages;
using Missions;
using Missions.Tournaments;
using Missions.Tournaments.Messages;
using Moq;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.TournamentGames;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using TaleWorlds.Library;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions.Tournaments;

/// <summary>Checks mission mode when clients receive a bout and when one takes over.</summary>
public class TournamentRemoteMissionStartTests : MissionTestEnvironment
{
    public TournamentRemoteMissionStartTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReceivedManifest_EntersBattleModeAndKeepsItAcrossHostMigration(bool localFighter)
    {
        using var fixture = new MissionEngineFixture();
        var client = Clients.First();
        SetControllerId(client, localFighter ? "fighter" : "watcher");

        client.Call(() =>
        {
            BannerManager.Initialize();
            var mission = fixture.CreateMission(client);
            mission.Shell._missionMode = MissionMode.StartUp;
            var listener = new Mock<IMissionListener>();
            mission.Shell._listeners = new List<IMissionListener> { listener.Object };
            SetField(mission.Shell, "_missionObjects", new MBList<MissionObject>());
            var controller = client.Resolve<CoopTournamentController>();
            controller.Mission = mission.Shell;

            var contestant = TournamentMissionRulesTests.Contestant("slot", "character", 1, "fighter", true);
            var npc = TournamentMissionRulesTests.Contestant("npc", "character", 2);
            var team = new TournamentTeamData("team", new[] { "slot" }, 0, false, 1, null);
            var opponentTeam = new TournamentTeamData("red", new[] { "npc" }, 0, false, 2, null);
            var match = new TournamentMatchData(
                "match", "round", (int)TournamentMatch.MatchState.Started, 1, 1,
                new[] { team, opponentTeam }, Array.Empty<string>());
            var snapshot = new TournamentSessionSnapshot(
                "session", "mission", "town", "scene", "prize", TournamentSessionPhase.LiveMatch,
                7, 1, "match", "host", new[] { "fighter", "watcher" }, new[] { contestant, npc },
                new[] { "host", "watcher" }, Array.Empty<TournamentPlayerChoiceData>(),
                new[] { new TournamentRoundData("round", 0, 0, new[] { match }) },
                0, 0, 3, false, false, null);

            CharacterObject character = (CharacterObject)Game.Current.PlayerTroop;
            var objects = new Mock<IObjectManager>();
            objects.Setup(manager => manager.TryGetObject("character", out character)).Returns(true);
            var behavior = ObjectHelper.SkipConstructor<CoopTournamentBehavior>();
            SetField(behavior, "snapshot", snapshot);
            new TournamentNativeBracketHydrator(objects.Object).Apply(behavior, snapshot);
            var fight = ObjectHelper.SkipConstructor<CoopTournamentFightMissionController>();
            controller.Initialize(snapshot, behavior, fight, mission.Shell);
            Assert.False(controller.Session.IsLocalHost);

            AgentControllerType control = localFighter ? AgentControllerType.Player : AgentControllerType.None;
            Agent agent = mission.SpawnAgent(new AgentBuildData(character).Controller(control));
            if (localFighter) mission.MainAgent = agent;
            Agent opponent = mission.SpawnAgent(new AgentBuildData(character).Controller(AgentControllerType.None));
            var spawn = TournamentMissionRulesTests.Agent(Guid.NewGuid(), "slot", "character", 1, "team", 1, "fighter");
            var npcSpawn = TournamentMissionRulesTests.Agent(Guid.NewGuid(), "npc", "character", 2, "red", 2, "host");
            var registry = client.Resolve<INetworkAgentRegistry>();
            Assert.True(registry.TryRegisterAgent("fighter", spawn.AgentId, agent));
            Assert.True(registry.TryRegisterAgent("host", npcSpawn.AgentId, opponent));
            var manifest = new TournamentSpawnManifestData("session", "match", 7, 1, 1, new[] { spawn, npcSpawn });
            var sessions = new TournamentSessionRegistry();
            Assert.True(sessions.ApplySnapshot(snapshot));
            Assert.Equal(TournamentMutationStatus.Applied, sessions.TryStoreSpawnManifest(manifest, "host", out _));

            SetField(controller, "missionReadyForManifest", true);
            var broker = client.Resolve<IMessageBroker>();
            broker.Publish(this, new TournamentSpawnManifestUpdated(manifest));

            Assert.Same(behavior.CurrentMatch, fight._match);
            Assert.Same(localFighter ? agent : null, mission.MainAgent);
            Assert.True(agent.IsActive());
            Assert.Equal(control, agent.Controller);
            Assert.Equal(MissionMode.Battle, mission.Shell.Mode);

            Assert.Equal(TournamentMutationStatus.Applied,
                sessions.TryDisconnect("session", snapshot.Revision, "host", out var migrated, out _));
            Assert.True(sessions.TryGetSpawnManifest("session", out var replay));
            broker.Publish(this, new TournamentSessionUpdated(migrated));
            broker.Publish(this, new TournamentSpawnManifestUpdated(replay));

            Assert.Equal("fighter", controller.Session.HostControllerId);
            Assert.Equal(localFighter, mission.Shell.AllowAiTicking);
            Assert.Equal(MissionMode.Battle, mission.Shell.Mode);
            Assert.Collection(mission.Agents,
                first => Assert.Same(agent, first), second => Assert.Same(opponent, second));
            Assert.All(mission.Agents, fighter => Assert.True(fighter.IsActive()));
            Assert.Equal(control, agent.Controller);
            Assert.True(registry.TryGetAgentInfo(npcSpawn.AgentId, out var npcInfo));
            Assert.Equal("fighter", npcInfo.CurrentAuthority);
            Assert.Equal(localFighter ? AgentControllerType.AI : AgentControllerType.None, opponent.Controller);
            if (localFighter)
            {
                var sent = client.Resolve<MockBattleNetwork>().NetworkSentMessages;
                var state = Assert.Single(sent.GetMessages<NetworkTournamentRuntimeState>());
                Assert.Equal(new[] { spawn.AgentId, npcSpawn.AgentId }, state.Agents.Select(a => a.AgentId));
            }
            listener.Verify(value => value.OnMissionModeChange(MissionMode.StartUp, true), Times.Once);
            listener.VerifyNoOtherCalls();
        });
    }

    private static void SetField(object target, string name, object value)
    {
        FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        field.SetValue(target, value);
    }
}
