using HarmonyLib;
using Newtonsoft.Json.Linq;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.ObjectSystem;

namespace BattleLab;

/// <summary>Spawn matching agents and register their network identities on this peer.</summary>
internal sealed class Actors
{
    private readonly Mission mission;
    private readonly BattlePeer peer;
    private readonly string[] peers;
    private readonly string role;
    private readonly Team attackers;
    private readonly Team defenders;
    private readonly Dictionary<int, Agent> agents = new();
    private readonly Dictionary<int, Motion> motions = new();
    private Action captured;
    private Agent targetNextTick;
    private long sequence;

    public BattleRecorder Recorder { get; }

    public Actors(Mission mission, BattlePeer peer, string[] peers, string role, StreamWriter trace)
    {
        this.mission = mission;
        this.peer = peer;
        this.peers = peers;
        this.role = role;
        Recorder = new BattleRecorder(peer, agents, trace);
        attackers = mission.Teams.Add(BattleSideEnum.Attacker);
        defenders = mission.Teams.Add(BattleSideEnum.Defender);
        mission.PlayerTeam = attackers;
    }

    public object Execute(JObject request, float time, int frame)
    {
        switch ((string)request["op"])
        {
            case "spawn":
                int spawnId = (int)request["actor"];
                Spawn(spawnId, (string)request["troop"], (string)request["owner"],
                    new Vec2((float)request["x"], (float)request["y"]), (bool)request["defender"],
                    (int?)request["replicaTargetFrame"]);
                Recorder.Record(spawnId, agents[spawnId], time, frame);
                return time;
            case "melee":
            case "shoot":
            case "block":
                var actor = agents[(int)request["actor"]];
                if (!peer.IsOwner(actor) || actor.GetComponent<FootInput>() is not { } input)
                    throw new InvalidOperationException("Combat requires a locally owned actor on foot");
                var target = request["target"] == null ? null : agents[(int)request["target"]];
                input.Start((string)request["op"], target, time, (float)request["duration"]);
                return time;
            case "inspect":
                return Recorder.Inspect((int)request["actor"]);
            case "snapshot":
                return Recorder.Snapshot(time);
            case "capture":
                captured = peer.CapturePose(agents[(int)request["actor"]], ++sequence);
                return sequence;
            case "resend":
                if (captured == null) throw new InvalidOperationException("No captured pose");
                captured();
                return time;
            case "drive":
                var ids = request["actor"] is JArray group ? group.ToObject<int[]>() : new[] { (int)request["actor"] };
                if (ids.Length == 0) throw new InvalidDataException("Drive requires at least one actor");
                foreach (var id in ids)
                {
                    if (!peer.IsOwner(agents[id]))
                        throw new InvalidOperationException($"Cannot drive remote actor {id}");
                    if (motions.TryGetValue(id, out var current) && current.Active(time))
                        throw new InvalidOperationException($"Already driving actor {id}");
                    motions[id] = new Motion(agents[id], time, (float)request["duration"], (int)request["hz"],
                        (float?)request["speed"]);
                }
                return time;
            case "suppressCharge":
                Console.WriteLine("DIAGNOSTIC ONLY: disabling local charge callback");
                new Harmony("coop.sandbox.control").Patch(AccessTools.Method(typeof(Mission), "ChargeDamageCallback"),
                    prefix: new HarmonyMethod(typeof(Actors), nameof(SkipCharge)));
                return time;
            default:
                throw new InvalidDataException("Unknown actor operation");
        }
    }

    private static bool SkipCharge() => false;

    private void Spawn(int id, string troop, string owner, Vec2 point, bool defender, int? replicaTargetFrame)
    {
        if (agents.ContainsKey(id) || (!peers.Contains(owner) && peers.Length != 1))
            throw new InvalidDataException("Duplicate actor or unknown owner");
        var unit = MBObjectManager.Instance.GetObject<BasicCharacterObject>(troop);
        if (unit == null) throw new InvalidDataException($"Missing troop {troop}");
        var controller = owner == role ? AgentControllerType.AI : AgentControllerType.None;
        var actor = mission.SpawnAgent(new AgentBuildData(unit).Team(defender ? defenders : attackers).Controller(controller)
            .InitialPosition(new Vec3(point, mission.Scene.GetTerrainHeight(point) + 0.1f))
            .InitialDirection(new Vec2(defender ? -1 : 1, 0)).NoHorses(false));
        if (owner == role)
        {
            actor.SetIsAIPaused(true);
            if (!actor.HasMount)
            {
                actor.AddComponent(new FootInput(actor));
                actor.SetHasOnAiInputSetCallback(true);
            }
        }
        peer.Register(actor, owner, id);
        agents.Add(id, actor);
        if (owner == role) return;
        if (replicaTargetFrame == 0) SetInitialTarget(actor);
        if (replicaTargetFrame == 1) targetNextTick = actor;
    }

    private static void SetInitialTarget(Agent actor)
    {
        actor.SetTargetPositionAndDirection(actor.Position.AsVec2, actor.LookDirection);
    }

    public void Tick(float time)
    {
        if (targetNextTick != null)
        {
            SetInitialTarget(targetNextTick);
            targetNextTick = null;
        }
        foreach (var (id, motion) in motions)
        {
            if (!motion.Actor.IsActive())
            {
                motions.Remove(id);
                continue;
            }
            bool finished = !motion.Step(time, mission.Scene);
            if (peers.Length > 1 && (finished || motion.Publish(time)))
                peer.CapturePose(motion.Actor, ++sequence)();
            if (finished) motions.Remove(id);
        }
        foreach (var actor in agents.Values)
            actor.GetComponent<FootInput>()?.Tick(time);
    }
}
