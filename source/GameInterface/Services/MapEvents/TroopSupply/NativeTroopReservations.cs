using System;
using System.Collections.Generic;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.MapEvents.TroopSupply;

/// <summary>[Game thread] Reads and repairs one side's native reinforcement wave. The engine changes it without the supplier's lock.</summary>
internal sealed class NativeTroopReservations
{
    private readonly MissionBattleSideSpawnContext context;

    public NativeTroopReservations(MissionBattleSideSpawnContext context)
    {
        this.context = context;
    }

    public CoopAgentOrigin FirstReserved(string partyId)
    {
        foreach (var origin in context._reservedTroops)
            if (origin is CoopAgentOrigin troop && troop.MapEventPartyId == partyId)
                return troop;
        return null;
    }

    public List<int> RemoveDroppedParties(Func<string, bool> isDroppedParty)
    {
        bool IsDropped(IAgentOriginBase origin)
            => origin is CoopAgentOrigin troop && isDroppedParty(troop.MapEventPartyId);

        var removedSeeds = new List<int>();
        foreach (var origin in context._reservedTroops)
        {
            if (!IsDropped(origin)) continue;

            removedSeeds.Add(origin.UniqueSeed);
            if (context._reinforcementTroopFormationAssignments.TryGetValue(origin, out int formation))
            {
                context._reinforcementTroopFormationAssignments.Remove(origin);
                context._reinforcementSpawnedUnitCountPerFormation[formation].troopCount--;
            }
        }
        if (context._reservedTroops.RemoveAll(IsDropped) == 0) return removedSeeds;

        // Vanilla charges the front of the batch, including horses. A different troop can now occupy each slot.
        context._reinforcementQuotaRequirement = 0;
        context.UpdateReinforcementQuotaRequirement(0);
        if (!context.HasReservedTroops)
        {
            context.ReinforcementSpawnActive = false;
            context._reinforcementBatchPriority = 0;
        }
        return removedSeeds;
    }
}
