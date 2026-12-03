#if DEBUG
using Common;
using Common.Commands;
using Common.Messaging;
using GameInterface;
using GameInterface.Services.MapEvents.Messages;
using Missions.Messages;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.View.Screens;
using TaleWorlds.ScreenSystem;
using Path = System.IO.Path;

namespace Missions.Battles;

/// <summary>Records an agent's panic and formation traffic in a live battle.</summary>
internal sealed class MoralePanicTraceCoopCommand : ICoopCommand
{
    public string Prefix => "coop.debug.battle";
    public string Name => "morale_panic_trace";
    public string Description => "Records native panics and formation clears, with an optional observer camera.";
    public CoopCommandSide Side => CoopCommandSide.Client;
    public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
    {
        new ExpectedArgs("action", "Start or stop the trace."),
        new ExpectedArgs("agent_id", "The selected agent for start.", isRequired: false),
        new ExpectedArgs("directory", "An empty absolute evidence directory for start.", isRequired: false),
        new ExpectedArgs("camera", "Pass follow to follow with the observer camera.", isRequired: false),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        Mission mission = Mission.Current;
        var trace = mission?.GetMissionBehavior<MoralePanicTrace>();
        if (args[0] == "stop" && args.Count == 1 && trace != null)
            return new CoopCommandResult(true, $"Morale panic trace written to {trace.Stop()}.");

        if (args[0] != "start" || args.Count < 3 || (args.Count == 4 && args[3] != "follow")
            || trace != null || mission?.GetMissionBehavior<CoopBattleController>() == null
            || !Guid.TryParse(args[1], out var agentId) || !Path.IsPathRooted(args[2])
            || !ContainerProvider.TryResolve<INetworkAgentRegistry>(out var registry)
            || !registry.TryGetAgentInfo(agentId, out var info) || info.Agent == null || !info.Agent.IsActive()
            || !ContainerProvider.TryResolve<IMessageBroker>(out var broker))
            return new CoopCommandResult(false, "Start a trace for a registered battle agent or stop its existing trace.", "invalid_panic_trace");

        var screen = args.Count == 4 ? ScreenManager.TopScreen as MissionScreen : null;
        if (args.Count == 4 && screen?.CombatCamera == null)
            return new CoopCommandResult(false, "The mission screen is unavailable for the observer camera.", "panic_trace_screen_unavailable");

        var directory = Directory.CreateDirectory(Path.GetFullPath(args[2]));
        if (directory.EnumerateFileSystemInfos().Any())
            return new CoopCommandResult(false, "The panic trace directory must be empty.", "panic_trace_directory_in_use");

        mission.AddMissionBehavior(new MoralePanicTrace(broker, agentId, info.Agent, directory.FullName, screen));
        return new CoopCommandResult(true, $"Started morale panic trace for agent={agentId:N}.");
    }
}

/// <summary>Collects bounded state on the engine thread for one selected agent.</summary>
internal sealed class MoralePanicTrace : MissionBehavior
{
    private const int DurationMs = 90_000;
    private readonly IMessageBroker broker;
    private readonly Guid agentId;
    private readonly Agent agent;
    private readonly string directory;
    private readonly MissionScreen screen;
    private readonly Camera camera;
    private readonly Camera previousCamera;
    private readonly DateTime startUtc = DateTime.UtcNow;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly List<object> events = new();
    private bool wasFormed;
    private bool saved;
    private bool agentDeleted;

    public MoralePanicTrace(IMessageBroker broker, Guid agentId, Agent agent, string directory, MissionScreen screen)
    {
        this.broker = broker;
        this.agentId = agentId;
        this.agent = agent;
        this.directory = directory;
        this.screen = screen;
        if (screen != null)
        {
            previousCamera = screen.CustomCamera;
            camera = Camera.CreateCamera();
            camera.FillParametersFrom(screen.CombatCamera);
            FollowAgent();
            screen.CustomCamera = camera;
        }
        wasFormed = agent.Formation != null;
        broker.Subscribe<BattleAgentFormationChanged>(OnFormationChanged);
        broker.Subscribe<NetworkBattleAgentFleeing>(OnFleeingReceived);
        broker.Subscribe<NetworkBattleAgentFormations>(OnFormationBatchReceived);
    }

