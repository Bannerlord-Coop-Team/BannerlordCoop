using Common.Util;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.Entity;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Tournaments;
using GameInterface.Services.Tournaments.Data;
using GameInterface.Services.Time.UI;
using GameInterface.Services.UI.PlayerNameplates;
using Missions;
using Missions.Tournaments;
using Missions.Tournaments.Spectators;
using Moq;
using System.Reflection;
using SandBox.Missions.MissionLogics;
using SandBox.Missions.MissionLogics.Arena;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.TournamentGames;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.Source.Missions;

namespace E2E.Tests.Services.Missions.Tournaments;

public class TournamentMissionRulesTests
{
    internal static TournamentContestantData Contestant(
        string slotId,
        string characterId,
        int seed,
        string controllerId = null,
        bool isHuman = false,
        bool isReplaced = false,
        bool isDisconnected = false)
        => new TournamentContestantData(
            slotId, characterId, seed, controllerId, slotId, isHuman, isReplaced, false, null,
            isDisconnected: isDisconnected);

    internal static TournamentSessionSnapshot Snapshot(
        TournamentContestantData[] contestants,
        TournamentSessionPhase phase = TournamentSessionPhase.LiveMatch,
        long bracketRevision = 4,
        string currentMatchId = "match")
    {
        var teams = new[]
        {
            new TournamentTeamData("red", new[] { "npc" }, 0, false, 1, null),
            new TournamentTeamData("blue", new[] { "human" }, 0, false, 2, null)
        };
        bool completed = phase == TournamentSessionPhase.Completed;
        var match = new TournamentMatchData(currentMatchId, "round", 1, 1, 1, teams, Array.Empty<string>());
        return new TournamentSessionSnapshot(
            "session", "mission", "town", "scene", "prize",
            phase, 8, bracketRevision, completed ? null : currentMatchId, "host",
            Array.Empty<string>(), contestants, Array.Empty<string>(),
            Array.Empty<TournamentPlayerChoiceData>(),
            new[] { new TournamentRoundData("round", 0, 0, new[] { match }) },
            0, 0, 0, false, completed, null);
    }

    internal static TournamentAgentSpawnData Agent(
        Guid agentId,
        string slotId,
        string characterId,
        int seed,
        string teamId,
        uint color,
        string controllerId,
        Guid mountId = default,
        string mountCharacterId = "horse-character")
    {
        // Earlier tests can leave Harmony patches active without a test environment.
        // Allow ItemObject construction regardless of the ambient sync policy.
        using (new AllowedThread())
        {
            return new TournamentAgentSpawnData(
                agentId, slotId, characterId, seed, teamId, color, null, controllerId,
                EquipmentAt(EquipmentIndex.WeaponItemBeginSlot, new ItemObject("weapon")),
                new Vec3(1, 2, 3), new Vec2(0, 1), 100,
                mountId,
                mountId == Guid.Empty ? null : mountCharacterId,
                77,
                mountId == Guid.Empty
                    ? Array.Empty<EquipmentElement>()
                    : EquipmentAt(EquipmentIndex.Horse, new ItemObject("horse-item")),
                mountId == Guid.Empty ? 0 : 90);
        }
    }

    private static EquipmentElement[] EquipmentAt(EquipmentIndex index, ItemObject item)
    {
        var equipment = new EquipmentElement[(int)EquipmentIndex.NumEquipmentSetSlots];
        equipment[(int)index] = new EquipmentElement(item);
        return equipment;
    }

    [Fact]
    public void HostControlPolicy_KeepsNpcsAiAndOnlyOwnHumanPlayerControlled()
    {
        var npc = Contestant("npc", "npc-character", 1);
        var human = Contestant("human", "human-character", 2, "host", true);
        var remoteHuman = Contestant("remote", "remote-character", 3, "remote", true);

        Assert.Equal(TournamentAgentControlRole.NpcAuthority,
            TournamentAgentControlPolicy.Resolve(npc, "host", "host"));
        Assert.Equal(TournamentAgentControlRole.HumanPlayer,
            TournamentAgentControlPolicy.Resolve(human, "host", "host"));
        Assert.Equal(TournamentAgentControlRole.Puppet,
            TournamentAgentControlPolicy.Resolve(remoteHuman, "remote", "host"));
    }

