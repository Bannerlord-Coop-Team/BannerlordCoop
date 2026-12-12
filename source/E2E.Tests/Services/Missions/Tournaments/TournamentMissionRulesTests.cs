using Common.Util;
using GameInterface.Services.Entity;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Tournaments;
using GameInterface.Services.Tournaments.Data;
using GameInterface.Services.Time.UI;
using GameInterface.Services.UI.PlayerNameplates;
using HarmonyLib;
using Missions;
using Missions.Tournaments;
using Missions.Tournaments.Spectators;
using Moq;
using System.Reflection;
using SandBox.Missions.MissionLogics;
using SandBox.Missions.MissionLogics.Arena;
using SandBox.Tournaments.MissionLogics;
using TaleWorlds.CampaignSystem.TournamentGames;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.Source.Missions;

namespace E2E.Tests.Services.Missions.Tournaments;

public class TournamentMissionRulesTests
{
    private static TournamentContestantData Contestant(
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

    private static TournamentSessionSnapshot Snapshot(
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

    private static TournamentAgentSpawnData Agent(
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
        // This class runs without a test environment, but the process-wide Harmony patches from earlier
        // environment-based tests stay applied, and MBObjectBasePatches gates the StringId setter on the
        // ambient sync policy. AllowedThread makes ItemObject construction run the original regardless of
        // what container state a previously-run test left behind.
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
    public void StartHostMatch_LeavesBothNativeContestantsWithPositiveHealth()
    {
        var behavior = ObjectHelper.SkipConstructor<CoopTournamentBehavior>();
        BannerManager.Initialize();
        var round = new TournamentRound(2, 1, 2, 1, TournamentGame.QualificationMode.TeamScore);
        round.AddParticipant(new TournamentParticipant(null, new UniqueTroopDescriptor(11)), true);
        round.AddParticipant(new TournamentParticipant(null, new UniqueTroopDescriptor(22)), true);
        behavior.Rounds = new[] { round };
        var fight = ObjectHelper.SkipConstructor<CoopTournamentFightMissionController>();
        var controller = ObjectHelper.SkipConstructor<CoopTournamentController>();
        TournamentSessionSnapshot snapshot = Snapshot(new[]
        {
            Contestant("npc", "npc-character", 11),
            Contestant("human", "human-character", 22, "host", true)
        });
        var session = new TournamentMissionSession(Mock.Of<IControllerIdProvider>(
            provider => provider.ControllerId == snapshot.HostControllerId));
        session.TryApplyState(snapshot.SessionId, snapshot.MissionInstanceId, snapshot.Revision,
            snapshot.BracketRevision, snapshot.CurrentMatchId, snapshot.HostControllerId, snapshot.SuccessorControllerIds);
        AccessTools.Field(typeof(CoopTournamentController), "session").SetValue(controller, session);
        AccessTools.Field(typeof(CoopTournamentController), "tournamentBehavior").SetValue(controller, behavior);
        AccessTools.Field(typeof(CoopTournamentController), "fightController").SetValue(controller, fight);
        AccessTools.Field(typeof(CoopTournamentController), "snapshot").SetValue(controller, snapshot);

        var mission = ObjectHelper.SkipConstructor<Mission>();
        mission._missionMode = MissionMode.Tournament;
        Mission previousMission = Mission._current;
        var harmony = new Harmony($"{nameof(StartHostMatch_LeavesBothNativeContestantsWithPositiveHealth)}.{Guid.NewGuid()}");
        MethodInfo nativeStart = AccessTools.Method(typeof(TournamentFightMissionController), nameof(TournamentFightMissionController.StartMatch));
        MethodInfo spawn = AccessTools.Method(typeof(TournamentMissionRulesTests), nameof(SpawnTwoNativeContestants));
        try
        {
            harmony.Patch(nativeStart, prefix: new HarmonyMethod(spawn));
            Mission._current = mission;

            AccessTools.Method(typeof(CoopTournamentController), "TryStartHostMatch").Invoke(controller, null);

            Assert.Equal(TournamentMatch.MatchState.Started, round.CurrentMatch.State);
            Assert.Collection(fight._currentTournamentAgents,
                wounded => Assert.Equal(1f, wounded.Health),
                healthy => Assert.Equal(63f, healthy.Health));
        }
        finally
        {
            Mission._current = previousMission;
            harmony.Unpatch(nativeStart, HarmonyPatchType.All, harmony.Id);
        }
    }

    private static bool SpawnTwoNativeContestants(TournamentFightMissionController __instance)
    {
        var wounded = ObjectHelper.SkipConstructor<Agent>();
        var healthy = ObjectHelper.SkipConstructor<Agent>();
        healthy._health = 63f;
        __instance._currentTournamentAgents = new List<Agent> { wounded, healthy };
        return false;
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
