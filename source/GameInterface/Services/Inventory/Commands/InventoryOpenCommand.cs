#if DEBUG
using Coop.Api.Commands;
using System;
using Helpers;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.Core;

namespace GameInterface.Services.Inventory.Commands;

public sealed class InventoryOpenCommand : ICoopCommand
{
    public string Prefix => "coop.debug.inventory";
    public string Name => "open";
    public string Description => "Open the owning client's inventory.";
    public CoopCommandSide Side => CoopCommandSide.Client;
    public IExpectedArgs[] ExpectedArgs { get; } = Array.Empty<IExpectedArgs>();

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        var active = GameStateManager.Current?.ActiveState as InventoryState;
        if (active != null) return new(false, "Inventory is already open.", "command_failed");
        InventoryScreenHelper.OpenScreenAsInventory();
        return new(true, "Inventory action completed.");
    }
}
#endif
