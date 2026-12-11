#if DEBUG
using Common.Commands;
using Common.PacketHandlers;
using HarmonyLib;
using Missions.Agents.Packets;
using Missions.Agents.Voice;
using Missions.Services.Network;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace Missions.Diagnostics;

/// <summary>Counts order presentation calls for one issuer on the local mission copy.</summary>
public sealed class BattleOrderEvidenceCommand : ICoopCommand
{
    private readonly INetworkAgentRegistry registry;

    public BattleOrderEvidenceCommand(INetworkAgentRegistry registry) => this.registry = registry;

    public string Prefix => "coop.debug.battle";
    public string Name => "order_evidence";
    public string Description => "Start or stop tracing one agent's command gesture, voice, and order packets.";
    public CoopCommandSide Side => CoopCommandSide.Client;
    public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
    {
        new ExpectedArgs("action", "start or stop.", true),
        new ExpectedArgs("agent_id", "Registered mission agent id, required for start.", false),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        var mission = Mission.Current;
        if (mission == null) return Failed("No active battle mission.");
        var capture = mission.GetMissionBehavior<BattleOrderEvidence>();
        switch (args[0])
        {
            case "start":
                if (args.Count != 2 || !Guid.TryParse(args[1], out Guid agentId)
                    || !registry.TryGetAgentInfo(agentId, out var subject) || subject.Agent?.IsActive() != true)
                {
                    return Failed("Specify the registered, active order issuer.");
                }
                if (capture?.Recording == true) return Failed("Order evidence is already recording.");
                if (capture != null) mission.RemoveMissionBehavior(capture);
                mission.AddMissionBehavior(new BattleOrderEvidence(subject));
                return new CoopCommandResult(true, $"ORDER_EVIDENCE_STARTED agent={agentId:D}");
            case "stop":
                if (capture == null) return Failed("Order evidence has not started.");
                capture.Stop();
                return new CoopCommandResult(true, "ORDER_EVIDENCE_STOPPED\nLIVE_TEST_JSON=" + capture.Snapshot());
            default:
                return Failed("Expected start or stop.");
        }
    }

    private static CoopCommandResult Failed(string message) => new CoopCommandResult(false, message, "command_failed");
}

/// <summary>Records the exact native and co-op calls within a bounded debug measurement window.</summary>
internal sealed class BattleOrderEvidence : MissionBehavior
{
    private const int MaximumEvents = 128;
    private const int MaximumSeconds = 45;
    private readonly CoopAgentInfo subject;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly DateTime startedUtc = DateTime.UtcNow;
    private readonly Harmony harmony = new Harmony("coop.order_evidence." + Guid.NewGuid().ToString("N"));
    private readonly List<object> events = new List<object>();
    private readonly Dictionary<int, string> acknowledgments = new Dictionary<int, string>();
    private int droppedEvents;
    private bool lastPacketHadGesture;
    private bool lastPacketHadGuard;

    internal bool Recording { get; private set; }
    public override MissionBehaviorType BehaviorType => MissionBehaviorType.Other;

    internal BattleOrderEvidence(CoopAgentInfo subject)
    {
        this.subject = subject;
        try
        {
            foreach (string name in new[] { "move", "attack", "stop", "formation" })
            {
                int id = SoundEvent.GetEventIdFromString("event:/alerts/nods/" + name);
                if (id >= 0) acknowledgments[id] = name;
            }
            Patch(AccessTools.Method(typeof(OrderController), "FireOnOrderIssued"), nameof(OnOrderIssued));
            Patch(AccessTools.Method(typeof(MBSoundEvent), nameof(MBSoundEvent.PlaySound),
                new[] { typeof(int), typeof(SoundEventParameter).MakeByRefType(), typeof(Vec3) }), nameof(OnAcknowledgment));
            Patch(AccessTools.Method(typeof(Agent), nameof(Agent.SetActionChannel)), nameof(OnActionSet));
            Patch(AccessTools.Method(typeof(VanillaOrderVoiceService), nameof(VanillaOrderVoiceService.TryPlay)), nameof(OnVoicePlayed));
            Patch(AccessTools.Method(typeof(Agent), nameof(Agent.MakeVoice), new[]
            {
                typeof(SkinVoiceManager.SkinVoiceType), typeof(SkinVoiceManager.CombatVoiceNetworkPredictionType),
            }), nameof(OnVanillaVoice));
            Patch(AccessTools.Method(typeof(LiteNetP2PClient), nameof(LiteNetP2PClient.Send),
                new[] { typeof(string), typeof(IPacket), typeof(byte[]) }), nameof(OnPacketSent));
            Recording = true;
        }
        catch
        {
            harmony.UnpatchAll(harmony.Id);
            throw;
        }
    }

