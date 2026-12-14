using Coop.Api;
using GameInterface.Services.Addons;
using GameInterface.Tests.Services.Modules;
using Mono.Cecil;
using Mono.Cecil.Cil;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Xunit;
using CecilMethodAttributes = Mono.Cecil.MethodAttributes;
using CecilPropertyAttributes = Mono.Cecil.PropertyAttributes;
using CecilTypeAttributes = Mono.Cecil.TypeAttributes;

namespace GameInterface.Tests.Services.Addons;

/// <summary>
/// Covers finding and creating the coop addons that active modules ship, using real addon assemblies written to disk.
/// </summary>
public class CoopAddonLoaderTests : IDisposable
{
    private const string PlatformFolder = "Win64_Shipping_Client";

    private readonly string modulesDirectory = Path.Combine(Path.GetTempPath(), $"addon-loader-{Guid.NewGuid():N}");
    private readonly List<(string File, string Reason)> skipped = new List<(string File, string Reason)>();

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

    [Fact]
    public void LoadAddons_AddonInModuleBin_CreatesItsModule()
    {
        string module = CreateModule("SomeMod");
        string typeName = WriteAddon(module, "SomeMod.CoopAddon.dll", CoopAddon.CurrentApiVersion);

        var addon = Assert.Single(CreateLoader(module).LoadAddons(skipped));

        Assert.Equal(typeName, addon.GetType().FullName);
    }

    [Fact]
    public void LoadAddons_AddonInSubfolderOfModuleBin_CreatesItsModule()
    {
        string module = CreateModule("SomeMod");
        string subfolder = Path.Combine("Addons", "Nested");
        Directory.CreateDirectory(Path.Combine(BinFolder(module), subfolder));
        string typeName = WriteAddon(module, Path.Combine(subfolder, "SomeMod.CoopAddon.dll"), CoopAddon.CurrentApiVersion);

        var addon = Assert.Single(CreateLoader(module).LoadAddons(skipped));

        Assert.Equal(typeName, addon.GetType().FullName);
    }

    // Built against a newer co-op, it may use API this co-op doesn't have.
    [Fact]
    public void LoadAddons_NewerApiVersion_IsSkipped()
    {
        string module = CreateModule("NewerMod");
        WriteAddon(module, "NewerMod.CoopAddon.dll", CoopAddon.CurrentApiVersion + 1);

        Assert.Empty(CreateLoader(module).LoadAddons(skipped));
        var skip = Assert.Single(skipped);
        Assert.Equal("NewerMod.CoopAddon.dll", skip.File);
        Assert.Contains($"built for addon API {CoopAddon.CurrentApiVersion + 1}", skip.Reason);
    }

    [Fact]
    public void LoadAddons_ApiVersionBelowMinimum_IsSkipped()
    {
        string module = CreateModule("OldMod");
        WriteAddon(module, "OldMod.CoopAddon.dll", CoopAddon.MinimumApiVersion - 1);

        Assert.Empty(CreateLoader(module).LoadAddons(skipped));
    }

    // Two mods shipping the same addon file would otherwise register its handlers twice.
    [Fact]
    public void LoadAddons_SameAddonInTwoModules_LoadsOnce()
    {
        string first = CreateModule("FirstMod");
        string second = CreateModule("SecondMod");
        WriteAddon(first, "Shared.CoopAddon.dll", CoopAddon.CurrentApiVersion);
        File.Copy(Path.Combine(BinFolder(first), "Shared.CoopAddon.dll"), Path.Combine(BinFolder(second), "Shared.CoopAddon.dll"));

        Assert.Single(CreateLoader(first, second).LoadAddons(skipped));
        Assert.Equal(("Shared.CoopAddon.dll", "another module's copy of it already loaded"), Assert.Single(skipped));
    }

    // A broken addon must not stop the other mods' addons from loading.
    [Fact]
    public void LoadAddons_AddonConstructorThrows_LoadsTheOthers()
    {
        string broken = CreateModule("BrokenMod");
        string working = CreateModule("WorkingMod");
        WriteAddon(broken, "BrokenMod.CoopAddon.dll", CoopAddon.CurrentApiVersion, throwInConstructor: true);
        string typeName = WriteAddon(working, "WorkingMod.CoopAddon.dll", CoopAddon.CurrentApiVersion);

        var addon = Assert.Single(CreateLoader(broken, working).LoadAddons(skipped));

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

        Assert.Empty(CreateLoader(community).LoadAddons(skipped));
        Assert.Equal(("DiplomacyCoop.CoopAddon.dll", "it's for Diplomacy, which isn't active"), Assert.Single(skipped));
    }

    // The other addon comes later in load order, so only priority can pick the mod's own.
    [Fact]
    public void LoadAddons_ModShipsItsOwnAddon_SkipsOtherAddonsForIt()
    {
        string mod = CreateModule("Diplomacy");
        string community = CreateModule("DiplomacyCoop");
        string ownTypeName = WriteAddon(mod, "Diplomacy.CoopAddon.dll", CoopAddon.CurrentApiVersion);
        WriteAddon(community, "DiplomacyCoop.CoopAddon.dll", CoopAddon.CurrentApiVersion, addonFor: "Diplomacy");

        var addon = Assert.Single(CreateLoader(mod, community).LoadAddons(skipped));

        Assert.Equal(ownTypeName, addon.GetType().FullName);
        Assert.Equal(("DiplomacyCoop.CoopAddon.dll", "Diplomacy uses the addon from Diplomacy instead"), Assert.Single(skipped));
    }

