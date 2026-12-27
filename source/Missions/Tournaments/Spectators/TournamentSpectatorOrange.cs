using GameInterface.Registry.Auto;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace Missions.Tournaments.Spectators;

public static class TournamentSpectatorOrange
{
    public const string ItemId = "coop_spectator_orange";
    public const short ThrowCount = 10;
    public const EquipmentIndex EquipmentSlot = EquipmentIndex.Weapon0;

    public static Equipment BuildEquipment(Equipment civilianEquipment, ItemObject orangeItem)
    {
        using var scope = new TransientEquipmentSyncScope();
        var equipment = civilianEquipment == null
            ? new Equipment(Equipment.EquipmentType.Civilian)
            : new Equipment(civilianEquipment);
        for (int i = (int)EquipmentIndex.WeaponItemBeginSlot;
             i < (int)EquipmentIndex.NumAllWeaponSlots;
             i++)
        {
            equipment[(EquipmentIndex)i] = default;
        }

        if (orangeItem != null)
            equipment[EquipmentSlot] = new EquipmentElement(orangeItem);
        return equipment;
    }

    public static bool ShouldBlockPickup(bool isSpectator, bool isOrange)
        => isSpectator || isOrange;

    public static bool ShouldBlockDrop(bool isSpectator)
        => isSpectator;

    public static bool ShouldDisappearOnCollision(bool isSpectator, bool isOrange)
        => isSpectator && isOrange;

    public static AgentFlag GetCombatFlags(AgentFlag currentFlags, bool hasUsableOrange)
    {
        AgentFlag combatFlags = currentFlags & ~AgentFlag.CanKick;
        if (!hasUsableOrange)
            combatFlags &= ~AgentFlag.CanAttack;
        return combatFlags;
    }
}
