#if DEBUG
using Coop.Api.Commands;
using System.Linq;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Services.ObjectManager;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;

namespace GameInterface.Services.Inventory.Commands;

public sealed class InventoryFoodTickCommand : ICoopCommand
{
    public string Prefix => "coop.debug.inventory";
    public string Name => "food_tick";
    public string Description => "Tick player party food.";
    public CoopCommandSide Side => CoopCommandSide.Server;
    public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
    {
        new ExpectedArgs("party_id", "Registered player party id."),
    };

    private static CoopCommandResult Failed(string output) =>
        new CoopCommandResult(false, output, "command_failed");

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (!ContainerProvider.TryResolve<IObjectManager>(out var objects)) return Failed("Object manager unavailable.");
        if (!objects.TryGetObject<MobileParty>(args[0], out var party)) return Failed("Player party not found.");
        if (!party.IsPlayerParty()) return Failed("A player party is required.");
        if (!objects.TryGetId(party, out var partyId)) return Failed("Player party is unregistered.");
        int before = party.ItemRoster.TotalFood;
        var behavior = Campaign.Current?.GetCampaignBehavior<FoodConsumptionBehavior>();
        if (behavior == null || before <= 0 || party.FoodChange >= 0)
            return Failed("The party must have food and a negative daily food change.");
        int ticks = 0;
        while (party.ItemRoster.TotalFood == before && ticks++ < 32)
            behavior.PartyConsumeFood(party, false);
        if (party.ItemRoster.TotalFood >= before) return Failed("The production food action did not consume food.");
        return new CoopCommandResult(true,
            $"FOOD_UPKEEP action=tick party={partyId} before={before} food={party.ItemRoster.TotalFood} dailyChange={party.FoodChange} " +
            $"items={string.Join(",", party.ItemRoster.Select(item => $"{item.EquipmentElement.Item.StringId}:{item.EquipmentElement.ItemModifier?.StringId}:{item.Amount}"))} " +
            $"weapon0={party.LeaderHero?.BattleEquipment[EquipmentIndex.Weapon0].Item?.StringId ?? "empty"}");
    }
}
#endif
