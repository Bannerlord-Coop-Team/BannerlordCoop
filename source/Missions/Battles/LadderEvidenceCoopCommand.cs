#if DEBUG
using Common.Commands;
using GameInterface.Services.MapEvents;
using GameInterface.Services.ObjectManager;
using Missions.Messages;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.Objects.Usables;

namespace Missions.Battles;

/// <summary>Drives the existing ladder use actions from a scoped siege fixture request.</summary>
internal static class LadderEvidenceActions
{
    internal static bool IsLadderAction(string action) => action is
        "ladder-raise" or "ladder-assist" or "ladder-fork" or "ladder-push" or "ladder-stop";

    internal static SiegeLadder FindLadder(Mission mission, int id) => mission?.MissionObjects
        .OfType<SiegeLadder>().FirstOrDefault(ladder => ladder.Id.Id == id);

    internal static LadderEvidenceActionResult Apply(Mission mission, INetworkAgentRegistry registry,
        NetworkSiegeInteractionDebugRequest request)
    {
        var ladder = FindLadder(mission, request.MachineId);
        if (ladder == null || !SiegeMissionAuthorityGate.IsAuthorityKnown)
            return new LadderEvidenceActionResult(false, "Ladder or simulation authority is unavailable.");

        if (request.Action == "ladder-stop")
        {
            int index = request.StandingPointIndex;
            if (index < 0 || index >= ladder.StandingPoints.Count)
                return new LadderEvidenceActionResult(false, "Stop requires the occupied point index.");
            var user = ladder.StandingPoints[index].UserAgent;
            if (user == null || !user.IsActive() || !registry.IsLocallyControlled(user))
                return new LadderEvidenceActionResult(false, "The point has no locally controlled user.");

            user.HandleStopUsingAction();
            return Result(request, registry, user, index, !user.IsUsingGameObject);
        }

        foreach (var agent in FindActors(mission, registry, ladder, request.Action))
        {
            StandingPoint point = FindPoint(ladder, request, agent);
            if (point == null) continue;

            var frame = point.GetUserFrameForAgent(agent);
            var oldPosition = agent.Position;
            agent.TeleportToPosition(frame.Origin.GetGroundVec3());
            float distanceSquared = frame.Origin.AsVec2.DistanceSquared(agent.Position.AsVec2);
            if (!agent.CanReachAndUseObject(point, distanceSquared))
            {
                agent.TeleportToPosition(oldPosition);
                continue;
            }

            agent.LookDirection = frame.Rotation.f;
            agent.HandleStartUsingAction(point, -1);
            bool usingPoint = ReferenceEquals(point.UserAgent, agent) && ReferenceEquals(agent.CurrentlyUsedGameObject, point);
            return Result(request, registry, agent, ladder.StandingPoints.ToList().IndexOf(point), usingPoint);
        }

        return new LadderEvidenceActionResult(false, "No locally controlled actor can use the requested point.");
    }

    internal static IEnumerable<Agent> FindActors(Mission mission, INetworkAgentRegistry registry,
        SiegeLadder ladder, string action)
    {
        bool defender = action is "ladder-fork" or "ladder-push";
        var side = defender ? BattleSideEnum.Defender : BattleSideEnum.Attacker;
        return mission.Agents
            .Where(agent => agent.IsActive() && agent.IsHuman && agent.Team?.Side == side
                && agent.MountAgent == null && !agent.IsUsingGameObject && registry.IsLocallyControlled(agent)
                && (action != "ladder-raise" || agent == mission.MainAgent)
                && (action != "ladder-assist" || agent != mission.MainAgent)
                && (action != "ladder-fork" || agent.Equipment[EquipmentIndex.ExtraWeaponSlot].IsEmpty)
                && (action != "ladder-push" || agent.Equipment[EquipmentIndex.ExtraWeaponSlot].Item == ladder._forkItem))
            .OrderBy(agent => agent != mission.MainAgent)
            .ThenBy(agent => agent.Index);
    }

    private static StandingPoint FindPoint(SiegeLadder ladder, NetworkSiegeInteractionDebugRequest request, Agent agent)
    {
        IEnumerable<StandingPoint> candidates = request.Action switch
        {
            "ladder-fork" => new[] { ladder._forkPickUpStandingPoint },
            "ladder-push" => new[] { ladder._pushingWithForkStandingPoint },
            _ => ladder._attackerStandingPoints,
        };
        int index = request.StandingPointIndex;
        if (index >= ladder.StandingPoints.Count) return null;
        StandingPoint selected = index >= 0 ? ladder.StandingPoints[index] : null;
        return candidates.FirstOrDefault(point => point != null && (selected == null || point == selected)
            && point.IsUsableBySide(agent.Team.Side)
            && !point.HasUser && !point.IsDeactivated && !point.IsDisabledForAgent(agent));
    }

