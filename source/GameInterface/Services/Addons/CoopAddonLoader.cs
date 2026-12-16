using Common.Logging;
using Coop.Api;
using GameInterface.Services.Modules;
using Serilog;
using Serilog.Events;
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
    /// <summary>
    /// Loads every addon assembly of the active modules, skipping any that fail to load or target another API version.
    /// Each skipped addon file, or bin folder that can't be searched, is returned with the reason.
    /// </summary>
    (IReadOnlyList<CoopAddon> Addons, IReadOnlyList<(string File, string Reason)> Skipped) LoadAddons();

    /// <summary>The id of the module that ships <paramref name="assembly"/>, or null when it isn't an addon <see cref="LoadAddons"/> found.</summary>
    string GetModuleId(Assembly assembly);
}

/// <inheritdoc cref="ICoopAddonLoader"/>
public class CoopAddonLoader : ICoopAddonLoader
{
    internal const string AddonFilePattern = "*.CoopAddon.dll";

    private static readonly ILogger Logger = LogManager.GetLogger<CoopAddonLoader>();

    private readonly Func<IEnumerable<(string Id, string Folder)>> getActiveModules;
    private readonly string platformFolder;
    private readonly Dictionary<Assembly, string> moduleIds = new Dictionary<Assembly, string>();
    private readonly List<(string File, string Reason)> skipped = new List<(string File, string Reason)>();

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
    public string GetModuleId(Assembly assembly) => moduleIds.TryGetValue(assembly, out string moduleId) ? moduleId : null;

    /// <inheritdoc/>
    public (IReadOnlyList<CoopAddon> Addons, IReadOnlyList<(string File, string Reason)> Skipped) LoadAddons()
    {
        skipped.Clear();
        var modules = getActiveModules().ToList();
        var activeModuleIds = new HashSet<string>(modules.Select(module => module.Id));
        var loaded = new List<(AddonFile File, CoopAddon Addon)>();
        // Two modules shipping the same addon would otherwise register its handlers twice.
        var loadedAssemblies = new HashSet<Assembly>();

        foreach (var forModule in FindAddonFiles(modules).GroupBy(addonFile => addonFile.ForModuleId))
        {
            if (!activeModuleIds.Contains(forModule.Key))
            {
                foreach (var addonFile in forModule)
                {
                    Skip(addonFile, $"it's for {forModule.Key}, which isn't active");
                }
                continue;
            }

            loaded.AddRange(LoadFirstWorkingModule(
                forModule.Key, forModule, addonFile => LoadAddon(addonFile, loadedAssemblies), Skip));
        }

        // Addons register in module load order, whichever module they're for.
        return (loaded.OrderBy(entry => entry.File.LoadOrder).Select(entry => entry.Addon).ToList(), skipped.ToList());
    }

    // Tries the modules shipping addons for one module in turn: that module itself, then the latest in load order, so an
    // addon loaded later overrides an earlier one as other modules do. The first whose addons load wins, so an outdated or
    // broken addon falls back to another one for the same module.
    internal static List<(AddonFile File, CoopAddon Addon)> LoadFirstWorkingModule(
        string forModuleId, IEnumerable<AddonFile> addonFiles, Func<AddonFile, CoopAddon> load, Action<AddonFile, string> skip)
    {
        var candidateModules = addonFiles
            .OrderBy(addonFile => addonFile.ModuleId != forModuleId)
            .ThenByDescending(addonFile => addonFile.LoadOrder)
            .GroupBy(addonFile => addonFile.ModuleId);

        var loaded = new List<(AddonFile File, CoopAddon Addon)>();

        foreach (var candidateModule in candidateModules)
        {
            if (loaded.Count > 0)
            {
                foreach (var addonFile in candidateModule)
                {
                    skip(addonFile, $"{forModuleId} uses the addon from {loaded[0].File.ModuleId} instead");
                }
                continue;
            }

            foreach (var addonFile in candidateModule)
            {
                var addon = load(addonFile);
                if (addon != null) loaded.Add((addonFile, addon));
            }
        }

        return loaded;
    }

