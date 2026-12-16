using Common.Logging;
using HarmonyLib;
using Serilog;
using System;
using System.Collections.Generic;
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
    private readonly IDictionary<Assembly, IReadOnlyList<string>> patchFailures;

    /// <param name="patchFailures">
    /// Why each addon's patches failed, empty for an addon whose patches applied. Shared by every session, because patches
    /// stay for the whole process.
    /// </param>
    public AddonPatchRegistration(
        Assembly assembly, ILoadedCoopAddons loadedAddons, IDictionary<Assembly, IReadOnlyList<string>> patchFailures)
    {
        this.assembly = assembly;
        this.loadedAddons = loadedAddons;
        this.patchFailures = patchFailures;
    }

    /// <summary>
    /// Applies the patches unless an earlier session already tried. When one fails, all of the addon's patches are removed
    /// and <c>coop.addons.list</c> shows why, in later sessions too.
    /// </summary>
    public void Apply()
    {
        if (!patchFailures.TryGetValue(assembly, out var failures))
        {
            failures = Patch();
            patchFailures.Add(assembly, failures);
        }

        foreach (string failure in failures)
        {
            loadedAddons.AddSkipped(assembly, failure);
        }
    }

    private IReadOnlyList<string> Patch()
    {
        var failures = new List<string>();
        var harmony = new Harmony($"{GameInterfaceModule.HarmonyId}.Addon.{assembly.GetName().Name}");
        try
        {
            harmony.PatchAllUncategorized(assembly);
        }
        catch (Exception e)
        {
            Logger.Error(e, "Skipping the patches of {Assembly}, one failed to apply", assembly.GetName().Name);
            failures.Add($"one of its patches failed to apply: {e.GetBaseException().Message}");
            Remove(harmony, failures);
        }

        return failures;
    }

    // Unpatching rebuilds each method with every other mod's patches on it, which can throw too.
    private void Remove(Harmony harmony, List<string> failures)
    {
        try
        {
            harmony.UnpatchAll(harmony.Id);
        }
        catch (Exception e)
        {
            Logger.Error(e, "Could not remove every patch of {Assembly}", assembly.GetName().Name);
            failures.Add("some of its other patches could not be removed and still run until the game restarts");
        }
    }
}
