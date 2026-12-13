using System;

namespace Missions.Agents.Handlers;

/// <summary>
/// Per-recipient minimum send interval for an agent, by its distance from that recipient's focus agent.
/// Each recipient is measured from its own focus, so players in different places each keep full rate near them.
/// </summary>
public static class MovementDistanceBands
{
    public const byte Near = 0;
    public const byte Mid = 1;
    public const byte Far = 2;

    public const float NearDistance = 30f;
    public const float FarDistance = 75f;
    public const float Hysteresis = 5f;
    // Both agents may close at full speed for this long before the next send is due.
    public const float ApproachLookaheadSeconds = 1f;

    public const float MidIntervalSeconds = 1f / 20f;
    public const float FarIntervalSeconds = 1f / 10f;
    // Mounted puppets ease toward their last target, so they stop at 20 Hz to keep that ease smooth.
    public const float MountFarIntervalSeconds = 1f / 20f;

    private static volatile bool enabled = true;

    public static bool Enabled
    {
        get => enabled;
        set => enabled = value;
    }

    /// <summary>
    /// Bands an agent for one recipient. A missing distance (no known focus: dead, spectating, not yet advertised)
    /// is Near, so a recipient we can't place never gets reduced rates.
    /// </summary>
    public static byte Classify(float? distance, float closingSpeed, byte previous)
    {
        if (!distance.HasValue) return Near;

        float effective = distance.Value - (Math.Max(0f, closingSpeed) * ApproachLookaheadSeconds);
        // Moving closer happens at the band edge; moving away needs Hysteresis past it, so edges don't flap.
        float nearEdge = previous == Near ? NearDistance + Hysteresis : NearDistance;
        if (effective < nearEdge) return Near;

        float farEdge = previous == Far ? FarDistance - Hysteresis : FarDistance;
        return effective < farEdge ? Mid : Far;
    }

    public static float GetMinimumInterval(byte band, bool isMount)
    {
        switch (band)
        {
            case Mid:
                return MidIntervalSeconds;
            case Far:
                return isMount ? MountFarIntervalSeconds : FarIntervalSeconds;
            default:
                return 0f;
        }
    }
}