    private static LadderEvidenceActionResult Result(NetworkSiegeInteractionDebugRequest request,
        INetworkAgentRegistry registry, Agent agent, int pointIndex, bool success)
    {
        string id = registry.TryGetAgentInfo(agent, out var info) ? info.AgentId.ToString("N") : null;
        return new LadderEvidenceActionResult(success, success ? null : "The native use action did not finish.",
            request.RequestId, request.Action, id, pointIndex);
    }
}

/// <summary>Reports the outcome after the mission processes a routed ladder action.</summary>
internal sealed record LadderEvidenceActionResult(bool Success, string Message,
    string RequestId = null, string Action = null, string AgentId = null, int PointIndex = -1);

/// <summary>Reads and records one ladder's pose and usable standing points during the same mission.</summary>
public sealed class LadderEvidenceCoopCommand : ICoopCommand
{
    private readonly INetworkAgentRegistry registry;

    public LadderEvidenceCoopCommand(INetworkAgentRegistry registry) => this.registry = registry;

    public string Prefix => "coop.debug.battle";
    public string Name => "ladder_evidence";
    public string Description => "Reads one ladder or starts and stops its pose trace.";
    public CoopCommandSide Side => CoopCommandSide.Client;
    public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
    {
        new ExpectedArgs("action", "state, actors, start or stop."),
        new ExpectedArgs("ladder_id", "Mission object id from ladder_state.", false),
        new ExpectedArgs("path", "New absolute JSON output path for start.", false)
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        var mission = Mission.Current;
        if (mission?.IsSiegeBattle != true)
            return Failed("An active siege mission is required.");
        var trace = mission.GetMissionBehavior<LadderPoseTrace>();
        if (args[0] == "stop" && args.Count == 1)
        {
            if (trace == null) return Failed("No ladder trace is running.");
            mission.RemoveMissionBehavior(trace);
            return Json(new { path = trace.OutputPath, frames = trace.Count, trace.Truncated });
        }

        if (args.Count < 2 || !int.TryParse(args[1], out int ladderId))
            return Failed("Expected an action and a ladder id from ladder_state.");
        var ladder = LadderEvidenceActions.FindLadder(mission, ladderId);
        if (ladder == null) return Failed("That ladder was not found.");

        if (args[0] == "actors" && args.Count == 2)
        {
            return Json(new
            {
                raise = FindActorId("ladder-raise", mission, ladder),
                assist = FindActorId("ladder-assist", mission, ladder),
                defender = FindActorId("ladder-fork", mission, ladder)
            });
        }

        if (args[0] == "state" && args.Count == 2)
            return Json(LadderPoseTrace.ReadPose(ladder, registry, LadderPoseTrace.ClipNames(ladder), 0));

        if (args[0] != "start" || args.Count != 3 || !System.IO.Path.IsPathRooted(args[2]) || trace != null)
            return Failed("Start needs a ladder id and a new absolute output path.");

        var outputPath = System.IO.Path.GetFullPath(args[2]);
        if (File.Exists(outputPath)) return Failed("Choose a new output path.");
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(outputPath));
        mission.AddMissionBehavior(new LadderPoseTrace(ladder, registry, outputPath));
        return Json(new { path = outputPath, ladderId });
    }

    private static CoopCommandResult Json(object result) => new(true, "LIVE_TEST_JSON=" + JsonConvert.SerializeObject(result));
    private string FindActorId(string action, Mission mission, SiegeLadder ladder)
    {
        var agent = LadderEvidenceActions.FindActors(mission, registry, ladder, action).FirstOrDefault();
        return agent != null && registry.TryGetAgentInfo(agent, out var info) ? info.AgentId.ToString("N") : null;
    }

    private static CoopCommandResult Failed(string reason) => new(false, reason, "ladder_evidence_failed");
}

/// <summary>Stages a real late join by holding the observer's membership announcement until the exchange.</summary>
internal sealed class LadderJoinEvidenceCoopCommand : ICoopCommand
{
    private readonly BattleHostHandler battleHost;
    private readonly IObjectManager objects;

    public LadderJoinEvidenceCoopCommand(BattleHostHandler battleHost, IObjectManager objects)
    {
        this.battleHost = battleHost;
        this.objects = objects;
    }

