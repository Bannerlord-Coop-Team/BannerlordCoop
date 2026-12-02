using Common.Messaging;

namespace Missions.Messages;

/// <summary>A mission member is still present after losing its direct peer route.</summary>
internal readonly struct MissionDirectRouteLost : IEvent
{
    public readonly string ControllerId;

    public MissionDirectRouteLost(string controllerId)
    {
        ControllerId = controllerId;
    }
}
