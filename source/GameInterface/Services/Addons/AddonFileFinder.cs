using Common.Logging;
using Coop.Api;
using GameInterface.Services.Modules;
using Serilog;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace GameInterface.Services.Addons;

/// <summary>Finds and opens the <c>*.CoopAddon.dll</c> files that modules ship in their bin folder or its subfolders.</summary>
internal interface IAddonFileFinder
{
    /// <summary>
    /// Opens every addon file of <paramref name="modules"/>, in their load order, without resolving its types, so an addon
    /// for a mod that isn't installed is skipped quietly. A file that can't be opened, or a bin folder that can't be
    /// searched, is returned as skipped with the reason.
    /// </summary>
    AddonFileSearchResult FindAddonFiles(List<(string Id, string Folder)> modules);
}

/// <inheritdoc cref="IAddonFileFinder"/>
internal class AddonFileFinder : IAddonFileFinder
{
    internal const string AddonFilePattern = "*.CoopAddon.dll";

    private static readonly ILogger Logger = LogManager.GetLogger<AddonFileFinder>();

    private readonly string platformFolder;
    private readonly IOptionalAssemblyLoader assemblyLoader;

    // Win64_Shipping_Client on the game and the dedicated server's own folder on the server, taken from where co-op itself loaded.
    public AddonFileFinder()
        : this(Path.GetFileName(Path.GetDirectoryName(typeof(AddonFileFinder).Assembly.Location)), new OptionalAssemblyLoader())
    {
    }

    public AddonFileFinder(string platformFolder, IOptionalAssemblyLoader assemblyLoader)
    {
        this.platformFolder = platformFolder;
        this.assemblyLoader = assemblyLoader;
    }

    /// <inheritdoc/>
    public AddonFileSearchResult FindAddonFiles(List<(string Id, string Folder)> modules)
    {
        var addonFiles = new List<AddonFile>();
        var skipped = new List<SkippedAddon>();

        for (int loadOrder = 0; loadOrder < modules.Count; loadOrder++)
        {
            var (moduleId, moduleFolder) = modules[loadOrder];
            if (!TryFindFiles(Path.Combine(moduleFolder, "bin", platformFolder), skipped, out string[] files)) continue;

            foreach (string file in files)
            {
                var addonFile = OpenAddonFile(file, moduleId, loadOrder, skipped);
                if (addonFile != null) addonFiles.Add(addonFile);
            }
        }

        return new AddonFileSearchResult(addonFiles, skipped);
    }

    // False when the module has no bin folder, or when it can't be searched, which is added to skipped.
    private static bool TryFindFiles(string binFolder, List<SkippedAddon> skipped, out string[] files)
    {
        files = Array.Empty<string>();
        if (!Directory.Exists(binFolder)) return false;

        try
        {
            // Subfolders let a module group its addons.
            files = Directory.GetFiles(binFolder, AddonFilePattern, SearchOption.AllDirectories);
            return true;
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            Logger.Warning("Could not search {Folder} for coop addons: {Reason}", binFolder, e.Message);
            skipped.Add(new SkippedAddon(binFolder, $"could not search it for coop addons, {e.Message}"));
            return false;
        }
    }

    // Null, with the reason added to skipped, when the file can't be opened or its CoopAddonFor attribute can't be read.
    private AddonFile OpenAddonFile(string file, string moduleId, int loadOrder, List<SkippedAddon> skipped)
    {
        if (!assemblyLoader.TryOpen(file, out var assembly, out string failure)
            || !assemblyLoader.TryGetAttribute<CoopAddonForAttribute>(assembly, out var addonFor, out failure))
        {
            skipped.Add(new SkippedAddon(Path.GetFileName(file), failure));
            return null;
        }

        // An assembly name loads once, so a second file with the same name runs as the first one's build.
        if (!string.Equals(Path.GetFullPath(assembly.Location), Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase))
            Logger.Information("{File} has the same assembly name as {LoadedFile}, so it runs as that build", file, assembly.Location);

        return new AddonFile(file, assembly, moduleId, addonFor?.ModuleId ?? moduleId, loadOrder);
    }
}

/// <summary>The addon files <see cref="IAddonFileFinder"/> opened, in module load order, and the ones it skipped.</summary>
internal sealed record AddonFileSearchResult(IReadOnlyList<AddonFile> Files, IReadOnlyList<SkippedAddon> Skipped);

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
