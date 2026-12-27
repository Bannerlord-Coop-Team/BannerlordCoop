using System;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.MapEvents.TroopSupply;

/// <summary>Reads and repairs one side's native reinforcement wave under the troop supplier's lock.</summary>
internal sealed class NativeTroopReservations
{
    private readonly MissionBattleSideSpawnContext context;

    private NativeTroopReservations(MissionBattleSideSpawnContext context)
    {
        this.context = context;
    }

    public static NativeTroopReservations For(MissionBattleSideSpawnContext context)
        => context == null ? null : new NativeTroopReservations(context);

    public CoopAgentOrigin FirstReserved(string partyId)
    {
        foreach (var origin in context._reservedTroops)
            if (origin is CoopAgentOrigin troop && troop.MapEventPartyId == partyId)
                return troop;
        return null;
    }

    public void RemoveDroppedParties(Func<string, bool> isDroppedParty, Action<int> removeNativeSeed)
    {
        bool IsDropped(IAgentOriginBase origin)
            => origin is CoopAgentOrigin troop && isDroppedParty(troop.MapEventPartyId);

        foreach (var origin in context._reservedTroops)
        {
            if (!IsDropped(origin)) continue;

            removeNativeSeed(origin.UniqueSeed);
            if (context._reinforcementTroopFormationAssignments.TryGetValue(origin, out int formation))
            {
                context._reinforcementTroopFormationAssignments.Remove(origin);
                context._reinforcementSpawnedUnitCountPerFormation[formation].troopCount--;
            }
        }
        if (context._reservedTroops.RemoveAll(IsDropped) == 0) return;

        // Vanilla charges the front of the batch, including horses. A different troop can now occupy each slot.
        context._reinforcementQuotaRequirement = 0;
        context.UpdateReinforcementQuotaRequirement(0);
        if (!context.HasReservedTroops)
        {
            context.ReinforcementSpawnActive = false;
            context._reinforcementBatchPriority = 0;
        }
    }
}
