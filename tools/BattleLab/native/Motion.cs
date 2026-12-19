using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace BattleLab;

/// <summary>A null speed uses native forward input and physics. A speed scripts a straight path.</summary>
internal sealed class Motion
{
    public Agent Actor { get; }
    private readonly float start;
    private readonly float duration;
    private readonly float? speed;
    private readonly int hz;
    private readonly Vec2 origin;
    private int sent;

    public Motion(Agent actor, float start, float duration, int hz, float? speed)
    {
        if (duration <= 0 || hz <= 0 || speed <= 0)
            throw new InvalidDataException("Drive requires positive duration, speed and cadence");
        Actor = actor;
        this.start = start;
        this.duration = duration;
        this.hz = hz;
        this.speed = speed;
        origin = new Vec2(actor.Position.X, actor.Position.Y);
    }

    public bool Active(float time) => time - start < duration;

    public bool Step(float time, Scene scene)
    {
        bool active = Active(time);
        if (speed.HasValue)
        {
            var point = new Vec2(origin.x + speed.Value * Math.Min(time - start, duration), origin.y);
            Actor.TeleportToPosition(new Vec3(point, scene.GetTerrainHeight(point) + 0.1f));
            return active;
        }

        if (Actor.GetComponent<FootInput>() is { } foot)
        {
            foot.Forward = active;
        }
        else
        {
            Actor.MovementInputVector = active ? Vec2.Forward : Vec2.Zero;
            if (active) Actor.MovementFlags |= Agent.MovementControlFlag.Forward;
            else Actor.MovementFlags &= ~Agent.MovementControlFlag.Forward;
            if (Actor.HasMount) Actor.MountAgent.MovementInputVector = Actor.MovementInputVector;
        }
        // Releasing forward does not brake a horse. Keep publishing while it moves.
        return active || (Actor.MountAgent ?? Actor).MovementVelocity.LengthSquared > 0.0001f;
    }

    public bool Publish(float time)
    {
        if (time - start < sent / (float)hz) return false;
        sent++;
        return true;
    }
}
