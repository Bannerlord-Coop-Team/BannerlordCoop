namespace Missions.Agents.Handlers;

public enum MovementDistanceBand : byte
{
    Near,
    Mid,
    Far,
}

/// <summary>
/// Per-recipient minimum send interval for an agent, by its distance from that recipient's focus agent.
/// Each recipient is measured from its own focus, so players in different places each keep full rate near them.
/// </summary>
public interface IMovementDistanceBands
{
    /// <summary>
    /// Bands an agent for one recipient. A missing distance (no known focus: dead, spectating, not yet advertised)
    /// is Near, so a recipient that can't be placed never gets reduced rates.
    /// </summary>
    MovementDistanceBand Classify(float? distance, float agentSpeed, float focusSpeed, MovementDistanceBand previous);

    /// <summary>
    /// Whether a changed pose in this band must wait, given the time since its last send. <paramref name="carriesHorse"/>
    /// is a loose horse's movement or a rider's, which carries its horse.
    /// </summary>
    bool IsHeld(MovementDistanceBand band, bool carriesHorse, float secondsSinceLastSend);
}

/// <inheritdoc cref="IMovementDistanceBands"/>
public sealed class MovementDistanceBands : IMovementDistanceBands
{
    public const float NearDistance = 30f;
    // Where the priority scheduler stops ranking by distance too.
    public const float FarDistance = MovementPriorityScheduler.InterestRadius;
    public const float Hysteresis = 5f;
    // Both agents may close at full speed for this long before the next send is due.
    public const float ApproachLookaheadSeconds = 1f;

    public const float MidIntervalSeconds = 1f / 20f;
    public const float FarIntervalSeconds = 1f / 10f;
    // A ridden horse eases toward its last target, so it surges and stalls at 10 Hz; all horses stay at 20 Hz.
    public const float MountFarIntervalSeconds = 1f / 20f;
    // Lets bulk-tick jitter through, so a 20 Hz band doesn't slip onto every third 40 Hz tick.
    public const float IntervalSlack = 0.9f;

    public MovementDistanceBand Classify(float? distance, float agentSpeed, float focusSpeed, MovementDistanceBand previous)
    {
        if (!distance.HasValue) return MovementDistanceBand.Near;

        // Worst case: both head straight at each other.
        float closingSpeed = agentSpeed + focusSpeed;
        float effective = distance.Value - (closingSpeed * ApproachLookaheadSeconds);
        // Leaving the previous band needs Hysteresis past its edge, so edges don't flap.
        float nearEdge = previous == MovementDistanceBand.Near ? NearDistance + Hysteresis : NearDistance;
        if (effective < nearEdge) return MovementDistanceBand.Near;

        float farEdge = previous == MovementDistanceBand.Far ? FarDistance - Hysteresis : FarDistance;
        return effective < farEdge ? MovementDistanceBand.Mid : MovementDistanceBand.Far;
    }

    public bool IsHeld(MovementDistanceBand band, bool carriesHorse, float secondsSinceLastSend)
    {
        return secondsSinceLastSend < GetMinimumInterval(band, carriesHorse) * IntervalSlack;
    }

    private static float GetMinimumInterval(MovementDistanceBand band, bool carriesHorse)
    {
        switch (band)
        {
            case MovementDistanceBand.Mid:
                return MidIntervalSeconds;
            case MovementDistanceBand.Far:
                return carriesHorse ? MountFarIntervalSeconds : FarIntervalSeconds;
            default:
                return 0f;
        }
    }
}