    public override MissionBehaviorType BehaviorType => MissionBehaviorType.Other;

    public override void OnAgentFleeing(Agent affectedAgent)
    {
        if (clock.IsRunning && affectedAgent == agent)
            events.Add(new { ms = clock.Elapsed.TotalMilliseconds, kind = "native-panic", formation = FormationIndex });
    }

    public override void OnAgentDeleted(Agent affectedAgent)
    {
        if (affectedAgent == agent) agentDeleted = true;
    }

    private void OnFormationChanged(MessagePayload<BattleAgentFormationChanged> payload)
    {
        if (!clock.IsRunning || payload.What.Agent != agent) return;
        bool formed = agent.Formation != null;
        if (wasFormed && !formed)
            events.Add(new { ms = clock.Elapsed.TotalMilliseconds, kind = "formation-clear" });
        wasFormed = formed;
    }

    private void OnFleeingReceived(MessagePayload<NetworkBattleAgentFleeing> payload)
    {
        if (payload.What.AgentId == agentId)
            GameThread.RunSafe(() => RecordNetworkEvent("panic-message", null, payload.What.AuthorityRevision));
    }

    private void OnFormationBatchReceived(MessagePayload<NetworkBattleAgentFormations> payload)
    {
        foreach (var data in payload.What.Agents ?? Array.Empty<BattleAgentFormationData>())
        {
            if (data?.AgentId == agentId)
                GameThread.RunSafe(() => RecordNetworkEvent("formation-entry", data.FormationIndex, data.AuthorityRevision));
        }
    }

    private void RecordNetworkEvent(string kind, int? formation, long revision)
    {
        if (clock.IsRunning) events.Add(new { ms = clock.Elapsed.TotalMilliseconds, kind, formation, revision });
    }

    public override void OnMissionTick(float dt)
    {
        if (!clock.IsRunning) return;
        if (clock.ElapsedMilliseconds >= DurationMs)
        {
            GameThread.RunSafe(() => Stop(), context: nameof(MoralePanicTrace));
            return;
        }

        if (screen != null && !agentDeleted && agent.IsActive()) FollowAgent();
    }

    private int FormationIndex => agent.Formation == null ? -1 : (int)agent.Formation.FormationIndex;

    private void FollowAgent()
    {
        Vec3 target = agent.Position + (Vec3.Up * 0.8f);
        camera.LookAt(target + new Vec3(4f, -6f, 3f), target, Vec3.Up);
    }

    public string Stop()
    {
        string path = Path.Combine(directory, "trace.json");
        if (saved) return path;
        if (clock.IsRunning)
        {
            clock.Stop();
            broker.Unsubscribe<BattleAgentFormationChanged>(OnFormationChanged);
            broker.Unsubscribe<NetworkBattleAgentFleeing>(OnFleeingReceived);
            broker.Unsubscribe<NetworkBattleAgentFormations>(OnFormationBatchReceived);
            if (screen != null)
            {
                if (ReferenceEquals(screen.CustomCamera, camera)) screen.CustomCamera = previousCamera;
                camera.ReleaseCamera();
            }
        }
        File.WriteAllText(path, JsonConvert.SerializeObject(new
        {
            agentId, startUtc, durationMs = clock.ElapsedMilliseconds, events,
        }));
        saved = true;
        return path;
    }

    public override void OnEndMission() => GameThread.RunSafe(() => Stop(), context: nameof(MoralePanicTrace));
    public override void OnRemoveBehavior() => GameThread.RunSafe(() => Stop(), context: nameof(MoralePanicTrace));
}
#endif
