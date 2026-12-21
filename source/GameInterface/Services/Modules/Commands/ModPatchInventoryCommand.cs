using Coop.Api.Commands;
using Common.Logging;
using Newtonsoft.Json;
using System;
using System.IO;
using System.Linq;

namespace GameInterface.Services.Modules.Commands;

/// <summary>Writes the <see cref="IModPatchInventory"/> report to a JSON file next to this process's Coop log.</summary>
public sealed class ModPatchInventoryCommand : ICoopCommand
{
    private readonly IModPatchInventory inventory;
    private readonly ILoadedModuleProvider moduleProvider;
    private readonly ICoopLogFile logFile;

    public ModPatchInventoryCommand(IModPatchInventory inventory, ILoadedModuleProvider moduleProvider, ICoopLogFile logFile)
    {
        this.inventory = inventory;
        this.moduleProvider = moduleProvider;
        this.logFile = logFile;
    }

    public string Prefix => "coop.debug.modules";
    public string Name => "patch_inventory";
    public string Description => "Writes the loaded modules and every patch in Harmony's patch registry, with the module that ships it, to a JSON file next to the Coop log. Reverse patches are not listed.";
    public CoopCommandSide Side => CoopCommandSide.Both;
    public IExpectedArgs[] ExpectedArgs { get; } = Array.Empty<IExpectedArgs>();

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        // A dedicated server whose log setup failed has no log path, and the report would land in its working folder.
        if (string.IsNullOrEmpty(logFile.Path))
            return new CoopCommandResult(false, "No Coop log file is open, so there is no folder to write the report to.");

        var report = inventory.Build(moduleProvider.GetLoadedModules());

        // Named after this process's own log, so two clients on one install don't overwrite each other's report.
        var path = Path.ChangeExtension(logFile.Path, null) + "_mod_patches.json";
        File.WriteAllText(path, JsonConvert.SerializeObject(report, Formatting.Indented));

        var shared = report.PatchedMethods.Count(method => method.SharedWithCoop);
        return new CoopCommandResult(true,
            $"Wrote {report.Modules.Count} modules and {report.PatchedMethods.Count} patched methods " +
            $"({shared} patched by Coop and another module) to {path}");
    }
}
