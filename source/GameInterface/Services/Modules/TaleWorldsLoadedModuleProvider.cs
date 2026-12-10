using Common.Logging;
using Serilog;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TaleWorlds.Library;
using TaleWorlds.ModuleManager;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.Modules;

/// <summary>
/// Lists the active modules for <see cref="IModPatchInventory"/>, with where the game looks for each module's DLLs.
/// </summary>
public interface ILoadedModuleProvider
{
    IReadOnlyList<LoadedModule> GetLoadedModules();
}

/// <inheritdoc cref="ILoadedModuleProvider"/>
public class TaleWorldsLoadedModuleProvider : ILoadedModuleProvider
{
    private static readonly ILogger Logger = LogManager.GetLogger<TaleWorldsLoadedModuleProvider>();

    public IReadOnlyList<LoadedModule> GetLoadedModules()
    {
        var modules = new List<LoadedModule>();
        foreach (var module in ModuleHelper.GetActiveModules())
        {
            var binFolder = Path.Combine(module.FolderPath, "bin", TaleWorlds.Library.Common.ConfigName);
            // The game's Module.LoadSubModules skips submodules this process can't load, such as server only ones.
            var declaredDlls = module.SubModules
                .Where(subModule => Module.CurrentModule.CheckIfSubmoduleCanBeLoadable(subModule))
                .SelectMany(subModule => subModule.Assemblies.Append(subModule.DLLName));
            var gameBinDllPaths = GameBinFallbackPaths(binFolder, declaredDlls, ManagedDllFolder.Name, File.Exists);
            modules.Add(new LoadedModule(module.Id, module.Version.ToString(), module.FolderPath, gameBinDllPaths));
        }
        return modules;
    }

    /// <summary>Where Module.LoadSubModules takes each declared DLL the module's own bin folder lacks.</summary>
    internal static List<string> GameBinFallbackPaths(
        string moduleBinFolder, IEnumerable<string> declaredNames, string managedDllFolder, Func<string, bool> fileExists)
    {
        var paths = new List<string>();
        // The game keeps loading past a blank or malformed declaration, so skip it rather than fail the whole report.
        foreach (var name in declaredNames.Where(name => !string.IsNullOrWhiteSpace(name)))
        {
            try
            {
                if (!fileExists(Path.Combine(moduleBinFolder, name))) paths.Add(Path.GetFullPath(managedDllFolder + name));
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException)
            {
                Logger.Warning("Skipped the declared DLL {Name} in {Folder}: {Reason}", name, moduleBinFolder, e.Message);
            }
        }
        return paths;
    }
}
