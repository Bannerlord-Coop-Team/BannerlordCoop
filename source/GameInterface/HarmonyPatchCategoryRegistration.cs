using Common.Logging;
using HarmonyLib;
using Serilog;
using System;
using System.Reflection;

namespace GameInterface;

/// <summary>Patches applied when co-op patches the game, contributed through dependency injection.</summary>
public interface IHarmonyPatchRegistration
{
    void Apply(Harmony harmony);
}

/// <summary>
/// Describes an assembly-scoped Harmony patch category contributed through dependency injection.
/// </summary>
public sealed class HarmonyPatchCategoryRegistration : IHarmonyPatchRegistration
{
    private static readonly ILogger Logger = LogManager.GetLogger<HarmonyPatchCategoryRegistration>();

    public Assembly Assembly { get; }
    public string Category { get; }

    // A mod's coop addon is undone and skipped when a patch fails, so it can't stop co-op's own patches applying.
    private readonly bool skipOnFailure;

    public HarmonyPatchCategoryRegistration(Assembly assembly, string category, bool skipOnFailure = false)
    {
        Assembly = assembly;
        Category = category;
        this.skipOnFailure = skipOnFailure;
    }

    public void Apply(Harmony harmony)
    {
        if (!skipOnFailure)
        {
            harmony.PatchCategory(Assembly, Category);
            return;
        }

        try
        {
            harmony.PatchCategory(Assembly, Category);
        }
        catch (Exception e)
        {
            harmony.UnpatchCategory(Assembly, Category);
            Logger.Error(e, "Skipping the patches of {Assembly}, one failed to apply", Assembly.GetName().Name);
        }
    }
}
