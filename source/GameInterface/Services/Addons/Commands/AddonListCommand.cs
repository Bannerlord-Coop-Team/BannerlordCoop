using Coop.Api.Commands;
using System;
using System.Collections.Generic;
using System.Linq;

namespace GameInterface.Services.Addons.Commands;

/// <summary>Lists the coop addons this side loaded and the ones it skipped with the reason, so finding why takes no log search.</summary>
public sealed class AddonListCommand : ICoopCommand
{
    private readonly ILoadedCoopAddons loadedAddons;

    public AddonListCommand(ILoadedCoopAddons loadedAddons)
    {
        this.loadedAddons = loadedAddons;
    }

    public string Prefix => "coop.addons";
    public string Name => "list";
    public string Description => "Lists the coop addons this side loaded, and the ones it skipped with the reason.";
    public CoopCommandSide Side => CoopCommandSide.Both;
    public IExpectedArgs[] ExpectedArgs { get; } = Array.Empty<IExpectedArgs>();

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        var lines = new List<string> { $"Loaded coop addons: {loadedAddons.Names.Count}" };
        lines.AddRange(loadedAddons.Names.Select(name => $"  {name}"));
        lines.Add($"Skipped coop addons: {loadedAddons.Skipped.Count}");
        lines.AddRange(loadedAddons.Skipped.Select(skip => $"  {skip.File}: {skip.Reason}"));

        return CoopCommandResult.Ok(string.Join(Environment.NewLine, lines));
    }
}
