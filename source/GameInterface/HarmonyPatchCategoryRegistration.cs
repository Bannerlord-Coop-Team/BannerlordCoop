using Common.Logging;
using HarmonyLib;
using Serilog;
using System;
using System.Reflection;

namespace GameInterface;

/// <summary>
/// Describes an assembly's Harmony patches contributed through dependency injection: a patch category of co-op's own,
/// or a mod's coop addon.
/// </summary>
public sealed class HarmonyPatchCategoryRegistration
{
    private static readonly ILogger Logger = LogManager.GetLogger<HarmonyPatchCategoryRegistration>();

    public Assembly Assembly { get; }

    /// <summary>The category applied with co-op's Harmony, or null for a coop addon.</summary>
    public string Category { get; }

    public HarmonyPatchCategoryRegistration(Assembly assembly, string category)
    {
        Assembly = assembly;
        Category = category;
    }

    /// <summary>
    /// A coop addon's uncategorized patches, applied under the addon's own Harmony id, so they need no category and a
    /// failed one undoes only that addon.
    /// </summary>
    public static HarmonyPatchCategoryRegistration ForAddon(Assembly assembly) => new HarmonyPatchCategoryRegistration(assembly, null);

    /// <summary>
    /// Applies the category with co-op's <paramref name="harmony"/>. An addon patches under its own Harmony id instead,
    /// so the checks on co-op's Harmony id don't count its patches.
    /// </summary>
    public void Apply(Harmony harmony)
    {
        if (Category != null)
        {
            harmony.PatchCategory(Assembly, Category);
            return;
        }

        var addonHarmony = new Harmony($"{GameInterfaceModule.HarmonyId}.Addon.{Assembly.GetName().Name}");
        try
        {
            addonHarmony.PatchAllUncategorized(Assembly);
        }
        catch (Exception e)
        {
            addonHarmony.UnpatchAll(addonHarmony.Id);
            Logger.Error(e, "Skipping the patches of {Assembly}, one failed to apply", Assembly.GetName().Name);
        }
    }
}
