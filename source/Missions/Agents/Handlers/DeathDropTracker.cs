using Common;
using Missions.Agents.Messages;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.Core;

namespace Missions.Agents.Handlers;

/// <summary>Holds a casualty's applied owner drop until this side's native copy of it arrives and is removed.</summary>
public interface IDeathDropTracker : IDisposable
{
    /// <summary>
    /// Remembers a casualty drop whose victim can still drop a native copy here; any other drop is ignored.
    /// </summary>
    void Expect(NetworkWeaponDropped message);
    bool TryTake(Guid agentId, EquipmentIndex slot, out NetworkWeaponDropped ownerDrop);
}

/// <inheritdoc cref="IDeathDropTracker"/>
public sealed class DeathDropTracker : IDeathDropTracker
{
    private readonly INetworkAgentRegistry agentRegistry;
    // Filled by Expect when a casualty's owner drop applies without an observed native copy; emptied by TryTake.
    private readonly Dictionary<(Guid AgentId, EquipmentIndex Slot), NetworkWeaponDropped> expectedDrops = new();
    // Ids whose cosmetic agent ended, by deletion or a new registration. Expect rechecks the registry, because the id
    // may be in use again.
    private readonly HashSet<Guid> forgottenAgents = new();

    public DeathDropTracker(INetworkAgentRegistry agentRegistry)
    {
        this.agentRegistry = agentRegistry;
        agentRegistry.CosmeticAgentForgotten += Forget;
        agentRegistry.AgentsCleared += Clear;
    }

    public void Expect(NetworkWeaponDropped message)
    {
        if (!message.IsCasualtyDrop) return;
        // A victim that has not spawned yet still gets a native copy; a deleted one only if its id was registered again.
        if (forgottenAgents.Contains(message.AgentId) &&
            !agentRegistry.TryGetCosmeticAgent(message.AgentId, out _)) return;

        expectedDrops[(message.AgentId, message.EquipmentIndex)] = message;
    }

    public bool TryTake(Guid agentId, EquipmentIndex slot, out NetworkWeaponDropped ownerDrop)
    {
        if (!expectedDrops.TryGetValue((agentId, slot), out ownerDrop)) return false;

        expectedDrops.Remove((agentId, slot));
        return true;
    }

    // Deletion or a new registration of the id or its agent ends the wait, even when the victim never deregistered.
    private void Forget(Guid agentId) => GameThread.RunSafe(() =>
    {
        forgottenAgents.Add(agentId);
        foreach (var key in expectedDrops.Keys.Where(key => key.AgentId == agentId).ToList())
            expectedDrops.Remove(key);
    }, context: nameof(Forget));

    private void Clear() => GameThread.RunSafe(() =>
    {
        expectedDrops.Clear();
        forgottenAgents.Clear();
    }, context: nameof(Clear));

    public void Dispose()
    {
        agentRegistry.CosmeticAgentForgotten -= Forget;
        agentRegistry.AgentsCleared -= Clear;
        expectedDrops.Clear();
        forgottenAgents.Clear();
    }
}