    [Fact]
    public void ReplacementBeforeStart_RequiresBracketRefresh()
    {
        TournamentSessionSnapshot previous = Snapshot(
            new[]
            {
                Contestant("npc", "npc-character", 11),
                Contestant("human", "human-character", 22, "fighter", true)
            },
            TournamentSessionPhase.AwaitingChoices,
            4);
        TournamentSessionSnapshot snapshot = Snapshot(
            new[]
            {
                Contestant("npc", "npc-character", 11),
                Contestant("human", "culture-basic-troop", 22, null, true, true)
            },
            TournamentSessionPhase.AwaitingChoices,
            5);

        Assert.True(TournamentMatchTransitionRules.RequiresBracketRefresh(previous, snapshot));
    }

    [Fact]
    public void LiveReplacement_PreservesRunningNativeMatchUntilNextBracket()
    {
        TournamentSessionSnapshot previous = Snapshot(new[]
        {
            Contestant("npc", "npc-character", 11),
            Contestant("human", "human-character", 22, "fighter", true)
        });
        TournamentSessionSnapshot updated = Snapshot(new[]
        {
            Contestant("npc", "npc-character", 11),
            Contestant("human", "culture-basic-troop", 22, null, true, true)
        });

        Assert.True(TournamentMatchTransitionRules.PreservesRunningMatch(previous, updated));
        Assert.False(TournamentMatchTransitionRules.RequiresBracketRefresh(previous, updated));
        Assert.False(TournamentMatchTransitionRules.RequiresArenaCleanup(previous, updated));
    }

    [Fact]
    public void SimulatedMatchAdvance_DoesNotClearArenaMissionState()
    {
        TournamentContestantData[] contestants =
        {
            Contestant("npc", "npc-character", 11),
            Contestant("human", "human-character", 22, "fighter", true)
        };
        TournamentSessionSnapshot previous = Snapshot(
            contestants,
            TournamentSessionPhase.AwaitingChoices,
            4,
            "round:0:match:0");
        TournamentSessionSnapshot updated = Snapshot(
            contestants,
            TournamentSessionPhase.AwaitingChoices,
            5,
            "round:0:match:1");

        Assert.True(TournamentMatchTransitionRules.RequiresBracketRefresh(previous, updated));
        Assert.False(TournamentMatchTransitionRules.RequiresArenaCleanup(previous, updated));
    }

    [Fact]
    public void CompletedLiveMatch_ClearsFinishedArenaAgents()
    {
        TournamentContestantData[] contestants =
        {
            Contestant("npc", "npc-character", 11),
            Contestant("human", "human-character", 22, "fighter", true)
        };
        TournamentSessionSnapshot previous = Snapshot(
            contestants,
            TournamentSessionPhase.LiveMatch,
            4,
            "round:0:match:0");
        TournamentSessionSnapshot updated = Snapshot(
            contestants,
            TournamentSessionPhase.AwaitingChoices,
            5,
            "round:0:match:1");

        Assert.True(TournamentMatchTransitionRules.RequiresArenaCleanup(previous, updated));
    }

