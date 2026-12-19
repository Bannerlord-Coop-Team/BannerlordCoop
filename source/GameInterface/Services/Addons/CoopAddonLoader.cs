using Common.Logging;
using Coop.Api;
using GameInterface.Services.Modules;
using Serilog;
using Serilog.Events;
using System;
using System.Collections.Generic;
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
    AddonLoadResult LoadAddons();

    /// <summary>The id of the module that ships <paramref name="assembly"/>, or null when it isn't an addon <see cref="LoadAddons"/> found.</summary>
    string GetModuleId(Assembly assembly);
}

/// <inheritdoc cref="ICoopAddonLoader"/>
public class CoopAddonLoader : ICoopAddonLoader
{
    private static readonly ILogger Logger = LogManager.GetLogger<CoopAddonLoader>();

    private readonly Func<IEnumerable<(string Id, string Folder)>> getActiveModules;
    private readonly IAddonFileFinder fileFinder;
    private readonly IOptionalAssemblyLoader assemblyLoader;
    private readonly Dictionary<Assembly, string> moduleIds = new Dictionary<Assembly, string>();

    public CoopAddonLoader()
        : this(
            () => ModuleHelper.GetActiveModules().Select(module => (module.Id, module.FolderPath)),
            new AddonFileFinder(),
            new OptionalAssemblyLoader())
    {
    }

    internal CoopAddonLoader(
        Func<IEnumerable<(string Id, string Folder)>> getActiveModules, IAddonFileFinder fileFinder, IOptionalAssemblyLoader assemblyLoader)
    {
        this.getActiveModules = getActiveModules;
        this.fileFinder = fileFinder;
        this.assemblyLoader = assemblyLoader;
    }

    /// <inheritdoc/>
    public string GetModuleId(Assembly assembly) => moduleIds.TryGetValue(assembly, out string moduleId) ? moduleId : null;

    /// <inheritdoc/>
    public AddonLoadResult LoadAddons()
    {
        var modules = getActiveModules().ToList();
        var (addonFiles, filesSkipped) = fileFinder.FindAddonFiles(modules);
        var skipped = new List<SkippedAddon>(filesSkipped);
        var activeModuleIds = new HashSet<string>(modules.Select(module => module.Id));
        var loaded = new List<(AddonFile File, CoopAddon Addon)>();
        // Two modules shipping the same addon would otherwise register its handlers twice.
        var loadedAssemblies = new HashSet<Assembly>();

        // Keeps each assembly's first module, because a later file with the same assembly name loads as that same assembly.
        foreach (var addonFile in addonFiles)
        {
            if (!moduleIds.ContainsKey(addonFile.Assembly)) moduleIds.Add(addonFile.Assembly, addonFile.ModuleId);
        }

        foreach (var forModule in addonFiles.GroupBy(addonFile => addonFile.ForModuleId))
        {
            if (!activeModuleIds.Contains(forModule.Key))
            {
                foreach (var addonFile in forModule)
                {
                    Skip(skipped, addonFile, $"it's for {forModule.Key}, which isn't active");
                }
                continue;
            }

            loaded.AddRange(LoadFirstWorkingModule(
                forModule.Key,
                forModule,
                addonFile => LoadAddon(addonFile, loadedAssemblies, skipped),
                (addonFile, reason) => Skip(skipped, addonFile, reason)));
        }

        // Addons register in module load order, whichever module they're for.
        return new AddonLoadResult(loaded.OrderBy(entry => entry.File.LoadOrder).Select(entry => entry.Addon).ToList(), skipped);
    }

    // Tries the modules shipping addons for one module in turn: that module itself, then the latest in load order, so an
    // addon loaded later overrides an earlier one as other modules do. The first whose addons load wins, so an outdated or
    // broken addon falls back to another one for the same module.
    internal static List<(AddonFile File, CoopAddon Addon)> LoadFirstWorkingModule(
        string forModuleId, IEnumerable<AddonFile> addonFiles, Func<AddonFile, CoopAddon> load, Action<AddonFile, string> skip)
    {
        var candidateModules = addonFiles
            .OrderByDescending(addonFile => addonFile.ModuleId == forModuleId)
            .ThenByDescending(addonFile => addonFile.LoadOrder)
            .GroupBy(addonFile => addonFile.ModuleId);

        var loaded = new List<(AddonFile File, CoopAddon Addon)>();
        string winningModuleId = null;

        foreach (var candidateModule in candidateModules)
        {
            if (winningModuleId != null)
            {
                foreach (var addonFile in candidateModule)
                {
                    skip(addonFile, $"{forModuleId} uses the addon from {winningModuleId} instead");
                }
                continue;
            }

            foreach (var addonFile in candidateModule)
            {
                var addon = load(addonFile);
                if (addon != null) loaded.Add((addonFile, addon));
            }

            if (loaded.Count > 0) winningModuleId = candidateModule.Key;
        }

        return loaded;
    }

