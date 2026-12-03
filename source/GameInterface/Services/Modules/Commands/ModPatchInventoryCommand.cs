using Common;
using Common.Commands;
using Common.Logging;
using Newtonsoft.Json;
using System;
using System.IO;
using System.Linq;
using TaleWorlds.ModuleManager;

namespace GameInterface.Services.Modules.Commands;

/// <summary>
/// Writes the loaded modules and every Harmony patch, with the module that ships it, to a JSON file next to this process's Coop log.
/// </summary>
public sealed class ModPatchInventoryCommand : ICoopCommand
{
    private readonly IModPatchInventory inventory;
    private readonly ICoopLogFile logFile;

    public ModPatchInventoryCommand(IModPatchInventory inventory, ICoopLogFile logFile)
    {
        this.inventory = inventory;
        this.logFile = logFile;
    }

    public string Prefix => "coop.debug.modules";
    public string Name => "patch_inventory";
    public string Description => "Writes the loaded modules and every Harmony patch, with the module that ships it, to a JSON file next to the Coop log.";
    public CoopCommandSide Side => CoopCommandSide.Both;
    public IExpectedArgs[] ExpectedArgs { get; } = Array.Empty<IExpectedArgs>();

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        var modules = ModuleHelper.GetActiveModules()
            .Select(module => new LoadedModule(module.Id, module.Version.ToString(), module.FolderPath))
            .ToList();
        var report = inventory.Build(modules);

        // Named after this process's own log, so two clients on one install don't overwrite each other's report.
        var log = logFile.Path ?? Path.GetFullPath($"Coop_{(ModInformation.IsServer ? "server" : "client")}.log");
        var path = Path.ChangeExtension(log, null) + "_mod_patches.json";
        try
        {
            File.WriteAllText(path, JsonConvert.SerializeObject(report, Formatting.Indented));
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return new CoopCommandResult(false, $"Could not write {path}: {e.Message}", "command_failed");
        }

        var shared = report.PatchedMethods.Count(method => method.SharedWithCoop);
        return new CoopCommandResult(true,
            $"Wrote {report.Modules.Count} modules and {report.PatchedMethods.Count} patched methods " +
            $"({shared} patched by Coop and another module) to {path}");
    }
}
