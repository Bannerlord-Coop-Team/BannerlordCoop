using TaleWorlds.MountAndBlade;

namespace BattleLab;

/// <summary>Read the live engine and network observations without applying test policy.</summary>
internal sealed class BattleRecorder
{
    private readonly BattlePeer peer;
    private readonly IReadOnlyDictionary<int, Agent> agents;
    private readonly StreamWriter trace;
    private readonly Dictionary<int, int> spawnFrames = new();
    private readonly List<object> shots = new();
    private readonly List<object> contacts = new();
    private readonly List<object> hits = new();

    public BattleRecorder(BattlePeer peer, IReadOnlyDictionary<int, Agent> agents, StreamWriter trace)
    {
        this.peer = peer;
        this.agents = agents;
        this.trace = trace;
        trace.WriteLine("seconds,actor,x,y,health,received_sequence,accepted_x,frame,lock_state,received_age,owner," +
            "action0,type0,progress0,action1,type1,progress1,flags,weapon,intent,frames_since_spawn");
    }

    public void RecordFrame(float time, int frame)
    {
        foreach (var (id, actor) in agents)
            Record(id, actor, time, frame);
        trace.Flush();
    }

    public void Record(int id, Agent actor, float time, int frame)
    {
        spawnFrames.TryAdd(id, frame);
        float? accepted = peer.TryGetTarget(actor, out var target) ? target.x : null;
        var received = peer.Observed.MovementFor(actor);
        trace.Write(FormattableString.Invariant(
            $"{time:F3},{id},{actor.Position.X:F3},{actor.Position.Y:F3},{actor.Health},{received.Sequence},{accepted:F3},"));
        trace.Write(FormattableString.Invariant(
            $"{frame},{actor.MovementLockedState},{received.Age:F3},{received.Owner},"));
        for (int channel = 0; channel < 2; channel++)
        {
            string action = actor.GetCurrentAction(channel).GetName();
            trace.Write(FormattableString.Invariant(
                $"{action},{actor.GetCurrentActionType(channel)},{actor.GetCurrentActionProgress(channel):F3},"));
        }
        trace.WriteLine(FormattableString.Invariant(
            $"{(uint)actor.MovementFlags},{actor.WieldedWeapon.Item?.StringId},{actor.GetComponent<FootInput>()?.Intent},{frame - spawnFrames[id]}"));
    }

    private int? ActorId(Agent actor)
    {
        if (actor == null) return null;
        foreach (var (id, unit) in agents)
            if (unit == actor || unit.MountAgent == actor) return id;
        return null;
    }

    public void ObserveShot(Agent shooter, float time) => shots.Add(new { source = ActorId(shooter), time });

    public void ObserveContact(string kind, Agent attacker, Agent victim, float time, bool canceled, AttackCollisionData data)
    {
        contacts.Add(new { source = ActorId(attacker), target = ActorId(victim), time, kind,
            targetMount = victim?.IsMount, result = data.CollisionResult.ToString(), canceled });
    }

    public void ObserveHit(Agent victim, Agent attacker, float time, int damage)
    {
        int? source = ActorId(attacker);
        var received = source.HasValue ? peer.Observed.MovementFor(agents[source.Value]) : default;
        hits.Add(new { source, target = ActorId(victim), mount = attacker.IsMount, replay = peer.Observed.ReplaySource,
            targetMount = victim.IsMount, damage, health = victim.Health, time, peerMovementAge = time - peer.Observed.LastMovement,
            sourceMovementAge = received.Age, sourceSequence = received.Sequence,
            distance = attacker.Position.Distance(victim.Position) });
    }

    public object Snapshot(float time)
    {
        var observed = peer.Observed;
        return new
        {
            time, actors = agents.Keys.ToDictionary(id => id, Inspect), hits, shots, contacts,
            samples = observed.MovementSamples, sequence = observed.LastSampleSequence,
            age = time - observed.LastMovement, routed = observed.RoutedDamage, received = observed.ReceivedDamage
        };
    }

    public object Inspect(int id)
    {
        var actor = agents[id];
        var received = peer.Observed.MovementFor(actor);
        return new
        {
            x = actor.Position.X, y = actor.Position.Y, health = actor.Health, mounted = actor.HasMount,
            weapon = actor.WieldedWeapon.Item?.StringId, intent = actor.GetComponent<FootInput>()?.Intent,
            type0 = actor.GetCurrentActionType(0).ToString(), type1 = actor.GetCurrentActionType(1).ToString(),
            progress0 = actor.GetCurrentActionProgress(0), progress1 = actor.GetCurrentActionProgress(1),
            action0 = actor.GetCurrentAction(0).GetName(), action1 = actor.GetCurrentAction(1).GetName(),
            owner = received.Owner, samples = received.Count, sequence = received.Sequence, movementAge = received.Age,
            targetX = peer.TryGetTarget(actor, out var target) ? (float?)target.x : null
        };
    }
}
