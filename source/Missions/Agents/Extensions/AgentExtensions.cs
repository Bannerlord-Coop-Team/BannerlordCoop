using GameInterface;
using System;
using TaleWorlds.MountAndBlade;

namespace Missions.Agents.Extensions;

public static class AgentExtensions
{
    public static bool IsLocallyControlled(this Agent agent)
    {
        if (!ContainerProvider.TryResolve<INetworkAgentRegistry>(out var networkAgentRegistry))
            return false;

        return networkAgentRegistry.IsLocallyControlled(agent);
    }

    /// <summary>
    /// Whether this agent is still in the battle. For an agent kept outside the registry, because once the engine deleted it,
    /// <c>IsActive</c> alone reads whatever reused its slot.
    /// </summary>
    public static bool IsLive(this Agent agent) => agent != null && !agent._isDeleted && agent.IsActive();

    /// <summary>Whether another client owns this agent: it is networked here and not controlled here.</summary>
    public static bool IsPuppet(this Agent agent)
    {
        if (!ContainerProvider.TryResolve<INetworkAgentRegistry>(out var registry)) return false;

        return registry.TryGetAgentInfo(agent, out _) && !registry.IsLocallyControlled(agent);
    }

    /// <summary>
    /// The cached visuals' visibility flag, or null before valid visuals exist. Skips the AgentVisuals getter, which hydrates the
    /// weak-reference cache; the weak reference itself is null on an agent built without its constructor, as E2E agents are.
    /// </summary>
    public static bool? CachedVisualsVisible(this Agent agent)
    {
        if (agent._visualsWeakRef == null || !agent._visualsWeakRef.TryGetTarget(out var visuals) || visuals == null) return null;
        if (visuals.Pointer == UIntPtr.Zero || !visuals.IsValid()) return null;

        return visuals.GetVisible();
    }
}