    // An outdated or broken addon of the mod's own must not leave the mod without co-op support.
    [Fact]
    public void LoadAddons_ModsOwnAddonDoesNotLoad_LoadsTheNextAddonForIt()
    {
        string community = CreateModule("DiplomacyCoop");
        string mod = CreateModule("Diplomacy");
        string communityTypeName = WriteAddon(community, "DiplomacyCoop.CoopAddon.dll", CoopAddon.CurrentApiVersion, addonFor: "Diplomacy");
        WriteAddon(mod, "Diplomacy.CoopAddon.dll", CoopAddon.CurrentApiVersion + 1);

        var addon = Assert.Single(CreateLoader(community, mod).LoadAddons(skipped));

        Assert.Equal(communityTypeName, addon.GetType().FullName);
    }

    // The reason comes from the assembly loader, so the list says which dependency is missing instead of only that it failed.
    [Fact]
    public void LoadAddons_AddonMissingADependency_ListsTheMissingAssembly()
    {
        string module = CreateModule("PartialMod");
        OptionalAssemblyLoaderTests.WriteAssembly(Path.Combine(BinFolder(module), "PartialMod.CoopAddon.dll"), withMissingDependency: true);

        Assert.Empty(CreateLoader(module).LoadAddons(skipped));

        var skip = Assert.Single(skipped);
        Assert.Equal("PartialMod.CoopAddon.dll", skip.File);
        Assert.Contains("MissingOptionalDependency", skip.Reason);
    }

    // A later module overrides an earlier one's addon, as later modules override earlier ones elsewhere in the game.
    [Fact]
    public void LoadAddons_TwoOtherAddonsForOneMod_LoadsTheLastInLoadOrder()
    {
        string mod = CreateModule("Diplomacy");
        string first = CreateModule("DiplomacyCoop");
        string last = CreateModule("DiplomacyCoopFork");
        WriteAddon(first, "DiplomacyCoop.CoopAddon.dll", CoopAddon.CurrentApiVersion, addonFor: "Diplomacy");
        string lastTypeName = WriteAddon(last, "DiplomacyCoopFork.CoopAddon.dll", CoopAddon.CurrentApiVersion, addonFor: "Diplomacy");

        var addon = Assert.Single(CreateLoader(mod, first, last).LoadAddons(skipped));

        Assert.Equal(lastTypeName, addon.GetType().FullName);
    }

    // Each module's id is its folder name.
    private static CoopAddonLoader CreateLoader(params string[] moduleFolders) =>
        new CoopAddonLoader(() => moduleFolders.Select(folder => (Path.GetFileName(folder), folder)), PlatformFolder);

    private string CreateModule(string name)
    {
        string module = Path.Combine(modulesDirectory, name);
        Directory.CreateDirectory(BinFolder(module));
        return module;
    }

    private static string BinFolder(string module) => Path.Combine(module, "bin", PlatformFolder);

    // Writes a uniquely named assembly holding one CoopAddon whose ApiVersion returns apiVersion, and returns its type name.
    private static string WriteAddon(string module, string file, int apiVersion, bool throwInConstructor = false, string addonFor = null)
    {
        string name = $"AddonProbe{Guid.NewGuid():N}";
        var definition = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition(name, new Version(1, 0, 0, 0)), name, ModuleKind.Dll);
        var mainModule = definition.MainModule;

        if (addonFor != null)
        {
            var forAttribute = new CustomAttribute(mainModule.ImportReference(typeof(CoopAddonForAttribute).GetConstructor(new[] { typeof(string) })));
            forAttribute.ConstructorArguments.Add(new CustomAttributeArgument(mainModule.TypeSystem.String, addonFor));
            definition.CustomAttributes.Add(forAttribute);
        }

        var addonType = new TypeDefinition(name, "Addon", CecilTypeAttributes.Public | CecilTypeAttributes.Class,
            mainModule.ImportReference(typeof(CoopAddon)));

        var baseConstructor = typeof(CoopAddon).GetConstructor(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
        var constructor = new MethodDefinition(".ctor",
            CecilMethodAttributes.Public | CecilMethodAttributes.HideBySig | CecilMethodAttributes.SpecialName | CecilMethodAttributes.RTSpecialName,
            mainModule.TypeSystem.Void);
        var constructorIl = constructor.Body.GetILProcessor();
        constructorIl.Emit(OpCodes.Ldarg_0);
        constructorIl.Emit(OpCodes.Call, mainModule.ImportReference(baseConstructor));
        if (throwInConstructor)
        {
            constructorIl.Emit(OpCodes.Newobj, mainModule.ImportReference(typeof(InvalidOperationException).GetConstructor(Type.EmptyTypes)));
            constructorIl.Emit(OpCodes.Throw);
        }
        else
        {
            constructorIl.Emit(OpCodes.Ret);
        }
        addonType.Methods.Add(constructor);

        var getter = new MethodDefinition("get_" + nameof(CoopAddon.ApiVersion),
            CecilMethodAttributes.Public | CecilMethodAttributes.Virtual | CecilMethodAttributes.HideBySig | CecilMethodAttributes.SpecialName,
            mainModule.TypeSystem.Int32);
        var getterIl = getter.Body.GetILProcessor();
        getterIl.Emit(OpCodes.Ldc_I4, apiVersion);
        getterIl.Emit(OpCodes.Ret);
        addonType.Methods.Add(getter);
        addonType.Properties.Add(new PropertyDefinition(nameof(CoopAddon.ApiVersion), CecilPropertyAttributes.None, mainModule.TypeSystem.Int32)
        {
            GetMethod = getter,
        });

        mainModule.Types.Add(addonType);
        definition.Write(Path.Combine(BinFolder(module), file));

        return addonType.FullName;
    }
}
