using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

/// <summary>
/// How long ago the registry made an agent's record, in mission seconds; for diagnostic log lines only.
/// Puppets register right after their spawn, so this is their spawn age. Mission time is constant within
/// a frame, so 0 means the record was made in the same frame.
/// </summary>
internal static class PuppetSpawnAge
{
    /// <summary>Seconds since <paramref name="agent"/> was registered, or -1 when it has no record.</summary>
    internal static float Seconds(INetworkAgentRegistry registry, Agent agent)
    {
        if (agent == null || registry == null || !registry.TryGetAgentInfo(agent, out var info)) return -1f;
        return Seconds(info, agent.Mission);
    }

    /// <summary>Seconds since <paramref name="info"/> was made, or -1 with no record, mission or record time.</summary>
    internal static float Seconds(CoopAgentInfo info, Mission mission)
    {
        if (info == null || mission == null || info.RegisteredMissionTime < 0f) return -1f;
        return mission.CurrentTime - info.RegisteredMissionTime;
    }
}
