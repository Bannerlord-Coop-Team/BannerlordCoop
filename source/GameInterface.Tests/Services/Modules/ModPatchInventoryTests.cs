using GameInterface.Services.Modules;
using HarmonyLib;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Xunit;

namespace GameInterface.Tests.Services.Modules;

public class ModPatchInventoryTests
{
    [Fact]
    public void Build_ListsPatchesAndAssembliesUnderTheModuleTheyLoadedFrom()
    {
        var harmony = new Harmony("coop.tests.mod_patch_inventory");
        var target = AccessTools.Method(typeof(ModPatchInventoryTests), nameof(Target));
        harmony.Patch(target, prefix: new HarmonyMethod(typeof(ModPatchInventoryTests), nameof(Prefix)));
        try
        {
            var folder = Path.GetDirectoryName(typeof(ModPatchInventoryTests).Assembly.Location);

            var report = new ModPatchInventory().Build(new[] { new LoadedModule("TestMod", "v1.0.0", folder) });

            var patch = Assert.Single(Assert.Single(report.PatchedMethods, method => method.Method == target.FullDescription()).Patches);
            Assert.Equal(("Prefix", "TestMod", harmony.Id), (patch.Kind, patch.Module, patch.Owner));
            Assert.Contains(report.Modules.Single().Assemblies, name => name.StartsWith("GameInterface.Tests "));
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Target() => 1;

    private static void Prefix()
    {
    }
}
