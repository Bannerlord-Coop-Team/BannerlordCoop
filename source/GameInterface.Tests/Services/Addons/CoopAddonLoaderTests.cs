using Coop.Api;
using GameInterface.Services.Addons;
using Mono.Cecil;
using Mono.Cecil.Cil;
using System;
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

        var addon = Assert.Single(CreateLoader(module).LoadAddons());

        Assert.Equal(typeName, addon.GetType().FullName);
    }

    // Built against a newer co-op, it may use API this co-op doesn't have.
    [Fact]
    public void LoadAddons_NewerApiVersion_IsSkipped()
    {
        string module = CreateModule("NewerMod");
        WriteAddon(module, "NewerMod.CoopAddon.dll", CoopAddon.CurrentApiVersion + 1);

        Assert.Empty(CreateLoader(module).LoadAddons());
    }

    [Fact]
    public void LoadAddons_ApiVersionBelowMinimum_IsSkipped()
    {
        string module = CreateModule("OldMod");
        WriteAddon(module, "OldMod.CoopAddon.dll", CoopAddon.MinimumApiVersion - 1);

        Assert.Empty(CreateLoader(module).LoadAddons());
    }

    // Two mods shipping the same addon file would otherwise register its handlers twice.
    [Fact]
    public void LoadAddons_SameAddonInTwoModules_LoadsOnce()
    {
        string first = CreateModule("FirstMod");
        string second = CreateModule("SecondMod");
        WriteAddon(first, "Shared.CoopAddon.dll", CoopAddon.CurrentApiVersion);
        File.Copy(Path.Combine(BinFolder(first), "Shared.CoopAddon.dll"), Path.Combine(BinFolder(second), "Shared.CoopAddon.dll"));

        Assert.Single(CreateLoader(first, second).LoadAddons());
    }

    // A broken addon must not stop the other mods' addons from loading.
    [Fact]
    public void LoadAddons_AddonConstructorThrows_LoadsTheOthers()
    {
        string broken = CreateModule("BrokenMod");
        string working = CreateModule("WorkingMod");
        WriteAddon(broken, "BrokenMod.CoopAddon.dll", CoopAddon.CurrentApiVersion, throwInConstructor: true);
        string typeName = WriteAddon(working, "WorkingMod.CoopAddon.dll", CoopAddon.CurrentApiVersion);

        var addon = Assert.Single(CreateLoader(broken, working).LoadAddons());

        Assert.Equal(typeName, addon.GetType().FullName);
    }

    [Fact]
    public void LoadAddons_AddonForModuleThatIsNotActive_IsSkipped()
    {
        string community = CreateModule("DiplomacyCoop");
        WriteAddon(community, "DiplomacyCoop.CoopAddon.dll", CoopAddon.CurrentApiVersion, addonFor: "Diplomacy");

        Assert.Empty(CreateLoader(community).LoadAddons());
    }

    // The community and co-op addons come first in load order, so only priority can pick the mod's own.
    [Fact]
    public void LoadAddons_ModShipsItsOwnAddon_SkipsOtherAddonsForIt()
    {
        string community = CreateModule("DiplomacyCoop");
        string coop = CreateModule("Coop");
        string mod = CreateModule("Diplomacy");
        WriteAddon(community, "DiplomacyCoop.CoopAddon.dll", CoopAddon.CurrentApiVersion, addonFor: "Diplomacy");
        WriteAddon(coop, "Diplomacy.CoopAddon.dll", CoopAddon.CurrentApiVersion, addonFor: "Diplomacy");
        string ownTypeName = WriteAddon(mod, "Diplomacy.CoopAddon.dll", CoopAddon.CurrentApiVersion);

        var addon = Assert.Single(CreateLoader(community, coop, mod).LoadAddons());

        Assert.Equal(ownTypeName, addon.GetType().FullName);
    }

    // An outdated or broken addon of the mod's own must not leave the mod without co-op support.
    [Fact]
    public void LoadAddons_ModsOwnAddonDoesNotLoad_LoadsTheNextAddonForIt()
    {
        string community = CreateModule("DiplomacyCoop");
        string mod = CreateModule("Diplomacy");
        string communityTypeName = WriteAddon(community, "DiplomacyCoop.CoopAddon.dll", CoopAddon.CurrentApiVersion, addonFor: "Diplomacy");
        WriteAddon(mod, "Diplomacy.CoopAddon.dll", CoopAddon.CurrentApiVersion + 1);

        var addon = Assert.Single(CreateLoader(community, mod).LoadAddons());

        Assert.Equal(communityTypeName, addon.GetType().FullName);
    }

    [Fact]
    public void LoadAddons_CoopModuleAndCommunityAddonForOneMod_LoadsTheCoopModules()
    {
        string community = CreateModule("DiplomacyCoop");
        string coop = CreateModule("Coop");
        string mod = CreateModule("Diplomacy");
        WriteAddon(community, "DiplomacyCoop.CoopAddon.dll", CoopAddon.CurrentApiVersion, addonFor: "Diplomacy");
        string coopTypeName = WriteAddon(coop, "Diplomacy.CoopAddon.dll", CoopAddon.CurrentApiVersion, addonFor: "Diplomacy");
        // The game lists module folders relative to its bin folder, while the co-op module's comes from its own location.
        string relativeCoop = Path.GetRelativePath(Environment.CurrentDirectory, coop);

        var addon = Assert.Single(CreateLoader(community, relativeCoop, mod).LoadAddons());

        Assert.Equal(coopTypeName, addon.GetType().FullName);
    }

    [Fact]
    public void LoadAddons_TwoCommunityAddonsForOneMod_LoadsTheFirstInLoadOrder()
    {
        string first = CreateModule("DiplomacyCoop");
        string second = CreateModule("DiplomacyCoopFork");
        string mod = CreateModule("Diplomacy");
        string firstTypeName = WriteAddon(first, "DiplomacyCoop.CoopAddon.dll", CoopAddon.CurrentApiVersion, addonFor: "Diplomacy");
        WriteAddon(second, "DiplomacyCoopFork.CoopAddon.dll", CoopAddon.CurrentApiVersion, addonFor: "Diplomacy");

        var addon = Assert.Single(CreateLoader(first, second, mod).LoadAddons());

        Assert.Equal(firstTypeName, addon.GetType().FullName);
    }

    // Each module's id is its folder name, and the module named Coop is the co-op module.
    private CoopAddonLoader CreateLoader(params string[] moduleFolders) =>
        new CoopAddonLoader(
            () => moduleFolders.Select(folder => (Path.GetFileName(folder), folder)),
            PlatformFolder,
            Path.Combine(modulesDirectory, "Coop"));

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
