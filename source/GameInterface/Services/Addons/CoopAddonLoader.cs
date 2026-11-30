using Common.Logging;
using Coop.Api;
using GameInterface.Services.Modules;
using Serilog;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using TaleWorlds.ModuleManager;

namespace GameInterface.Services.Addons;

/// <summary>
/// Finds the <c>*.CoopAddon.dll</c> assemblies that active modules ship in their bin folder and creates their
/// <see cref="CoopAddon"/>s. Nothing loads these assemblies without co-op, so a mod runs the same without it.
/// </summary>
public interface ICoopAddonLoader
{
    /// <summary>Loads every addon assembly of the active modules, skipping any that fail to load or target another API version.</summary>
    IReadOnlyList<CoopAddon> LoadAddons();
}

/// <inheritdoc cref="ICoopAddonLoader"/>
public class CoopAddonLoader : ICoopAddonLoader
{
    internal const string AddonFilePattern = "*.CoopAddon.dll";

    private static readonly ILogger Logger = LogManager.GetLogger<CoopAddonLoader>();

    private readonly Func<IEnumerable<string>> getActiveModuleFolders;
    private readonly string platformFolder;

    // Win64_Shipping_Client on the game and the dedicated server's own folder on the server, taken from where co-op itself loaded.
    public CoopAddonLoader()
        : this(
            () => ModuleHelper.GetActiveModules().Select(module => module.FolderPath),
            Path.GetFileName(Path.GetDirectoryName(typeof(CoopAddonLoader).Assembly.Location)))
    {
    }

    internal CoopAddonLoader(Func<IEnumerable<string>> getActiveModuleFolders, string platformFolder)
    {
        this.getActiveModuleFolders = getActiveModuleFolders;
        this.platformFolder = platformFolder;
    }

    /// <inheritdoc/>
    public IReadOnlyList<CoopAddon> LoadAddons()
    {
        var addons = new List<CoopAddon>();
        // Two modules shipping the same addon would otherwise register its handlers twice.
        var loadedAssemblies = new HashSet<Assembly>();

        foreach (string moduleFolder in getActiveModuleFolders())
        {
            string binFolder = Path.Combine(moduleFolder, "bin", platformFolder);
            if (!Directory.Exists(binFolder)) continue;

            var assemblyLoader = new OptionalAssemblyLoader(binFolder);
            foreach (string file in Directory.GetFiles(binFolder, AddonFilePattern))
            {
                if (!assemblyLoader.TryLoad(Path.GetFileName(file), out var assembly)) continue;
                if (!loadedAssemblies.Add(assembly)) continue;

                addons.AddRange(CreateAddons(assembly, file));
            }
        }

        return addons;
    }

    private static IEnumerable<CoopAddon> CreateAddons(Assembly assembly, string file)
    {
        var addonTypes = assembly.GetTypes()
            .Where(type => typeof(CoopAddon).IsAssignableFrom(type) && !type.IsAbstract);

        foreach (var addonType in addonTypes)
        {
            CoopAddon addon;
            try
            {
                addon = (CoopAddon)Activator.CreateInstance(addonType);
            }
            catch (Exception e) when (e is TargetInvocationException || e is MissingMethodException || e is MemberAccessException)
            {
                Logger.Warning(e, "Could not create coop addon {Addon} from {File}", addonType.FullName, file);
                continue;
            }

            // Newer than co-op means it may use API this co-op doesn't have, older than the minimum means a change broke it
            if (addon.ApiVersion < CoopAddon.MinimumApiVersion || addon.ApiVersion > CoopAddon.CurrentApiVersion)
            {
                Logger.Warning("Skipping coop addon {Addon} from {File}: built for addon API {AddonApi}, co-op loads {MinimumApi} to {CoopApi}",
                    addonType.FullName, file, addon.ApiVersion, CoopAddon.MinimumApiVersion, CoopAddon.CurrentApiVersion);
                continue;
            }

            Logger.Information("Loaded coop addon {Addon} {Version} from {File}",
                addonType.FullName, assembly.GetName().Version, file);
            yield return addon;
        }
    }
}
