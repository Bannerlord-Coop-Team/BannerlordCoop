using Common.Logging;
using GameInterface.AutoSync;
using HarmonyLib;
using Serilog;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;

namespace GameInterface.Services.Modules;

/// <summary>
/// Lists the loaded modules with the assemblies loaded from each, and every patch in Harmony's patch registry with the module
/// that ships it (reverse patches are not in the registry), so a mod that patches a method Coop also patches can be found from the running game.
/// </summary>
public interface IModPatchInventory
{
    ModPatchReport Build(IReadOnlyList<LoadedModule> modules);
}

/// <inheritdoc cref="IModPatchInventory"/>
public class ModPatchInventory : IModPatchInventory
{
    private static readonly ILogger Logger = LogManager.GetLogger<ModPatchInventory>();

    // Linux dedicated servers can sit on a case sensitive file system.
    private static readonly StringComparison PathComparison =
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public ModPatchReport Build(IReadOnlyList<LoadedModule> modules)
    {
        var folders = modules.Select(module => (module.Id, Folder: AsFolder(module.FolderPath))).ToList();

        string ModuleOf(Assembly assembly)
        {
            // AutoSync compiles Coop's sync patches at runtime into an assembly with no file.
            var source = assembly == AutoSyncPatcher.Assembly ? typeof(ModPatchInventory).Assembly : assembly;
            if (source.IsDynamic || string.IsNullOrEmpty(source.Location)) return null;
            var location = Path.GetFullPath(source.Location);
            var byFolder = folders.FirstOrDefault(folder => location.StartsWith(folder.Folder, PathComparison)).Id;
            if (byFolder != null) return byFolder;

            // The game loads a submodule DLL from its own bin folder when the module's bin lacks it, so fall back to the
            // one module whose declared fallback path is this file. Two modules declaring it leaves the assembly unattributed.
            var declaring = modules
                .Where(module => module.GameBinDllPaths.Any(path => string.Equals(path, location, PathComparison)))
                .Take(2)
                .ToList();
            return declaring.Count == 1 ? declaring[0].Id : null;
        }

        IEnumerable<PatchEntry> Entries(string kind, IEnumerable<Patch> patches) => patches.Select(patch =>
        {
            var assembly = patch.PatchMethod.Module.Assembly;
            return new PatchEntry
            {
                Kind = kind,
                Module = ModuleOf(assembly),
                Assembly = assembly.GetName().Name,
                Owner = patch.owner,
                Priority = patch.priority,
                Method = patch.PatchMethod.FullDescription(),
            };
        });

        var report = new ModPatchReport();
        var byModule = AppDomain.CurrentDomain.GetAssemblies().ToLookup(ModuleOf, assembly => assembly.GetName());
        report.Modules.AddRange(modules.Select(module => new ModuleEntry
        {
            Id = module.Id,
            Version = module.Version,
            Assemblies = byModule[module.Id]
                .Select(name => $"{name.Name} {name.Version}")
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToList(),
        }));

        // Coop is whichever module this assembly was loaded from, so a renamed module folder is still found.
        var coop = ModuleOf(typeof(ModPatchInventory).Assembly);
        foreach (var method in Harmony.GetAllPatchedMethods().ToList())
        {
            var info = Harmony.GetPatchInfo(method);
            if (info == null) continue;

            var patches = Entries("Prefix", info.Prefixes)
                .Concat(Entries("Postfix", info.Postfixes))
                .Concat(Entries("Transpiler", info.Transpilers))
                .Concat(Entries("Finalizer", info.Finalizers))
                .Concat(Entries("InnerPrefix", info.InnerPrefixes))
                .Concat(Entries("InnerPostfix", info.InnerPostfixes))
                .ToList();
            // Harmony keeps a method's entry after its last patch is removed.
            if (patches.Count == 0) continue;

            report.PatchedMethods.Add(new PatchedMethodEntry
            {
                Method = method.FullDescription(),
                Patches = patches,
                SharedWithCoop = IsSharedWithCoop(coop, patches),
            });
        }

        report.PatchedMethods.Sort((left, right) => string.CompareOrdinal(left.Method, right.Method));
        return report;
    }

    /// <summary>
    /// The game bin paths a module's declared DLLs load from, built the way the game's Module.LoadSubModules does: a DLL is
    /// taken from the module's own bin folder when it is there, and from managedDllFolder + name otherwise.
    /// </summary>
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

    // A patch from outside every module folder, such as a byte loaded assembly, names no second module.
    internal static bool IsSharedWithCoop(string coop, IReadOnlyCollection<PatchEntry> patches) =>
        coop != null && patches.Any(patch => patch.Module == coop) &&
        patches.Any(patch => patch.Module != null && patch.Module != coop);

    // The separator stops Modules\Coop from also matching Modules\CoopSomething.
    private static string AsFolder(string path) =>
        Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
}

/// <summary>A loaded module as the game lists it.</summary>
public class LoadedModule
{
    public LoadedModule(string id, string version, string folderPath, IReadOnlyCollection<string> gameBinDllPaths)
    {
        Id = id;
        Version = version;
        FolderPath = folderPath;
        GameBinDllPaths = gameBinDllPaths;
    }

    public string Id { get; }
    public string Version { get; }
    public string FolderPath { get; }

    /// <summary>
    /// Where the game looks in its own bin folder for each DLL and assembly the module's SubModule.xml declares, used when the
    /// module's bin folder lacks the file.
    /// </summary>
    public IReadOnlyCollection<string> GameBinDllPaths { get; }
}

/// <summary>What <see cref="IModPatchInventory"/> found: the loaded modules and every patched method.</summary>
public class ModPatchReport
{
    public List<ModuleEntry> Modules { get; } = new List<ModuleEntry>();
    public List<PatchedMethodEntry> PatchedMethods { get; } = new List<PatchedMethodEntry>();
}

/// <summary>A loaded module and the assemblies attributed to it, as "name version".</summary>
public class ModuleEntry
{
    public string Id { get; set; }
    public string Version { get; set; }
    public List<string> Assemblies { get; set; }
}

/// <summary>A patched method, its patches, and whether Coop and another module both patch it.</summary>
public class PatchedMethodEntry
{
    public string Method { get; set; }
    public bool SharedWithCoop { get; set; }
    public List<PatchEntry> Patches { get; set; }
}

/// <summary>One Harmony patch; Module is null when no single module can be found as its owner.</summary>
public class PatchEntry
{
    public string Kind { get; set; }
    public string Module { get; set; }
    public string Assembly { get; set; }
    public string Owner { get; set; }
    public int Priority { get; set; }
    public string Method { get; set; }
}
