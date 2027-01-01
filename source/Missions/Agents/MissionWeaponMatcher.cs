using TaleWorlds.MountAndBlade;

namespace Missions.Agents;

/// <summary>Compares weapon identity independently of slot occupancy and network data.</summary>
public interface IMissionWeaponMatcher
{
    bool MatchesIdentity(MissionWeapon current, MissionWeapon canonical);
}

/// <inheritdoc cref="IMissionWeaponMatcher"/>
public sealed class MissionWeaponMatcher : IMissionWeaponMatcher
{
    public bool MatchesIdentity(MissionWeapon current, MissionWeapon canonical)
    {
        if (current.Item != canonical.Item) return false;
        if (current.ItemModifier != canonical.ItemModifier) return false;

        // Only a tableau item shows its banner, and replayed missiles arrive without one.
        if (current.Item == null || !current.Item.IsUsingTableau) return true;
        return current.Banner?.Serialize() == canonical.Banner?.Serialize();
    }
}
