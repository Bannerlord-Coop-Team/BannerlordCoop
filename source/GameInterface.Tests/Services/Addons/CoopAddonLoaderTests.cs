using Coop.Api;
using GameInterface.Services.Addons;
using GameInterface.Services.Modules;
using GameInterface.Tests.Services.Modules;
using Moq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace GameInterface.Tests.Services.Addons;

/// <summary>
/// Covers finding and creating the coop addons that active modules ship, using real addon assemblies written to disk.
/// </summary>
public class CoopAddonLoaderTests : IDisposable
{
    private const string PlatformFolder = "Win64_Shipping_Client";

    private readonly string modulesDirectory = Path.Combine(Path.GetTempPath(), $"addon-loader-{Guid.NewGuid():N}");

    public CoopAddonLoaderTests()
    {
        Directory.CreateDirectory(modulesDirectory);
    }

    // A loaded assembly can keep its file locked, which doesn't matter for the next test.
    public void Dispose()
    {
        try { Directory.Delete(modulesDirectory, recursive: true); }
        catch (UnauthorizedAccessException) { }
        catch (IOException) { }
    }

    [Theory]
    [InlineData("")]
    [InlineData("Addons/Nested")]
    public void LoadAddons_AddonInModuleBinOrItsSubfolder_IsCreated(string subfolder)
    {
        string module = CreateModule("SomeMod");
        Directory.CreateDirectory(Path.Combine(BinFolder(module), subfolder));
        string typeName = WriteAddon(module, Path.Combine(subfolder, "SomeMod.CoopAddon.dll"), CoopAddon.CurrentApiVersion);

        var addon = Assert.Single(CreateLoader(module).LoadAddons().Addons);

        Assert.Equal(typeName, addon.GetType().FullName);
    }

    // Built against a newer co-op it may use API this co-op doesn't have, and below the minimum a change broke it.
    [Theory]
    [InlineData(CoopAddon.CurrentApiVersion + 1)]
    [InlineData(CoopAddon.MinimumApiVersion - 1)]
    public void LoadAddons_UnsupportedApiVersion_IsSkipped(int apiVersion)
    {
        string module = CreateModule("SomeMod");
        WriteAddon(module, "SomeMod.CoopAddon.dll", apiVersion);

        var (addons, skipped) = CreateLoader(module).LoadAddons();

        Assert.Empty(addons);
        var skip = Assert.Single(skipped);
        Assert.Equal("SomeMod.CoopAddon.dll", skip.File);
        Assert.Contains($"built for addon API {apiVersion}", skip.Reason);
    }

    // Every session loads the addons again, and a second object would lose what the first one set up.
    [Fact]
    public void HostLoadAddons_CalledAgain_ReturnsTheSameAddons()
    {
        string module = CreateModule("SomeMod");
        WriteAddon(module, "SomeMod.CoopAddon.dll", CoopAddon.CurrentApiVersion);
        var host = new CoopAddonHost(CreateLoader(module));

        var addon = Assert.Single(host.LoadAddons().Addons);

        Assert.Same(addon, Assert.Single(host.LoadAddons().Addons));
    }

    // Two mods shipping the same addon file would otherwise register its handlers twice.
    [Fact]
    public void LoadAddons_SameAddonInTwoModules_LoadsOnce()
    {
        string first = CreateModule("FirstMod");
        string second = CreateModule("SecondMod");
        WriteAddon(first, "Shared.CoopAddon.dll", CoopAddon.CurrentApiVersion);
        File.Copy(Path.Combine(BinFolder(first), "Shared.CoopAddon.dll"), Path.Combine(BinFolder(second), "Shared.CoopAddon.dll"));

        var (addons, skipped) = CreateLoader(first, second).LoadAddons();

        Assert.Single(addons);
        Assert.Equal(new SkippedAddon("Shared.CoopAddon.dll", "another module's copy of it already loaded"), Assert.Single(skipped));
    }

