using Common.Logging;
using GameInterface.Services.ObjectManager;
using Serilog;
using TaleWorlds.Core;

namespace GameInterface.Services.ItemObjects;

/// <summary>Resolves an item's object-manager id and usage index to that usage's weapon data.</summary>
public interface IWeaponUsageResolver
{
    bool TryResolveWeaponUsage(string itemId, int usageIndex, out WeaponComponentData weapon);
}

/// <inheritdoc cref="IWeaponUsageResolver"/>
public class WeaponUsageResolver : IWeaponUsageResolver
{
    private static readonly ILogger Logger = LogManager.GetLogger<WeaponUsageResolver>();

    private readonly IObjectManager objectManager;

    public WeaponUsageResolver(IObjectManager objectManager)
    {
        this.objectManager = objectManager;
    }

    public bool TryResolveWeaponUsage(string itemId, int usageIndex, out WeaponComponentData weapon)
    {
        weapon = null;
        if (!objectManager.TryGetObjectWithLogging(itemId, out ItemObject item))
            return false;

        if (usageIndex < 0 || usageIndex >= item.Weapons.Count)
        {
            Logger.Warning("Item {ItemId} has no weapon usage {UsageIndex}", itemId, usageIndex);
            return false;
        }

        weapon = item.Weapons[usageIndex];
        return weapon != null;
    }
}
