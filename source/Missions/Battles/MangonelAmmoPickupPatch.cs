using Common.Messaging;
using Coop.Api.Messaging;
using GameInterface.Services.MapEvents;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

public readonly struct MangonelAmmoPickup : IEvent
{
    public Agent Agent { get; }
    public RangedSiegeWeapon Machine { get; }
    public StandingPoint Point { get; }

    public MangonelAmmoPickup(Agent agent, RangedSiegeWeapon machine, StandingPoint point)
    {
        Agent = agent;
        Machine = machine;
        Point = point;
    }
}

[HarmonyPatch]
[HarmonyPatchCategory(MissionModule.WeaponPickupPatchCategory)]
public class MangonelAmmoPickupPatch
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.DeclaredMethod(typeof(Mangonel), "OnTick");
        yield return AccessTools.DeclaredMethod(typeof(Trebuchet), "OnTick");
    }

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions,
        MethodBase __originalMethod, ILGenerator generator)
    {
        var equip = AccessTools.Method(typeof(Agent), nameof(Agent.EquipWeaponToExtraSlotAndWield));
        var consume = AccessTools.Method(typeof(RangedSiegeWeapon), "ConsumeAmmo");
        var pickupReplacement = AccessTools.Method(typeof(MangonelAmmoPickupPatch), nameof(PickUp));
        var consumeReplacement = AccessTools.Method(typeof(MangonelAmmoPickupPatch), nameof(Consume));
        var remove = AccessTools.Method(typeof(Agent), nameof(Agent.RemoveEquippedWeapon));
        var removeReplacement = AccessTools.Method(typeof(MangonelAmmoPickupPatch), nameof(RemoveBoulder));
        var pendingPickup = generator.DeclareLocal(typeof(MangonelAmmoPickup));
        bool trebuchet = __originalMethod.DeclaringType == typeof(Trebuchet);
        int removals = 0;
        int pickups = 0;
        int consumes = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(equip))
            {
                yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(instruction);
                instruction.opcode = OpCodes.Call;
                instruction.operand = pickupReplacement;
                pickups++;
                yield return instruction;
                yield return new CodeInstruction(OpCodes.Stloc, pendingPickup);
                continue;
            }
            else if (trebuchet && instruction.Calls(remove))
            {
                yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(instruction);
                instruction.opcode = OpCodes.Call;
                instruction.operand = removeReplacement;
                removals++;
            }
            else if (instruction.Calls(consume))
            {
                yield return new CodeInstruction(OpCodes.Ldloc, pendingPickup).MoveLabelsFrom(instruction);
                instruction.opcode = OpCodes.Call;
                instruction.operand = consumeReplacement;
                consumes++;
            }
            else if (instruction.Calls(pickupReplacement)) pickups++;
            else if (instruction.Calls(consumeReplacement)) consumes++;
            else if (instruction.Calls(removeReplacement)) removals++;
            yield return instruction;
        }
        if (pickups != 1 || consumes != 1 || (trebuchet && removals != 2))
            throw new InvalidOperationException($"Failed to bind {__originalMethod} supply: {pickups} pickups, {consumes} consumes, {removals} removals.");
    }

    private static bool UsesSharedSupply(RangedSiegeWeapon machine) =>
        BattleSpawnConfig.Enabled && BattleSpawnGate.IsCoopBattleActive && machine.StartingAmmoCount > 0;

    private static MangonelAmmoPickup PickUp(Agent agent, ref MissionWeapon weapon, RangedSiegeWeapon machine)
    {
        if (UsesSharedSupply(machine))
            return new MangonelAmmoPickup(agent, machine, agent.CurrentlyUsedGameObject as StandingPoint);
        agent.EquipWeaponToExtraSlotAndWield(ref weapon);
        return default;
    }

    private static void RemoveBoulder(Agent agent, EquipmentIndex slot, Trebuchet machine)
    {
        agent.RemoveEquippedWeapon(slot);
        // Both a completed load and a cancelled one can free the loader's extra slot.
        if (slot == EquipmentIndex.ExtraWeaponSlot && UsesSharedSupply(machine))
            MessageBroker.Instance.Publish(machine, new MangonelAmmoConsumed(machine, agent));
    }

    private static void Consume(RangedSiegeWeapon machine, MangonelAmmoPickup pickup)
    {
        // Vanilla has called StopUsingGameObject with StopUsingGameObjectFlags.None.
        // Emptying the pile before that stop would reattach the loader to its formation.
        bool usesSharedSupply = pickup.Agent != null;
        if (usesSharedSupply) MessageBroker.Instance.Publish(machine, pickup);
        else machine.ConsumeAmmo();
    }
}