    public override void OnEndMission() => Stop();
    public override void OnRemoveBehavior() => Stop();

    public override void OnMissionTick(float dt)
    {
        if (clock.Elapsed.TotalSeconds >= MaximumSeconds) Stop();
    }

    internal void Stop()
    {
        if (!Recording) return;
        Recording = false;
        harmony.UnpatchAll(harmony.Id);
    }

    internal string Snapshot() => JsonConvert.SerializeObject(new
    {
        subject.AgentId,
        startedUtc,
        durationMs = clock.Elapsed.TotalMilliseconds,
        acknowledgmentTypes = acknowledgments.Count,
        droppedEvents,
        events,
    });

    private void Record(string kind, object details)
    {
        if (events.Count == MaximumEvents)
        {
            droppedEvents++;
            return;
        }
        events.Add(new { kind, ms = clock.Elapsed.TotalMilliseconds, utc = DateTime.UtcNow, details });
    }

    private void Patch(MethodInfo target, string postfix) =>
        harmony.Patch(target, postfix: new HarmonyMethod(AccessTools.Method(typeof(BattleOrderEvidence), postfix)));

    private static BattleOrderEvidence Current => Mission.Current?.GetMissionBehavior<BattleOrderEvidence>();

    private static void OnOrderIssued(OrderController __instance, OrderType __0)
    {
        var capture = Current;
        if (capture?.Recording == true && __instance.Owner == capture.subject.Agent)
            capture.Record("tacticalOrder", new { order = __0.ToString() });
    }

    private static void OnAcknowledgment(int __0, bool __result)
    {
        var capture = Current;
        if (capture?.Recording == true && capture.acknowledgments.TryGetValue(__0, out var name))
            capture.Record("acknowledgment", new { name, played = __result });
    }

    private static void OnActionSet(Agent __instance, int __0, ref ActionIndexCache __1, bool __result)
    {
        var capture = Current;
        if (capture?.Recording == true && __instance == capture.subject.Agent
            && AgentActionData.IsOrderGestureAction(__1.Index))
        {
            capture.Record("gesture", new
            {
                channel = __0,
                action = AgentActionData.GetActionNameWithCode(__1.Index),
                accepted = __result,
            });
        }
    }

    private static void OnVoicePlayed(Agent __0, VanillaOrderVoiceClip __1, bool __result)
    {
        var capture = Current;
        if (capture?.Recording == true && __0 == capture.subject.Agent && __result)
            capture.Record("voice", new { type = __1.VoiceTypeId, clip = __1.SampleName });
    }

    private static void OnVanillaVoice(Agent __instance, SkinVoiceManager.SkinVoiceType __0, bool __runOriginal)
    {
        var capture = Current;
        if (capture?.Recording == true && __instance == capture.subject.Agent && __runOriginal)
            capture.Record("vanillaVoice", new { type = __0.TypeID });
    }

    private static void OnPacketSent(IPacket __1, byte[] __2)
    {
        if (__1 is not AgentActionPacket packet || packet.AgentIds == null) return;
        var capture = Current;
        if (capture?.Recording != true) return;
        int index = Array.IndexOf(packet.AgentIds, capture.subject.AgentId);
        if (index < 0) return;

        var data = packet.Actions[index];
        int action1Index = data.GetActionSnapshot(1)?.Index ?? ActionIndexCache.act_none.Index;
        bool gesture = AgentActionData.IsOrderGestureAction(action1Index);
        bool exit = !gesture && capture.lastPacketHadGesture;
        bool guard = data.DefendFlags != Agent.MovementControlFlag.None;
        if (gesture || exit)
        {
            bool combined = packet.AgentIds.Length != 1 || data.Equipment.HasValue || data.PilotSeat.HasValue
                || data.Action0Speed.HasValue || guard || capture.lastPacketHadGuard;
            capture.Record("gesturePacket", new { bytes = __2.Length, gesture, exit, combined });
        }
        capture.lastPacketHadGesture = gesture;
        capture.lastPacketHadGuard = guard;
    }
}
#endif
