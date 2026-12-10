using GameInterface.Services.Modules;
using HarmonyLib;
using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Xunit;

namespace GameInterface.Tests.Services.Modules;

public class ModPatchInventoryTests
{
    [Fact]
    public void Build_ListsPatchesAndAssembliesUnderTheModuleTheyLoadedFrom()
    {
        var harmony = new Harmony("coop.tests.mod_patch_inventory");
        var target = AccessTools.Method(typeof(ModPatchInventoryTests), nameof(Target));
        try
        {
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(ModPatchInventoryTests), nameof(Prefix)));
            var folder = Path.GetDirectoryName(typeof(ModPatchInventoryTests).Assembly.Location);

            var report = new ModPatchInventory().Build(new[] { new LoadedModule("TestMod", "v1.0.0", folder, Array.Empty<string>()) });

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

        var report = new ModPatchInventory().Build(Array.Empty<LoadedModule>());

        Assert.DoesNotContain(report.PatchedMethods, entry => entry.Method == target.FullDescription());
    }

    [Fact]
    public void Build_FlagsMethodPatchedByCoopAndAModuleLoadedFromTheGameBinFolder()
    {
        var harmony = new Harmony("coop.tests.mod_patch_inventory.shared");
        var target = AccessTools.Method(typeof(ModPatchInventoryTests), nameof(SharedTarget));
        // A static void method with no parameters from an assembly outside every module folder, standing in for a mod DLL
        // the game loaded from its own bin folder.
        var outsidePatch = AccessTools.Method(typeof(Thread), nameof(Thread.MemoryBarrier));
        try
        {
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(ModPatchInventoryTests), nameof(Prefix)));
            harmony.Patch(target, postfix: new HarmonyMethod(outsidePatch));
            // GameInterface and these tests share the test bin folder, so that folder plays the Coop module.
            var testBin = Path.GetDirectoryName(typeof(ModPatchInventoryTests).Assembly.Location);
            var modules = new[]
            {
                new LoadedModule("Coop", "v1.0.0", testBin, Array.Empty<string>()),
                new LoadedModule("OtherMod", "v1.0.0", Path.Combine(Path.GetTempPath(), "NoSuchModule"), new[] { outsidePatch.Module.Assembly.Location }),
            };

            var report = new ModPatchInventory().Build(modules);

            var method = Assert.Single(report.PatchedMethods, entry => entry.Method == target.FullDescription());
            Assert.Equal(new[] { "Coop", "OtherMod" }, method.Patches.Select(patch => patch.Module).OrderBy(id => id));
            Assert.True(method.SharedWithCoop);
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    [Fact]
    public void Build_LeavesAGameBinAssemblyDeclaredByTwoModulesUnattributed()
    {
        var harmony = new Harmony("coop.tests.mod_patch_inventory.ambiguous");
        var target = AccessTools.Method(typeof(ModPatchInventoryTests), nameof(AmbiguousTarget));
        var outsidePatch = AccessTools.Method(typeof(Thread), nameof(Thread.MemoryBarrier));
        try
        {
            harmony.Patch(target, postfix: new HarmonyMethod(outsidePatch));
            var outsidePath = new[] { outsidePatch.Module.Assembly.Location };
            var noFolder = Path.Combine(Path.GetTempPath(), "NoSuchModule");
            var modules = new[]
            {
                new LoadedModule("FirstMod", "v1.0.0", noFolder + "1", outsidePath),
                new LoadedModule("SecondMod", "v1.0.0", noFolder + "2", outsidePath),
            };

            var report = new ModPatchInventory().Build(modules);

            var method = Assert.Single(report.PatchedMethods, entry => entry.Method == target.FullDescription());
            Assert.Null(Assert.Single(method.Patches).Module);
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    [Fact]
    public void Build_DoesNotAttributeASameNamedDllOutsideTheDeclaredGameBinPath()
    {
        var harmony = new Harmony("coop.tests.mod_patch_inventory.same_name");
        var target = AccessTools.Method(typeof(ModPatchInventoryTests), nameof(SameNameTarget));
        var outsidePatch = AccessTools.Method(typeof(Thread), nameof(Thread.MemoryBarrier));
        try
        {
            harmony.Patch(target, postfix: new HarmonyMethod(outsidePatch));
            var noFolder = Path.Combine(Path.GetTempPath(), "NoSuchModule");
            var sameNameElsewhere = Path.Combine(noFolder, Path.GetFileName(outsidePatch.Module.Assembly.Location));
            var modules = new[] { new LoadedModule("OtherMod", "v1.0.0", noFolder, new[] { sameNameElsewhere }) };

            var report = new ModPatchInventory().Build(modules);

            var method = Assert.Single(report.PatchedMethods, entry => entry.Method == target.FullDescription());
            Assert.Null(Assert.Single(method.Patches).Module);
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    [Fact]
    public void GameBinFallbackPaths_ListsOnlyDeclaredDllsMissingFromTheModuleBin()
    {
        var moduleBin = Path.Combine(Path.GetTempPath(), "SomeMod", "bin");
        var gameBin = Path.Combine(Path.GetTempPath(), "GameBin") + Path.DirectorySeparatorChar;
        var localCopy = Path.Combine(moduleBin, "Local.dll");

        var paths = ModPatchInventory.GameBinFallbackPaths(
            moduleBin, new[] { "Local.dll", "Shared.dll", "" }, gameBin, path => path == localCopy);

        Assert.Equal(new[] { Path.Combine(gameBin, "Shared.dll") }, paths);
    }

    [Fact]
    public void GameBinFallbackPaths_SkipsABlankDeclarationWithTheDefaultEmptyManagedFolder()
    {
        var paths = ModPatchInventory.GameBinFallbackPaths(Path.GetTempPath(), new[] { " " }, "", _ => false);

        Assert.Empty(paths);
    }

    [Fact]
    public void GameBinFallbackPaths_SkipsADeclarationThatIsNotAValidPath()
    {
        var gameBin = Path.Combine(Path.GetTempPath(), "GameBin") + Path.DirectorySeparatorChar;

        var paths = ModPatchInventory.GameBinFallbackPaths(
            Path.GetTempPath(), new[] { "Bad\0.dll", "Good.dll" }, gameBin, _ => false);

        Assert.Equal(new[] { Path.Combine(gameBin, "Good.dll") }, paths);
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

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int SharedTarget() => 3;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int AmbiguousTarget() => 4;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int SameNameTarget() => 5;

    private static void Prefix()
    {
    }
}