    // A broken addon must not stop the other mods' addons from loading.
    [Fact]
    public void LoadAddons_AddonConstructorThrows_LoadsTheOthers()
    {
        string broken = CreateModule("BrokenMod");
        string working = CreateModule("WorkingMod");
        WriteAddon(broken, "BrokenMod.CoopAddon.dll", CoopAddon.CurrentApiVersion, throwInConstructor: true);
        string typeName = WriteAddon(working, "WorkingMod.CoopAddon.dll", CoopAddon.CurrentApiVersion);

        var (addons, skipped) = CreateLoader(broken, working).LoadAddons();

        var addon = Assert.Single(addons);

        Assert.Equal(typeName, addon.GetType().FullName);
        var skip = Assert.Single(skipped);
        Assert.Equal("BrokenMod.CoopAddon.dll", skip.File);
        Assert.StartsWith("creating ", skip.Reason);
    }

    [Fact]
    public void LoadAddons_AddonForModuleThatIsNotActive_IsSkipped()
    {
        string community = CreateModule("DiplomacyCoop");
        WriteAddon(community, "DiplomacyCoop.CoopAddon.dll", CoopAddon.CurrentApiVersion, addonFor: "Diplomacy");

        var (addons, skipped) = CreateLoader(community).LoadAddons();

        Assert.Empty(addons);
        Assert.Equal(new SkippedAddon("DiplomacyCoop.CoopAddon.dll", "it's for Diplomacy, which isn't active"), Assert.Single(skipped));
    }

    // An outdated or broken addon of the mod's own must not leave the mod without co-op support.
    [Fact]
    public void LoadAddons_ModsOwnAddonDoesNotLoad_LoadsTheLastOtherAddonForIt()
    {
        string mod = CreateModule("Diplomacy");
        string community = CreateModule("DiplomacyCoop");
        string fork = CreateModule("DiplomacyCoopFork");
        WriteAddon(mod, "Diplomacy.CoopAddon.dll", CoopAddon.CurrentApiVersion + 1);
        WriteAddon(community, "DiplomacyCoop.CoopAddon.dll", CoopAddon.CurrentApiVersion, addonFor: "Diplomacy");
        string forkTypeName = WriteAddon(fork, "DiplomacyCoopFork.CoopAddon.dll", CoopAddon.CurrentApiVersion, addonFor: "Diplomacy");

        var addon = Assert.Single(CreateLoader(mod, community, fork).LoadAddons().Addons);

        Assert.Equal(forkTypeName, addon.GetType().FullName);
    }

    // The reason comes from the assembly loader, so the list says which dependency is missing instead of only that it failed.
    [Theory]
    [InlineData(MissingDependency.BaseType)]
    [InlineData(MissingDependency.AssemblyAttribute)]
    public void LoadAddons_AddonMissingADependency_ListsTheMissingAssembly(MissingDependency missingDependency)
    {
        string module = CreateModule("PartialMod");
        OptionalAssemblyLoaderTests.WriteAssembly(Path.Combine(BinFolder(module), "PartialMod.CoopAddon.dll"), missingDependency);

        var (addons, skipped) = CreateLoader(module).LoadAddons();

        Assert.Empty(addons);

        var skip = Assert.Single(skipped);
        Assert.Equal("PartialMod.CoopAddon.dll", skip.File);
        Assert.Contains("MissingOptionalDependency", skip.Reason);
    }

    // A Workshop module's folder is its numeric workshop id, so the folder can't name the module in the log.
    [Fact]
    public void GetModuleId_FolderNamedDifferently_IsTheModulesId()
    {
        string module = CreateModule("2859188632");
        WriteAddon(module, "PingMod.CoopAddon.dll", CoopAddon.CurrentApiVersion);
        var loader = CreateLoader(new[] { ("PingMod", module) });

        var addon = Assert.Single(loader.LoadAddons().Addons);

        Assert.Equal("PingMod", loader.GetModuleId(addon.GetType().Assembly));
        Assert.Null(loader.GetModuleId(typeof(CoopAddonLoaderTests).Assembly));
    }