    // Null, with the reason added to skipped, when the file has no addon co-op can use.
    private CoopAddon LoadAddon(AddonFile addonFile, HashSet<Assembly> loadedAssemblies)
    {
        if (!OptionalAssemblyLoader.TryResolveTypes(addonFile.Assembly, out string failure))
        {
            skipped.Add((addonFile.FileName, failure));
            return null;
        }

        if (!loadedAssemblies.Add(addonFile.Assembly))
        {
            Skip(addonFile, "another module's copy of it already loaded");
            return null;
        }

        return CreateAddon(addonFile);
    }

    private void Skip(AddonFile addonFile, string reason) => Skip(addonFile, reason, LogEventLevel.Information);

    private void Skip(AddonFile addonFile, string reason, LogEventLevel level, Exception exception = null)
    {
        Logger.Write(level, exception, "Skipping coop addon {File}: {Reason}", addonFile.File, reason);
        skipped.Add((addonFile.FileName, reason));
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
                skipped.Add((binFolder, $"could not search it for coop addons, {e.Message}"));
                continue;
            }

            foreach (string file in files)
            {
                if (!OptionalAssemblyLoader.TryOpen(file, out var assembly, out string failure)
                    || !OptionalAssemblyLoader.TryGetAttribute<CoopAddonForAttribute>(assembly, out var addonFor, out failure))
                {
                    skipped.Add((Path.GetFileName(file), failure));
                    continue;
                }

                // An assembly name loads once, so a second file with the same name runs as the first one's build.
                if (!string.Equals(Path.GetFullPath(assembly.Location), Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase))
                    Logger.Information("{File} has the same assembly name as {LoadedFile}, so it runs as that build", file, assembly.Location);

                if (!moduleIds.ContainsKey(assembly)) moduleIds.Add(assembly, moduleId);
                addonFiles.Add(new AddonFile(file, assembly, moduleId, addonFor?.ModuleId ?? moduleId, loadOrder));
            }
        }

        return addonFiles;
    }

    // Co-op registers an assembly's types and patches once, so one CoopAddon class stands for the whole assembly.
    private CoopAddon CreateAddon(AddonFile addonFile)
    {
        var addonTypes = addonFile.Assembly.GetTypes()
            .Where(type => typeof(CoopAddon).IsAssignableFrom(type) && !type.IsAbstract && !type.ContainsGenericParameters)
            .ToList();
        if (addonTypes.Count == 0)
            Skip(addonFile, $"it has no class deriving from {nameof(CoopAddon)} that is neither abstract nor generic", LogEventLevel.Warning);

        CoopAddon created = null;
        foreach (var addonType in addonTypes)
        {
            if (created != null)
            {
                Skip(addonFile, $"{addonType.FullName} is ignored, an addon has one {nameof(CoopAddon)} class and co-op uses {created.GetType().FullName}",
                    LogEventLevel.Warning);
                continue;
            }

            CoopAddon addon;
            int apiVersion;
            try
            {
                addon = (CoopAddon)Activator.CreateInstance(addonType);
                apiVersion = addon.ApiVersion;
            }
            catch (Exception e)
            {
                Skip(addonFile, $"creating {addonType.FullName} threw {(e.InnerException ?? e).Message}", LogEventLevel.Warning, e);
                continue;
            }

            // Newer than co-op means it may use API this co-op doesn't have, older than the minimum means a change broke it
            if (apiVersion < CoopAddon.MinimumApiVersion || apiVersion > CoopAddon.CurrentApiVersion)
            {
                Skip(addonFile, $"{addonType.FullName} is built for addon API {apiVersion}, " +
                    $"co-op loads {CoopAddon.MinimumApiVersion} to {CoopAddon.CurrentApiVersion}", LogEventLevel.Warning);
                continue;
            }

            Logger.Information("Loaded coop addon {Addon} {Version} from {File}",
                addonType.FullName, addonFile.Assembly.GetName().Version, addonFile.File);
            created = addon;
        }

        return created;
    }

    /// <summary>An addon assembly a module ships, opened but not yet checked.</summary>
    internal sealed class AddonFile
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
        public string FileName => Path.GetFileName(File);
        public Assembly Assembly { get; }
        public string ModuleId { get; }
        // The module whose mod the addon gives co-op support, from CoopAddonForAttribute or else its own module.
        public string ForModuleId { get; }
        public int LoadOrder { get; }
    }
}
