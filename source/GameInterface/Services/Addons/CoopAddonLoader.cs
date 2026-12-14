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
/// Finds the <c>*.CoopAddon.dll</c> assemblies that active modules ship in their bin folder or its subfolders and
/// creates their <see cref="CoopAddon"/>s. Nothing loads these assemblies without co-op, so a mod runs the same without
/// it. An addon for a module that isn't active is skipped, and so is one for a module another addon has priority for,
/// as <see cref="CoopAddonForAttribute"/> describes.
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

    private readonly Func<IEnumerable<(string Id, string Folder)>> getActiveModules;
    private readonly string platformFolder;

    // Win64_Shipping_Client on the game and the dedicated server's own folder on the server, taken from where co-op itself loaded.
    public CoopAddonLoader()
        : this(
            () => ModuleHelper.GetActiveModules().Select(module => (module.Id, module.FolderPath)),
            Path.GetFileName(Path.GetDirectoryName(typeof(CoopAddonLoader).Assembly.Location)))
    {
    }

    internal CoopAddonLoader(Func<IEnumerable<(string Id, string Folder)>> getActiveModules, string platformFolder)
    {
        this.getActiveModules = getActiveModules;
        this.platformFolder = platformFolder;
    }

    /// <inheritdoc/>
    public IReadOnlyList<CoopAddon> LoadAddons()
    {
        var modules = getActiveModules().ToList();
        var activeModuleIds = new HashSet<string>(modules.Select(module => module.Id));
        var loaded = new List<(int LoadOrder, CoopAddon Addon)>();
        // Two modules shipping the same addon would otherwise register its handlers twice.
        var loadedAssemblies = new HashSet<Assembly>();

        foreach (var forModule in FindAddonFiles(modules).GroupBy(addonFile => addonFile.ForModuleId))
        {
            if (!activeModuleIds.Contains(forModule.Key))
            {
                foreach (var addonFile in forModule)
                    Logger.Information("Skipping coop addon {File}: it's for {Module}, which isn't active", addonFile.File, forModule.Key);
                continue;
            }

            loaded.AddRange(LoadAddonsFor(forModule, loadedAssemblies));
        }

        // Addons register in module load order, whichever module they're for.
        return loaded.OrderBy(entry => entry.LoadOrder).Select(entry => entry.Addon).ToList();
    }

    // Tries the modules shipping addons for one module in turn: that module itself, then the latest in load order, so an
    // addon loaded later overrides an earlier one as other modules do. The first whose addons load wins, so an outdated or
    // broken addon falls back to another one for the same module.
    private static List<(int LoadOrder, CoopAddon Addon)> LoadAddonsFor(IGrouping<string, AddonFile> forModule, HashSet<Assembly> loadedAssemblies)
    {
        var candidateModules = forModule
            .OrderBy(addonFile => addonFile.ModuleId != forModule.Key)
            .ThenByDescending(addonFile => addonFile.LoadOrder)
            .GroupBy(addonFile => addonFile.ModuleId);

        var loaded = new List<(int LoadOrder, CoopAddon Addon)>();
        string winningModuleId = null;

        foreach (var candidateModule in candidateModules)
        {
            foreach (var addonFile in candidateModule)
            {
                if (winningModuleId != null)
                {
                    Logger.Information("Skipping coop addon {File}: {Module} uses the addon from {WinningModule} instead",
                        addonFile.File, forModule.Key, winningModuleId);
                    continue;
                }

                if (!OptionalAssemblyLoader.TryResolveTypes(addonFile.Assembly)) continue;
                if (!loadedAssemblies.Add(addonFile.Assembly)) continue;

                loaded.AddRange(CreateAddons(addonFile.Assembly, addonFile.File).Select(addon => (addonFile.LoadOrder, addon)));
            }

            if (winningModuleId == null && loaded.Count > 0) winningModuleId = candidateModule.Key;
        }

        return loaded;
    }

    // Opens every addon file without resolving its types, so an addon for a mod that isn't installed is skipped quietly.
    private List<AddonFile> FindAddonFiles(List<(string Id, string Folder)> modules)
    {
        var addonFiles = new List<AddonFile>();

        for (int loadOrder = 0; loadOrder < modules.Count; loadOrder++)
        {
            var (moduleId, moduleFolder) = modules[loadOrder];
            string binFolder = Path.Combine(moduleFolder, "bin", platformFolder);
            if (!Directory.Exists(binFolder)) continue;

            string[] files;
            try
            {
                // Subfolders let a module group its addons.
                files = Directory.GetFiles(binFolder, AddonFilePattern, SearchOption.AllDirectories);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Logger.Warning("Could not search {Folder} for coop addons: {Reason}", binFolder, e.Message);
                continue;
            }

            foreach (string file in files)
            {
                var assemblyLoader = new OptionalAssemblyLoader(Path.GetDirectoryName(file));
                if (!assemblyLoader.TryOpen(Path.GetFileName(file), out var assembly)) continue;
                if (!OptionalAssemblyLoader.TryGetAttribute<CoopAddonForAttribute>(assembly, out var addonFor)) continue;

                // An assembly name loads once, so a second file with the same name runs as the first one's build.
                if (!string.Equals(Path.GetFullPath(assembly.Location), Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase))
                    Logger.Information("{File} has the same assembly name as {LoadedFile}, so it runs as that build", file, assembly.Location);

                addonFiles.Add(new AddonFile(file, assembly, moduleId, addonFor?.ModuleId ?? moduleId, loadOrder));
            }
        }

        return addonFiles;
    }

    private static IEnumerable<CoopAddon> CreateAddons(Assembly assembly, string file)
    {
        var addonTypes = assembly.GetTypes()
            .Where(type => typeof(CoopAddon).IsAssignableFrom(type) && !type.IsAbstract)
            .ToList();
        if (addonTypes.Count == 0)
            Logger.Warning("Skipping coop addon {File}: it has no class deriving from {CoopAddon}", file, nameof(CoopAddon));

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

    private sealed class AddonFile
    {
        public AddonFile(string file, Assembly assembly, string moduleId, string forModuleId, int loadOrder)
        {
            File = file;
            Assembly = assembly;
            ModuleId = moduleId;
            ForModuleId = forModuleId;
            LoadOrder = loadOrder;
        }

        public string File { get; }
        public Assembly Assembly { get; }
        public string ModuleId { get; }
        // The module whose mod the addon gives co-op support, from CoopAddonForAttribute or else its own module.
        public string ForModuleId { get; }
        public int LoadOrder { get; }
    }
}