    [Theory]
    [InlineData(TournamentSessionPhase.LiveMatch, "human", true)]
    [InlineData(TournamentSessionPhase.SimulatingMatch, "human", true)]
    [InlineData(TournamentSessionPhase.LiveMatch, "", false)]
    [InlineData(TournamentSessionPhase.LiveMatch, "earlier-entrant", false)]
    [InlineData(TournamentSessionPhase.AwaitingChoices, "human", false)]
    public void CompletedByDisconnect_MatchesFinalEntrantDisconnectState(
        TournamentSessionPhase previousPhase, string disconnectedSlotId, bool expected)
    {
        TournamentContestantData[] Contestants(string disconnectedSlot) => new[]
        {
            Contestant("npc", "npc-character", 1),
            Contestant("human", "human-character", 2, "fighter", true,
                isDisconnected: disconnectedSlot == "human"),
            Contestant("earlier-entrant", "earlier-character", 3, "earlier-fighter", true,
                isDisconnected: disconnectedSlot == "earlier-entrant")
        };
        var previous = Snapshot(Contestants(string.Empty), previousPhase);
        var completed = Snapshot(Contestants(disconnectedSlotId), TournamentSessionPhase.Completed, bracketRevision: 5);

        Assert.Equal(expected, TournamentMatchTransitionRules.CompletedByDisconnect(previous, completed));
    }

