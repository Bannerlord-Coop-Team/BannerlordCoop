using Coop.Api.Messaging;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace Missions.Agents.Messages
{
    /// <summary>
    /// Internal event for agent weapon drops
    /// </summary>
    public readonly struct WeaponDropped : IEvent
    {
        public Agent Agent { get; }
        public EquipmentIndex EquipmentIndex { get; }
        public MissionWeapon DroppedWeapon { get; }
        public SpawnedItemEntity DroppedItem { get; }
        /// <summary>A casualty's drop, so the observer pairs its native copy with the owner's drop.</summary>
        public bool IsCasualty { get; }

        public WeaponDropped(
            Agent agent,
            EquipmentIndex equipmentIndex,
            MissionWeapon droppedWeapon,
            SpawnedItemEntity droppedItem,
            bool isCasualty = false)
        {
            Agent = agent;
            EquipmentIndex = equipmentIndex;
            DroppedWeapon = droppedWeapon;
            DroppedItem = droppedItem;
            IsCasualty = isCasualty;
        }
    }
}
