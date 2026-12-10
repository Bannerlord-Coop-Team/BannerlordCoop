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

            var method = Assert.Single(report.PatchedMethods, entry => entry.Method == target.FullDescription());
            var patch = Assert.Single(method.Patches);
            Assert.Equal(("Prefix", "TestMod", harmony.Id), (patch.Kind, patch.Module, patch.Owner));
            Assert.Contains(report.Modules.Single().Assemblies, name => name.StartsWith("GameInterface.Tests "));
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    [Fact]
    public void Build_SkipsMethodWhoseLastPatchWasRemoved()
    {
        var harmony = new Harmony("coop.tests.mod_patch_inventory.removed");
        var target = AccessTools.Method(typeof(ModPatchInventoryTests), nameof(RemovedTarget));
        harmony.Patch(target, prefix: new HarmonyMethod(typeof(ModPatchInventoryTests), nameof(Prefix)));
        harmony.UnpatchAll(harmony.Id);

        var report = new ModPatchInventory().Build(new LoadedModule[0]);

        Assert.DoesNotContain(report.PatchedMethods, entry => entry.Method == target.FullDescription());
    }

    [Theory]
    [InlineData(new[] { "Coop", "OtherMod" }, true)]
    [InlineData(new[] { "Coop", "Coop" }, false)]
    [InlineData(new[] { "Coop", null }, false)]
    [InlineData(new[] { "OtherMod", "ThirdMod" }, false)]
    public void IsSharedWithCoop_NeedsCoopAndAnotherNamedModule(string[] modules, bool expected)
    {
        var patches = modules.Select(module => new PatchEntry { Module = module }).ToList();

        Assert.Equal(expected, ModPatchInventory.IsSharedWithCoop("Coop", patches));
    }

    [Fact]
    public void IsSharedWithCoop_IsFalseWhenCoopModuleIsUnknown()
    {
        var patches = new[] { new PatchEntry { Module = "OtherMod" }, new PatchEntry { Module = null } };

        Assert.False(ModPatchInventory.IsSharedWithCoop(null, patches));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Target() => 1;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RemovedTarget() => 2;

    private static void Prefix()
    {
    }
}
