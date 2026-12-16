using Common.Logging;
using HarmonyLib;
using Serilog;
using System;
using System.Reflection;

namespace GameInterface.Services.Addons;

/// <summary>
/// A coop addon's uncategorized Harmony patches, applied under the addon's own Harmony id, so they need no category, the
/// checks on co-op's Harmony id don't count them, and a failed one undoes only that addon's.
/// </summary>
public sealed class AddonPatchRegistration
{
    private static readonly ILogger Logger = LogManager.GetLogger<AddonPatchRegistration>();

    private readonly Assembly assembly;
    private readonly ILoadedCoopAddons loadedAddons;

    public AddonPatchRegistration(Assembly assembly, ILoadedCoopAddons loadedAddons)
    {
        this.assembly = assembly;
        this.loadedAddons = loadedAddons;
    }

    /// <summary>
    /// Applies the patches unless an earlier session already did. When one fails, all of the addon's patches are removed
    /// and <c>coop.addons.list</c> shows why.
    /// </summary>
    public void Apply()
    {
        var harmony = new Harmony($"{GameInterfaceModule.HarmonyId}.Addon.{assembly.GetName().Name}");
        if (Harmony.HasAnyPatches(harmony.Id)) return;

        try
        {
            harmony.PatchAllUncategorized(assembly);
        }
        catch (Exception e)
        {
            Logger.Error(e, "Skipping the patches of {Assembly}, one failed to apply", assembly.GetName().Name);
            loadedAddons.AddSkipped(assembly, $"one of its patches failed to apply: {e.GetBaseException().Message}");
            Remove(harmony);
        }
    }

    // Unpatching rebuilds each method with every other mod's patches on it, which can throw too.
    private void Remove(Harmony harmony)
    {
        try
        {
            harmony.UnpatchAll(harmony.Id);
        }
        catch (Exception e)
        {
            Logger.Error(e, "Could not remove every patch of {Assembly}", assembly.GetName().Name);
            loadedAddons.AddSkipped(assembly, "some of its other patches could not be removed and still run until the game restarts");
        }
    }
}
