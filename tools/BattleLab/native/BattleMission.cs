using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Env = System.Environment;

namespace BattleLab;

/// <summary>Standard input is independent of the battle link. Only this mission tick touches the engine.</summary>
internal sealed class BattleMission : MissionLogic
{
    private readonly string role = Env.GetEnvironmentVariable("BATTLE_ROLE");
    private readonly string runId = Env.GetEnvironmentVariable("BATTLE_RUN_ID");
    private BattlePeer peer;
    private BattleTransport transport;
    private Actors actors;
    private StreamWriter trace;
    private float time;
    private int frame;
    private int startedFrame;
    private float startedTime;
    private float due;
    private Task<string> input;
    private int command;
    private bool finishing;

    public override void AfterStart()
    {
        try
        {
            var peers = JsonConvert.DeserializeObject<string[]>(Env.GetEnvironmentVariable("BATTLE_PEERS"));
            if (!peers.Contains(role) || peers.Distinct().Count() != peers.Length)
                throw new InvalidDataException("Invalid participant identities");
            if (peers.Length > 1)
                transport = new BattleTransport(peers, role, runId);
            peer = new BattlePeer(role, peers, transport);
            trace = new StreamWriter(Path.Combine(Env.GetEnvironmentVariable("BATTLE_RESULTS"), "trace.csv"));
            MultiplayerOptions.OptionType.NumberOfBotsTeam1.SetValue(1);
            actors = new Actors(Mission, peer, peers, role, trace);
            transport?.Start(Env.GetEnvironmentVariable("BATTLE_HOST"), int.Parse(Env.GetEnvironmentVariable("BATTLE_PORT")));
            input = Task.Run(Console.ReadLine);
        }
        catch (Exception error) { Close(error); }
    }

    public override void OnMissionTick(float dt)
    {
        try
        {
            if (actors == null) return;
            transport?.Poll(time);
            if (transport is { Ready: false }) return;
            time += dt;
            frame++;
            peer.Tick(time, dt);
            // Native physics continues while the last reliable messages drain.
            bool complete = finishing && transport is not { Complete: false };
            if (complete) peer.Flush();
            if (!finishing) actors.Tick(time);
            actors.Recorder.RecordFrame(time, frame);
            if (finishing)
            {
                if (!complete) return;
                Reply(actors.Recorder.Snapshot(time));
                Close(null);
                return;
            }
            if (input == null)
            {
                if (time >= due) Reply(time);
                return;
            }
            if (!input.IsCompleted) return;
            var request = JObject.Parse(input.GetAwaiter().GetResult() ?? throw new EndOfStreamException("Controller closed"));
            input = null;
            Execute(request);
        }
        catch (Exception error)
        {
            if (input == null && !finishing) Reply(null, error.Message);
            Close(error);
        }
    }

    private void Execute(JObject request)
    {
        command = (int)request["id"];
        startedFrame = frame;
        startedTime = time;
        switch ((string)request["op"])
        {
            case "ready":
                Reply(time);
                break;
            case "wait":
                float seconds = (float)request["seconds"];
                if (!(seconds > 0)) throw new InvalidDataException("Expected positive wait");
                due = time + seconds;
                break;
            case "conditions":
                if (transport == null) throw new InvalidOperationException("No multiplayer link");
                int delay = (int)request["delay"];
                float cutoff = (float)request["cutoff"];
                if (delay < 0 || cutoff < 0) throw new InvalidDataException("Expected nonnegative conditions");
                transport.Configure(new NetworkConditions(delay, cutoff));
                Reply(time);
                break;
            case "finish":
                transport?.Finish();
                finishing = true;
                break;
            default:
                Reply(actors.Execute(request, time, frame));
                break;
        }
    }

    public override void OnAgentShootMissile(Agent shooter, EquipmentIndex weaponIndex, Vec3 position,
        Vec3 velocity, Mat3 orientation, bool hasRigidBody, int forcedMissileIndex)
        => actors?.Recorder.ObserveShot(shooter, time);

    public override void OnMeleeHit(Agent attacker, Agent victim, bool canceled, AttackCollisionData data)
        => actors?.Recorder.ObserveContact("melee", attacker, victim, time, canceled, data);

    public override void OnMissileHit(Agent attacker, Agent victim, bool canceled, AttackCollisionData data)
        => actors?.Recorder.ObserveContact("missile", attacker, victim, time, canceled, data);

    public override void OnAgentHit(Agent victim, Agent attacker, in MissionWeapon weapon, in Blow blow, in AttackCollisionData data)
    {
        if (blow.InflictedDamage > 0 && attacker != null)
            actors?.Recorder.ObserveHit(victim, attacker, time, blow.InflictedDamage);
    }

    private void Reply(object data, string error = null)
    {
        var response = new { runId, role, id = command, startedFrame, startedTime, frame, time, data, error };
        Console.WriteLine("\nBATTLE " + JsonConvert.SerializeObject(response));
        if (!finishing && error == null) input = Task.Run(Console.ReadLine);
    }

    private void Close(Exception error)
    {
        foreach (IDisposable resource in new IDisposable[] { trace, peer, transport })
        {
            try { resource?.Dispose(); }
            catch (Exception failure) { error ??= failure; }
        }
        Entry.Finish(error);
    }
}
