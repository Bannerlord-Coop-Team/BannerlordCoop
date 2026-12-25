using GameInterface;
using System;
using System.Runtime.CompilerServices;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace Missions.Agents.Extensions;

public static class AgentExtensions
{
    private static readonly ConditionalWeakTable<Agent, AgentExtendedData> agentAdditions = new ConditionalWeakTable<Agent, AgentExtendedData>();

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

    public static Vec2 GetLastInputVector(this Agent agent)
    {
        return agentAdditions.GetOrCreateValue(agent).LastInputVector;
    }

    public static void SetLastInputVector(this Agent agent, Vec2 lastInputVector) 
    { 
        agentAdditions.GetOrCreateValue(agent).LastInputVector = lastInputVector;
    }

    public static bool InputVectorChanged(this Agent agent)
    {
        Vec2 inputVector = agent.MovementInputVector;

        var x1 = MathF.Round(inputVector.X, 2);
        var y1 = MathF.Round(inputVector.Y, 2);

        var lastInputVector = agent.GetLastInputVector();

        var x2 = MathF.Round(lastInputVector.X, 2);
        var y2 = MathF.Round(lastInputVector.Y, 2);

        return x1 != x2 || y1 != y2;
    }
}

internal class AgentExtendedData
{
    public Vec2 LastInputVector { get; set; }
}