    [Theory]
    [InlineData("public class Addon<T> : CoopAddon { public override int ApiVersion => CurrentApiVersion; }", "neither abstract nor generic")]
    [InlineData("public class Addon : CoopAddon { public override int ApiVersion => throw new System.Exception(\"no version\"); }", "no version")]
    public void LoadAddons_AddonClassCantBeUsed_IsSkipped(string source, string reason)
    {
        string module = CreateModule("BrokenMod");
        AddonCompiler.Compile(Path.Combine(BinFolder(module), "BrokenMod.CoopAddon.dll"), "using Coop.Api; " + source);

        var (addons, skipped) = CreateLoader(module).LoadAddons();

        Assert.Empty(addons);
        Assert.Contains(reason, Assert.Single(skipped).Reason);
    }

    // The mod's own addon goes first, then the latest in load order, and the first module with a working addon stops the rest.
    [Theory]
    [InlineData(new string[0], "Diplomacy", new[] { "Fork", "Community" })]
    [InlineData(new[] { "Diplomacy" }, "Fork", new[] { "Community" })]
    [InlineData(new[] { "Diplomacy", "Fork" }, "Community", new string[0])]
    public void LoadFirstWorkingModule_LoadsTheFirstThatWorksAndSkipsTheRest(string[] broken, string expected, string[] expectedSkipped)
    {
        var files = new[] { "Community", "Diplomacy", "Fork" }
            .Select((id, loadOrder) => new AddonFile($"{id}.CoopAddon.dll", null, id, "Diplomacy", loadOrder));
        var tried = new List<string>();
        var skipped = new List<(string File, string Reason)>();

        var loaded = CoopAddonLoader.LoadFirstWorkingModule("Diplomacy", files, file =>
        {
            tried.Add(file.ModuleId);
            return broken.Contains(file.ModuleId) ? null : new Mock<CoopAddon>().Object;
        }, (file, reason) => skipped.Add((file.FileName, reason)));

        Assert.Equal(expected, Assert.Single(loaded).File.ModuleId);
        Assert.Equal(broken.Append(expected), tried);
        Assert.Equal(
            expectedSkipped.Select(id => ($"{id}.CoopAddon.dll", $"Diplomacy uses the addon from {expected} instead")),
            skipped);
    }

    // Each module's id is its folder name.
    private static CoopAddonLoader CreateLoader(params string[] moduleFolders) =>
        CreateLoader(moduleFolders.Select(folder => (Path.GetFileName(folder), folder)));

    private static CoopAddonLoader CreateLoader(IEnumerable<(string Id, string Folder)> modules)
    {
        var assemblyLoader = new OptionalAssemblyLoader();
        return new CoopAddonLoader(() => modules, new AddonFileFinder(PlatformFolder, assemblyLoader), assemblyLoader);
    }

    private string CreateModule(string name)
    {
        string module = Path.Combine(modulesDirectory, name);
        Directory.CreateDirectory(BinFolder(module));
        return module;
    }

    private static string BinFolder(string module) => Path.Combine(module, "bin", PlatformFolder);

    // Writes an assembly holding one CoopAddon in a unique namespace, and returns its type name.
    private static string WriteAddon(string module, string file, int apiVersion, bool throwInConstructor = false, string addonFor = null)
    {
        string name = $"AddonProbe{Guid.NewGuid():N}";
        string addonForAttribute = addonFor == null ? "" : $"[assembly: CoopAddonFor(\"{addonFor}\")]";
        string constructorBody = throwInConstructor ? "throw new System.InvalidOperationException();" : "";
        AddonCompiler.Compile(Path.Combine(BinFolder(module), file), $@"
using Coop.Api;
{addonForAttribute}
namespace {name}
{{
    public class Addon : CoopAddon
    {{
        public Addon() {{ {constructorBody} }}
        public override int ApiVersion => {apiVersion};
    }}
}}");

        return $"{name}.Addon";
    }
}
