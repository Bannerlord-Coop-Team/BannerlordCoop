#if DEBUG
using Common;
using Coop.Api.Commands;
using System.Linq;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Services.ObjectManager;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;

namespace GameInterface.Services.Inventory.Commands;

public sealed class InventoryFoodReadCommand : ICoopCommand
{
    public string Prefix => "coop.debug.inventory";
    public string Name => "food_read";
    public string Description => "Read player party food.";
    public CoopCommandSide Side => CoopCommandSide.Both;
    public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
    {
        new ExpectedArgs("party_id", "Registered player party id; required on the server.", isRequired: false),
    };

    private static CoopCommandResult Failed(string output) =>
        new CoopCommandResult(false, output, "command_failed");

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (!ContainerProvider.TryResolve<IObjectManager>(out var objects)) return Failed("Object manager unavailable.");
        MobileParty party;
        if (args.Count > 0)
        {
            if (!objects.TryGetObject<MobileParty>(args[0], out party)) return Failed("Player party not found.");
        }
        else
        {
            if (ModInformation.IsServer) return Failed("Supply the registered client party id on the server.");
            party = MobileParty.MainParty;
        }
        if (party == null || !party.IsPlayerParty()) return Failed("A player party is required.");
        if (!objects.TryGetId(party, out var partyId)) return Failed("Player party is unregistered.");
        int before = party.ItemRoster.TotalFood;
        var logic = ModInformation.IsClient && party == MobileParty.MainParty
            ? (GameStateManager.Current?.ActiveState as InventoryState)?.InventoryLogic : null;
        int backupFood = logic?._rostersBackup[1]?.TotalFood ?? -1;
        return new CoopCommandResult(true,
            $"FOOD_UPKEEP action=read party={partyId} before={before} food={party.ItemRoster.TotalFood} " +
            $"inventoryOpen={logic != null} backupFood={backupFood} dailyChange={party.FoodChange} " +
            $"items={string.Join(",", party.ItemRoster.Select(item => $"{item.EquipmentElement.Item.StringId}:{item.EquipmentElement.ItemModifier?.StringId}:{item.Amount}"))} " +
            $"leftItems={string.Join(",", logic?._rosters[0].Select(item => $"{item.EquipmentElement.Item.StringId}:{item.Amount}") ?? Enumerable.Empty<string>())} " +
            $"weapon0={party.LeaderHero?.BattleEquipment[EquipmentIndex.Weapon0].Item?.StringId ?? "empty"}");
    }
}
#endif
