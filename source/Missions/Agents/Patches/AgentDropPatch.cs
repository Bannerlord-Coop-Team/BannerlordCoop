using Common.Messaging;
using Common.Util;
using GameInterface;
using GameInterface.Services.MapEvents;
using HarmonyLib;
using Missions.Agents.Messages;
using TaleWorlds.Core;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;

namespace Missions.Agents.Patches
{
    /// <summary>
    /// Patch on DropItem for WeaponDropHandler
    /// </summary>
    [HarmonyPatch(typeof(Agent), "DropItem")]
    [HarmonyPatchCategory(MissionModule.WeaponDropPatchCategory)]
    public class AgentDropPatch
    {
        /// <summary>
        /// The weapon captured before the slot empties, including a deregistered battle casualty's drop, and whether the
        /// drop is a casualty's.
        /// </summary>
        internal readonly struct DropState
        {
            public bool IsCaptured { get; }
            public MissionWeapon Weapon { get; }
            public bool IsCasualty { get; }

            public DropState(MissionWeapon weapon, bool isCasualty)
            {
                IsCaptured = true;
                Weapon = weapon;
                IsCasualty = isCasualty;
            }
        }

        // DropItem spawns its world item through the native drop callback, which hands the item back here.
        static void Prefix(
            EquipmentIndex itemIndex,
            Agent __instance,
            out DropState __state)
        {
            __state = Capture(__instance, itemIndex);
            if (__state.IsCaptured) WeaponDropItemTracker.Begin();
        }

        // Announces the drop with the world item the native callback reported.
        static void Postfix(
            EquipmentIndex itemIndex,
            Agent __instance,
            DropState __state)
        {
            if (!__state.IsCaptured) return;

            Publish(__instance, itemIndex, __state.Weapon, WeaponDropItemTracker.End(), __state.IsCasualty);
        }

        // Stops waiting for the world item even when DropItem throws.
        static void Finalizer(DropState __state)
        {
            if (__state.IsCaptured) WeaponDropItemTracker.End();
        }

        // Captures registered agents outside AllowedThread, a deregistered battle casualty, and a puppet in its replayed death.
        internal static DropState Capture(Agent agent, EquipmentIndex itemIndex)
        {
            if (agent == null || !ContainerProvider.TryResolve<INetworkAgentRegistry>(out var registry)) return default;

            if (!registry.TryGetCosmeticAgentInfo(agent, out _, out bool locallyControlled, out bool registered))
                return default;

            // A puppet drops its banner inside its replayed death, while still registered here.
            bool puppetDeath = BattleSpawnGate.IsReplicatedDeath(agent) && !locallyControlled;
            if (!registered)
            {
                // Native death drops arrive after deregistration, while the casualty still has a cosmetic identity.
                bool battleCasualty = BattleSpawnGate.IsCoopBattleActive && !agent.IsActive();
                if (!battleCasualty) return default;
            }
            // The observer must pair a puppet's death drop even under AllowedThread.
            else if (AllowedThread.IsThisThreadAllowed() && !puppetDeath) return default;

            MissionWeapon weapon = default;
            if (itemIndex >= EquipmentIndex.WeaponItemBeginSlot &&
                itemIndex < EquipmentIndex.NumAllWeaponSlots)
            {
                weapon = agent.Equipment[itemIndex];
            }

            // A deregistered casualty's drops and a puppet's death drops are paired on the observer with the owner's drop.
            return new DropState(weapon, isCasualty: !registered || puppetDeath);
        }

        // Announces a captured drop together with the world item it spawned, if any.
        internal static void Publish(
            Agent agent,
            EquipmentIndex itemIndex,
            MissionWeapon weapon,
            SpawnedItemEntity droppedItem,
            bool isCasualty)
        {
            WeaponDropped message = new WeaponDropped(
                agent,
                itemIndex,
                weapon,
                droppedItem,
                isCasualty);
            MessageBroker.Instance.Publish(agent, message);
        }
    }

    /// <summary>
    /// Native death drops reach the engine's drop callback directly instead of going through
    /// <see cref="Agent.DropItem"/>, so their world items would otherwise never receive the owner's canonical
    /// identity. Patched on the Aux body the one-line callback forwards to, which the JIT cannot inline away.
    /// </summary>
    [HarmonyPatch(typeof(Mission), nameof(Mission.SpawnWeaponAsDropFromAgentAux))]
    [HarmonyPatchCategory(MissionModule.WeaponDropPatchCategory)]
    public class NativeAgentDropPatch
    {
        /// <summary>What the native drop callback needs to hand its spawned world item to the right owner.</summary>
        internal readonly struct NativeDropState
        {
            public bool RecordsForCaller { get; }
            public AgentDropPatch.DropState Drop { get; }
            public WeakGameEntity WeaponEntity { get; }

            public NativeDropState(
                bool recordsForCaller,
                AgentDropPatch.DropState drop,
                WeakGameEntity weaponEntity)
            {
                RecordsForCaller = recordsForCaller;
                Drop = drop;
                WeaponEntity = weaponEntity;
            }
        }

        // Captures the weapon entity before the callback turns it into a world item.
        static void Prefix(
            Agent agent,
            EquipmentIndex equipmentIndex,
            out NativeDropState __state)
        {
            __state = Capture(agent, equipmentIndex);
        }

        // Reads the world item off the captured entity instead of scanning mission objects.
        static void Postfix(
            Agent agent,
            EquipmentIndex equipmentIndex,
            NativeDropState __state)
        {
            Publish(agent, equipmentIndex, __state);
        }

        // Captures the slot's weapon entity, which the callback turns into the world item, only when someone needs it.
        internal static NativeDropState Capture(Agent agent, EquipmentIndex equipmentIndex)
        {
            bool recordsForCaller = WeaponDropItemTracker.IsCapturing;
            AgentDropPatch.DropState drop = recordsForCaller
                ? default
                : AgentDropPatch.Capture(agent, equipmentIndex);
            if (agent == null || (!recordsForCaller && !drop.IsCaptured)) return default;

            return new NativeDropState(
                recordsForCaller,
                drop,
                agent.GetWeaponEntityFromEquipmentSlot(equipmentIndex));
        }

        // Hands the spawned world item to the caller waiting on it, or announces the death drop itself.
        internal static void Publish(Agent agent, EquipmentIndex equipmentIndex, NativeDropState state)
        {
            if (!state.RecordsForCaller && !state.Drop.IsCaptured) return;

            SpawnedItemEntity droppedItem = WeaponDropItemTracker.FindDroppedItem(state.WeaponEntity);
            if (state.RecordsForCaller)
            {
                WeaponDropItemTracker.Record(droppedItem);
                return;
            }

            AgentDropPatch.Publish(agent, equipmentIndex, state.Drop.Weapon, droppedItem, state.Drop.IsCasualty);
        }
    }
}
