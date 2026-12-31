using System;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace Missions.Agents;

/// <summary>Compares weapon identity independently of slot occupancy and network data.</summary>
public interface IMissionWeaponMatcher
{
    bool MatchesIdentity(MissionWeapon current, MissionWeapon canonical, bool allowEquivalentModifier = false);
}

/// <inheritdoc cref="IMissionWeaponMatcher"/>
public sealed class MissionWeaponMatcher : IMissionWeaponMatcher
{
    public bool MatchesIdentity(MissionWeapon current, MissionWeapon canonical, bool allowEquivalentModifier = false)
    {
        // Only a tableau item shows its banner, and replayed missiles arrive without one.
        return current.Item == canonical.Item &&
            ItemModifiersMatch(current.ItemModifier, canonical.ItemModifier, allowEquivalentModifier) &&
            (current.Item?.IsUsingTableau != true || current.Banner?.Serialize() == canonical.Banner?.Serialize());
    }

    private bool ItemModifiersMatch(ItemModifier current, ItemModifier canonical, bool allowEquivalentModifier)
    {
        if (current == canonical) return true;
        // A world pickup can carry a serialized copy of the modifier instead of its registry id.
        if (!allowEquivalentModifier || current == null || canonical == null) return false;

        return current.Armor == canonical.Armor &&
            current.ChargeDamage == canonical.ChargeDamage &&
            current.Damage == canonical.Damage &&
            current.HitPoints == canonical.HitPoints &&
            current.ItemQuality == canonical.ItemQuality &&
            current.LootDropScore == canonical.LootDropScore &&
            current.Maneuver == canonical.Maneuver &&
            current.MissileSpeed == canonical.MissileSpeed &&
            current.MountHitPoints == canonical.MountHitPoints &&
            current.MountSpeed == canonical.MountSpeed &&
            string.Equals(current.Name?.ToString(), canonical.Name?.ToString(), StringComparison.Ordinal) &&
            current.PriceMultiplier == canonical.PriceMultiplier &&
            current.ProductionDropScore == canonical.ProductionDropScore &&
            current.Speed == canonical.Speed &&
            current.StackCount == canonical.StackCount;
    }
}