    [Fact]
    public void HostRuntime_PreservesLocalHumanOwnerButCorrectsSpectatorPuppets()
    {
        TournamentSessionSnapshot snapshot = Snapshot(new[]
        {
            Contestant("npc", "npc-character", 11),
            Contestant("human", "human-character", 22, "fighter", true)
        });
        Guid humanAgentId = Guid.NewGuid();
        Guid humanMountId = Guid.NewGuid();
        Guid npcAgentId = Guid.NewGuid();
        var manifest = new TournamentSpawnManifestData(
            "session",
            "match",
            8,
            4,
            1,
            new[]
            {
                Agent(
                    humanAgentId,
                    "human",
                    "human-character",
                    22,
                    "blue",
                    2,
                    "fighter",
                    humanMountId),
                Agent(npcAgentId, "npc", "npc-character", 11, "red", 1, "host")
            });

        Assert.False(TournamentRuntimeAuthority.ShouldApplyHostAggregate(
            humanAgentId, manifest, snapshot, "fighter"));
        Assert.False(TournamentRuntimeAuthority.ShouldApplyHostAggregate(
            humanMountId, manifest, snapshot, "fighter"));
        Assert.True(TournamentRuntimeAuthority.ShouldApplyHostAggregate(
            humanAgentId, manifest, snapshot, "spectator"));
        Assert.True(TournamentRuntimeAuthority.ShouldApplyHostAggregate(
            npcAgentId, manifest, snapshot, "fighter"));
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    public void IsMountOfDepartedRider_OnlyMatchesHorseWhoseRiderIsUnregistered(
        bool askAboutMount,
        bool riderRegistered,
        bool expected)
    {
        Guid riderId = Guid.NewGuid();
        Guid mountId = Guid.NewGuid();
        var spawn = new TournamentAgentSpawnData(
            riderId, "human", "human-character", 22, "blue", 2, null, "fighter",
            null, default, default, 100, mountId, null, 0, null, 90);

        bool result = TournamentRuntimeAuthority.IsMountOfDepartedRider(
            spawn, askAboutMount ? mountId : riderId, id => riderRegistered && id == riderId);

        Assert.Equal(expected, result);
    }

    [Fact]
    public void MountedManifest_RoundTripsExactMountIdentityAndRejectsNullAgentArrays()
    {
        TournamentSessionSnapshot snapshot = Snapshot(new[]
        {
            Contestant("npc", "npc-character", 11),
            Contestant("human", "human-character", 22, "fighter", true)
        });
        Guid mountId = Guid.NewGuid();
        var manifest = new TournamentSpawnManifestData(
            "session", "match", 8, 4, 1,
            new[]
            {
                Agent(Guid.NewGuid(), "human", "human-character", 22, "blue", 2, "fighter"),
                Agent(Guid.NewGuid(), "npc", "npc-character", 11, "red", 1, "host", mountId)
            });

        Assert.True(TournamentSpawnManifestValidator.IsValid(manifest, snapshot));
        TournamentAgentSpawnData mounted = manifest.Agents.Single(agent => agent.MountAgentId != Guid.Empty);
        Assert.Equal(mountId, mounted.MountAgentId);
        Assert.Equal("horse-character", mounted.MountCharacterId);
        Assert.Equal(77, mounted.MountDescriptorSeed);
        Assert.Equal("horse-item", mounted.MountEquipment[(int)EquipmentIndex.Horse].Item.StringId);
        Assert.All(manifest.Agents, agent => Assert.Equal(uint.MaxValue, agent.TeamColor2));
        Assert.Equal("weapon", manifest.Agents[0].Equipment[(int)EquipmentIndex.WeaponItemBeginSlot].Item.StringId);

        var malformed = Common.Util.ObjectHelper.SkipConstructor<TournamentSpawnManifestData>();
        Assert.False(TournamentSpawnManifestValidator.IsValid(malformed, snapshot));
    }

    [Fact]
    public void MountedManifest_AllowsNativeMountWithoutCharacterIdentity()
    {
        TournamentSessionSnapshot snapshot = Snapshot(new[]
        {
            Contestant("npc", "npc-character", 11),
            Contestant("human", "human-character", 22, "fighter", true)
        });
        var manifest = new TournamentSpawnManifestData(
            "session", "match", 8, 4, 1,
            new[]
            {
                Agent(Guid.NewGuid(), "human", "human-character", 22, "blue", 2, "fighter"),
                Agent(
                    Guid.NewGuid(),
                    "npc",
                    "npc-character",
                    11,
                    "red",
                    1,
                    "host",
                    Guid.NewGuid(),
                    null)
            });

        Assert.True(TournamentSpawnManifestValidator.IsValid(manifest, snapshot));
        Assert.Null(manifest.Agents.Single(agent => agent.MountAgentId != Guid.Empty).MountCharacterId);
    }

    [Fact]
    public void RaiseZeroHealthContestants_BuildsValidManifestWhenContestantHasZeroCampaignHealth()
    {
        const int npcCampaignHealth = 63;
        using var engine = new MissionEngineFixture();
        TournamentSessionSnapshot snapshot = Snapshot(new[]
        {
            Contestant("npc", "npc-character", 11),
            Contestant("human", "human-character", 22, "host", true)
        });
        var objectManager = new ObjectManager(Serilog.Core.Logger.None);
        var game = ObjectHelper.SkipConstructor<Game>();
        foreach (TournamentContestantData contestant in snapshot.Contestants)
        {
            var hero = ObjectHelper.SkipConstructor<Hero>();
            hero._health = contestant.IsHuman ? 0 : npcCampaignHealth;
            var character = ObjectHelper.SkipConstructor<CharacterObject>();
            character.HeroObject = hero;
            if (contestant.IsHuman)
                game.PlayerTroop = character;
            Assert.True(objectManager.AddExisting(contestant.CharacterId, character));
        }

        BannerManager.Initialize();
        var behavior = ObjectHelper.SkipConstructor<CoopTournamentBehavior>();
        // Hydration reads IsPlayer through Game.Current.PlayerTroop, so hydrate under a game whose player troop is the human contestant.
        Game previousGame = Game._current;
        try
        {
            Game._current = game;
            new TournamentNativeBracketHydrator(objectManager).Apply(behavior, snapshot);
        }
        finally
        {
            Game._current = previousGame;
        }

        var fight = ObjectHelper.SkipConstructor<CoopTournamentFightMissionController>();
        fight._currentTournamentAgents = behavior.CurrentMatch.Participants.Select(SpawnTournamentAgent).ToList();
        fight.RaiseZeroHealthContestants();

        var controllerId = Mock.Of<IControllerIdProvider>(provider => provider.ControllerId == snapshot.HostControllerId);
        var session = new TournamentMissionSession(controllerId);
        session.TryApplyState(snapshot.SessionId, snapshot.MissionInstanceId, snapshot.Revision,
            snapshot.BracketRevision, snapshot.CurrentMatchId, snapshot.HostControllerId, snapshot.SuccessorControllerIds);
        using var registry = new NetworkAgentRegistry(controllerId);
        var component = Mock.Of<ICoopMissionComponent>(value => value.AgentRegistry == registry);
        var builder = new TournamentSpawnManifestBuilder(objectManager, component);
        TournamentSpawnManifestData manifest = builder.Build(snapshot, behavior, fight, 1, session);

        Assert.NotNull(manifest);
        Assert.Equal(1f, Assert.Single(manifest.Agents, agent => agent.SlotId == "human").Health);
        Assert.Equal(npcCampaignHealth, Assert.Single(manifest.Agents, agent => agent.SlotId == "npc").Health);
    }

    // Headless tests can't run SpawnAgentWithRandomItems, so each mirror agent spawns with its campaign hero's HP.
    internal static Agent SpawnTournamentAgent(TournamentParticipant participant, int index)
    {
        var team = ObjectHelper.SkipConstructor<Team>();
        team.Color = participant.Team.TeamColor;
        var agent = ObjectHelper.SkipConstructor<Agent>();
        var mirror = new MirrorAgent
        {
            Index = index,
            Character = participant.Character,
            Origin = Mock.Of<IAgentOriginBase>(origin => origin.UniqueSeed == participant.Descriptor.UniqueSeed),
            Team = team,
            Health = participant.Character.HitPoints,
            LookDirection = new Vec3(0f, 1f, 0f)
        };
        AgentMirror.Bind(agent, mirror);
        NativeAgentFields.BackForProximityCheck(agent, mirror);
        return agent;
    }

    [Fact]
    public void SpawnManifestEquipmentSerialization_DoesNotReadArmorSlotsFromMissionEquipment()
    {
        var builder = new TournamentSpawnManifestBuilder(
            Mock.Of<IObjectManager>(),
            Mock.Of<ICoopMissionComponent>());
        MethodInfo serialize = typeof(TournamentSpawnManifestBuilder).GetMethod(
            "TrySerializeEquipment",
            BindingFlags.Instance | BindingFlags.NonPublic);
        object[] arguments = { new MissionEquipment(), new Equipment(), null };

        bool succeeded = (bool)serialize.Invoke(builder, arguments);

        Assert.True(succeeded);
        var equipment = (EquipmentElement[])arguments[2];
        Assert.Equal((int)EquipmentIndex.NumEquipmentSetSlots, equipment.Length);
        Assert.All(equipment, element => Assert.True(element.IsEmpty));
    }

    [Fact]
    public void SpawnManifestDirection_NormalizesNonFiniteNativeDirection()
    {
        MethodInfo normalize = typeof(TournamentSpawnManifestBuilder).GetMethod(
            "NormalizeDirection",
            BindingFlags.Static | BindingFlags.NonPublic);

        Vec2 direction = (Vec2)normalize.Invoke(
            null,
            new object[] { new Vec2(float.NaN, float.PositiveInfinity) });

        Assert.Equal(0f, direction.X);
        Assert.Equal(1f, direction.Y);
    }

    [Fact]
    public void TournamentFightBehaviorComposition_PreservesVanillaOrderWithCoopReplacements()
    {
        Assert.Equal(new[]
        {
            typeof(CampaignMissionComponent),
            typeof(EquipmentControllerLeaveLogic),
            typeof(CoopTournamentFightMissionController),
            typeof(CoopTournamentBehavior),
            typeof(AgentVictoryLogic),
            typeof(MissionAgentPanicHandler),
            typeof(AgentHumanAILogic),
            typeof(ArenaAgentStateDeciderLogic),
            typeof(MissionHardBorderPlacer),
            typeof(MissionBoundaryPlacer),
            typeof(TournamentSpectatorBarrierPlacer),
            typeof(MissionOptionsComponent),
            typeof(HighlightsController),
            typeof(SandboxHighlightsController),
            typeof(MissionMapTimeView),
            typeof(PlayerNameplateMissionView),
            typeof(CoopTournamentController)
        }, CoopTournamentLauncher.BehaviorOrder);
    }

    [Fact]
    public void IdleTimer_ResetsOnlyOnOpposingContestantContact()
    {
        using var engine = new MissionEngineFixture();
        var red = new MockTeam(BattleSideEnum.Attacker).Shell;
        var blue = new MockTeam(BattleSideEnum.Defender).Shell;
        var fight = ObjectHelper.SkipConstructor<CoopTournamentFightMissionController>();
        fight._match = ObjectHelper.SkipConstructor<TournamentMatch>();
        Agent fighter = Fighter(red, AgentControllerType.AI);
        Agent teammate = Fighter(red, AgentControllerType.None);
        Agent rider = Fighter(blue, AgentControllerType.AI);
        Agent spectator = Fighter(null, AgentControllerType.None);
        fight._currentTournamentAgents = new List<Agent> { fighter, teammate, rider };

        Assert.True(AgentMirror.TryGet(fighter, out var fighterState));
        var mount = ObjectHelper.SkipConstructor<Agent>();
        AgentMirror.Bind(mount, new MirrorAgent { IsMount = true, RiderAgent = rider });

        void Hit(Agent target, Agent attacker, bool blocked = false) =>
            fight.OnScoreHit(target, attacker, null, blocked, false, default, default, blocked ? 0f : 5f, 0f, 0f);

        void AdvanceWithoutRetarget()
        {
            fight.TickRecovery(CoopTournamentFightMissionController.ReengageAfterSeconds - 1f);
            Assert.Null(fighterState.TargetAgent);
        }

        AdvanceWithoutRetarget();
        Hit(fighter, mount);
        AdvanceWithoutRetarget();
        Hit(mount, fighter);
        AdvanceWithoutRetarget();
        Hit(fighter, rider, blocked: true);
        AdvanceWithoutRetarget();

        Hit(fighter, teammate, blocked: true);
        Hit(fighter, spectator, blocked: true);
        fight.TickRecovery(1f);

        Assert.Same(rider, fighterState.TargetAgent);
    }

    [Fact]
    public void IdleContestants_TargetNearestOpponentOnAnotherTeam()
    {
        using var engine = new MissionEngineFixture();
        var red = new MockTeam(BattleSideEnum.Attacker).Shell;
        var blue = new MockTeam(BattleSideEnum.Attacker).Shell;
        var fight = ObjectHelper.SkipConstructor<CoopTournamentFightMissionController>();
        fight._match = ObjectHelper.SkipConstructor<TournamentMatch>();
        Agent first = Fighter(red, AgentControllerType.AI);
        Agent remotePlayer = Fighter(red, AgentControllerType.None);
        Agent second = Fighter(blue, AgentControllerType.AI);
        Agent distantOpponent = Fighter(blue, AgentControllerType.AI);
        fight._currentTournamentAgents = new List<Agent> { first, remotePlayer, distantOpponent, second };

        Assert.True(AgentMirror.TryGet(first, out var firstState));
        Assert.True(AgentMirror.TryGet(second, out var secondState));
        Assert.True(AgentMirror.TryGet(remotePlayer, out var playerState));
        Assert.True(AgentMirror.TryGet(distantOpponent, out var distantOpponentState));
        playerState.Position = new Vec3(10f, 0f, 0f);
        distantOpponentState.Position = new Vec3(20f, 0f, 0f);

        fight.TickRecovery(CoopTournamentFightMissionController.ReengageAfterSeconds);

        Assert.Same(second, firstState.TargetAgent);
        Assert.Same(first, secondState.TargetAgent);
        Assert.Null(playerState.TargetAgent);
        Assert.Same(remotePlayer, distantOpponentState.TargetAgent);
    }

    [Fact]
    public void SpectatorLeavingDuringFight_OnlyContestantKnockoutsScore()
    {
        using var engine = new MissionEngineFixture();
        BannerManager.Initialize();
        var fight = ObjectHelper.SkipConstructor<CoopTournamentFightMissionController>();
        fight.SetAgentRemovalProvider(() => true);
        fight._match = new TournamentMatch(4, 4, 1, TournamentGame.QualificationMode.TeamScore);
        fight._currentTournamentAgents = new List<Agent>();
        for (int seed = 1; seed <= 4; seed++)
        {
            fight._match.AddParticipant(new TournamentParticipant(null, new UniqueTroopDescriptor(seed)), true);
            fight._currentTournamentAgents.Add(Fighter(new MockTeam(BattleSideEnum.Attacker).Shell, AgentControllerType.AI, seed));
        }
        fight._aliveTeams = fight._match.Teams.ToList();
        fight._aliveParticipants = fight._match.Participants.ToList();
        var spectator = Fighter(null, AgentControllerType.None);

        fight.OnAgentRemoved(spectator, null, AgentState.Routed, default);

        Assert.All(fight._match.Teams, team => Assert.Equal(0, team.Score));
        Agent knockedOut = fight._currentTournamentAgents[0];
        Assert.True(AgentMirror.TryGet(knockedOut, out var state));
        state.IsActive = false;
        NativeAgentFields.MarkRemoved(knockedOut, AgentState.Unconscious);
        fight.OnAgentRemoved(knockedOut, fight._currentTournamentAgents[1], AgentState.Unconscious, default);

        Assert.Equal(new[] { 0, 1, 1, 1 }, fight._match.Teams.Select(team => team.Score));
        Assert.DoesNotContain(knockedOut, fight._currentTournamentAgents);
    }

    internal static Agent Fighter(Team? team, AgentControllerType controller, int seed = 0)
    {
        var agent = ObjectHelper.SkipConstructor<Agent>();
        var mirror = new MirrorAgent
        {
            Team = team!,
            Controller = controller,
            Origin = Mock.Of<IAgentOriginBase>(origin => origin.UniqueSeed == seed)
        };
        AgentMirror.Bind(agent, mirror);
        NativeAgentFields.BackForProximityCheck(agent, mirror);
        return agent;
    }

    [Fact]
    public void TournamentFightController_ForwardsBlockedHitToSharedGuardReactionRecorder()
    {
        var controller =
            ObjectHelper.SkipConstructor<
                CoopTournamentFightMissionController>();
        bool recorded = false;
        bool recordedBlocked = false;
        bool recordedMissile = true;
        CombatCollisionResult recordedCollision = default;
        controller.SetGuardReactionRecorder(
            (
                Agent affectedAgent,
                Agent affectorAgent,
                bool isBlocked,
                in Blow recordedBlow,
                in AttackCollisionData recordedCollisionData) =>
            {
                recorded = true;
                recordedBlocked = isBlocked;
                recordedMissile = recordedBlow.IsMissile;
                recordedCollision =
                    recordedCollisionData.CollisionResult;
            });
        var blow = new Blow();
        var collisionData = new AttackCollisionData();

        controller.OnScoreHit(
            null,
            null,
            null,
            true,
            false,
            in blow,
            in collisionData,
            0f,
            0f,
            0f);

        Assert.True(recorded);
        Assert.True(recordedBlocked);
        Assert.False(recordedMissile);
        Assert.Equal(
            collisionData.CollisionResult,
            recordedCollision);
    }

    [Fact]
    public void OnEndMissionRequest_BlocksVanillaProgressionWhileActive()
    {
        var controller =
            ObjectHelper.SkipConstructor<
                CoopTournamentFightMissionController>();

        Assert.Null(controller.OnEndMissionRequest(out var defaultCanLeave));
        Assert.False(defaultCanLeave);

        controller.SetLeaveAllowedProvider(() => false);
        Assert.Null(controller.OnEndMissionRequest(out var activeCanLeave));
        Assert.False(activeCanLeave);
    }

    [Fact]
    public void OnEndMissionRequest_AllowsLeaveOnceCompleted()
    {
        var controller =
            ObjectHelper.SkipConstructor<
                CoopTournamentFightMissionController>();
        controller.SetLeaveAllowedProvider(() => true);

        InquiryData inquiry = controller.OnEndMissionRequest(out var canLeave);

        Assert.Null(inquiry);
        Assert.True(canLeave);
    }
}