    // Null, with the reason added to skipped, when the file has no addon co-op can use.
    private CoopAddon LoadAddon(
        AddonFile addonFile, HashSet<Assembly> loadedAssemblies, List<SkippedAddon> skipped)
    {
        if (!assemblyLoader.TryResolveTypes(addonFile.Assembly, out string failure))
        {
            AddLoggedSkip(skipped, addonFile.FileName, failure);
            return null;
        }

        if (!loadedAssemblies.Add(addonFile.Assembly))
        {
            Skip(skipped, addonFile, "another module's copy of it already loaded");
            return null;
        }

        return CreateAddon(addonFile, skipped);
    }

    private static void Skip(
        List<SkippedAddon> skipped,
        AddonFile addonFile,
        string reason,
        LogEventLevel level = LogEventLevel.Information,
        Exception exception = null)
    {
        Logger.Write(level, exception, "Skipping coop addon {File}: {Reason}", addonFile.File, reason);
        AddLoggedSkip(skipped, addonFile.FileName, reason);
    }

    // For a failure that's already in the log, such as one IOptionalAssemblyLoader reported.
    private static void AddLoggedSkip(List<SkippedAddon> skipped, string file, string reason) =>
        skipped.Add(new SkippedAddon(file, reason));

    // Co-op registers an assembly's types and patches once, so one CoopAddon class stands for the whole assembly.
    private static CoopAddon CreateAddon(AddonFile addonFile, List<SkippedAddon> skipped)
    {
        var addonTypes = addonFile.Assembly.GetTypes()
            .Where(type => typeof(CoopAddon).IsAssignableFrom(type) && !type.IsAbstract && !type.ContainsGenericParameters)
            .ToList();
        if (addonTypes.Count == 0)
        {
            Skip(skipped, addonFile, $"it has no class deriving from {nameof(CoopAddon)} that is neither abstract nor generic", LogEventLevel.Warning);
            return null;
        }

        CoopAddon created = null;
        foreach (var addonType in addonTypes)
        {
            if (created != null)
            {
                Skip(skipped, addonFile, $"{addonType.FullName} is ignored, an addon has one {nameof(CoopAddon)} class and co-op uses {created.GetType().FullName}",
                    LogEventLevel.Warning);
            }
            else if (TryCreateAddon(addonType, addonFile, skipped, out var addon))
            {
                created = addon;
            }
        }

        return created;
    }

    private static bool TryCreateAddon(
        Type addonType, AddonFile addonFile, List<SkippedAddon> skipped, out CoopAddon addon)
    {
        addon = null;
        CoopAddon candidate;
        int apiVersion;
        try
        {
            candidate = (CoopAddon)Activator.CreateInstance(addonType);
            apiVersion = candidate.ApiVersion;
        }
        catch (Exception e)
        {
            Skip(skipped, addonFile, $"creating {addonType.FullName} threw {e.GetBaseException().Message}", LogEventLevel.Warning, e);
            return false;
        }

        // Newer than co-op means it may use API this co-op doesn't have, older than the minimum means a change broke it
        if (apiVersion < CoopAddon.MinimumApiVersion || apiVersion > CoopAddon.CurrentApiVersion)
        {
            Skip(skipped, addonFile, $"{addonType.FullName} is built for addon API {apiVersion}, " +
                $"co-op loads {CoopAddon.MinimumApiVersion} to {CoopAddon.CurrentApiVersion}", LogEventLevel.Warning);
            return false;
        }

        Logger.Information("Loaded coop addon {Addon} {Version} from {File}",
            addonType.FullName, addonFile.Assembly.GetName().Version, addonFile.File);
        addon = candidate;
        return true;
    }
}