    public string Prefix => "coop.debug.battle";
    public string Name => "ladder_join";
    public string Description => "Holds, inspects or releases the observer's siege membership announcement.";
    public CoopCommandSide Side => CoopCommandSide.Client;
    public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
    {
        new ExpectedArgs("action", "hold, state or release.")
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        var mapEvent = MobileParty.MainParty?.MapEvent;
        if (args.Count != 1 || mapEvent?.IsSiegeAssault != true || !objects.TryGetId(mapEvent, out string eventId))
            return Failed("A registered siege assault is required.");

        if (args[0] == "hold" && Mission.Current == null && battleHost.ArmLadderMembershipHold(eventId))
            return Json(new { eventId, held = true });
        if (args[0] == "release" && battleHost.ReleaseLadderMembership(eventId))
            return Json(new { eventId, released = true });
        if (args[0] == "state")
            return Json(new { eventId, pending = battleHost.CanReleaseLadderMembership(eventId) });
        return Failed("The membership hold or release cannot run in the current state.");
    }

    private static CoopCommandResult Json(object result) => new(true, "LIVE_TEST_JSON=" + JsonConvert.SerializeObject(result));
    private static CoopCommandResult Failed(string reason) => new(false, reason, "ladder_join_failed");
}

/// <summary>Collects bounded, timestamped ladder pose samples on the mission thread.</summary>
internal sealed class LadderPoseTrace : MissionBehavior
{
    private const int MaximumSamples = 5400;
    private const double SampleIntervalSeconds = 0.04;
    private readonly SiegeLadder ladder;
    private readonly INetworkAgentRegistry registry;
    private readonly Dictionary<int, string> clips;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly List<object> samples = new();
    private readonly DateTime startedUtc = DateTime.UtcNow;
    private double nextSample;

    internal LadderPoseTrace(SiegeLadder ladder, INetworkAgentRegistry registry, string path)
    {
        this.ladder = ladder;
        this.registry = registry;
        clips = ClipNames(ladder);
        OutputPath = path;
    }

    internal string OutputPath { get; }
    internal int Count => samples.Count;
    internal bool Truncated { get; private set; }
    public override MissionBehaviorType BehaviorType => MissionBehaviorType.Other;

    public override void OnMissionTick(float dt)
    {
        double seconds = clock.Elapsed.TotalSeconds;
        if (seconds < nextSample) return;
        if (samples.Count >= MaximumSamples)
        {
            Truncated = true;
            return;
        }

        samples.Add(ReadPose(ladder, registry, clips, seconds));
        nextSample = seconds + SampleIntervalSeconds;
    }

    public override void OnRemoveBehavior()
    {
        using var file = new FileStream(OutputPath, FileMode.CreateNew);
        using var writer = new StreamWriter(file);
        writer.Write(JsonConvert.SerializeObject(new { startedUtc, Truncated, samples }));
    }

    internal static Dictionary<int, string> ClipNames(SiegeLadder ladder)
    {
        var names = new Dictionary<int, string>();
        foreach (string clip in new[]
        {
            ladder.IdleAnimation, ladder.RaiseAnimation, ladder.RaiseAnimationWithoutRootBone,
            ladder.PushBackAnimation, ladder.PushBackAnimationWithoutRootBone, ladder.TrembleGroundAnimation,
            ladder.TrembleWallHeavyAnimation, ladder.TrembleWallLightAnimation
        })
        {
            int index = MBAnimation.GetAnimationIndexWithName(clip);
            if (index >= 0) names[index] = clip;
        }
        return names;
    }

    internal static object ReadPose(SiegeLadder ladder, INetworkAgentRegistry registry,
        Dictionary<int, string> clips, double elapsed)
    {
        var skeleton = ladder._ladderSkeleton;
        var root = ladder._ladderObject.GameEntity.GetGlobalFrame();
        var body = root.TransformToParent(skeleton.GetBoneEntitialFrameWithIndex(0));
        body.rotation.RotateAboutForward((float)(Math.PI / 2));
        var direction = body.rotation.f;
        int clipIndex = skeleton.GetAnimationIndexAtChannel(0);
        clips.TryGetValue(clipIndex, out string clip);
        return new
        {
            elapsed,
            utc = DateTime.UtcNow,
            engineFrame = Utilities.EngineFrameNo,
            ladderId = ladder.Id.Id,
            state = ladder.State.ToString(),
            mode = ladder._animationState.ToString(),
            clip,
            clipIndex,
            speed = clipIndex >= 0 ? skeleton.GetAnimationSpeedAtChannel(0) : 0f,
            progress = clipIndex >= 0 ? skeleton.GetAnimationParameterAtChannel(0) : 0f,
            angleDegrees = Math.Atan2(direction.z, direction.AsVec2.Length) * (180.0 / Math.PI),
            simulator = SiegeMissionAuthorityGate.IsMachineSimulatedLocally(ladder.Id.Id),
            points = ladder.StandingPoints.Select((point, index) => new
            {
                id = point.Id.Id,
                index,
                point.IsDeactivated,
                point.IsDisabledForPlayers,
                actorId = point.UserAgent != null && registry.TryGetAgentInfo(point.UserAgent, out var info)
                    ? info.AgentId.ToString("N") : null
            }).ToArray()
        };
    }
}
#endif
