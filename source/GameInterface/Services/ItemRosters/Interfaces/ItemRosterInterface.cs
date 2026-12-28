using Common.Logging;
using Common.Util;
using Helpers;
using Serilog;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;

namespace GameInterface.Services.ItemRosters.Interfaces;

public interface IItemRosterInterface : IGameAbstraction
{
    ItemRoster GetItemRosterFromData(ItemRosterElement[] itemRosterData);
    void OpenPartyLootScreen(MobileParty encounterParty, out bool partyHasItems, out ItemRosterElement[] itemRosterElements);
}

public class ItemRosterInterface : IItemRosterInterface
{
    private static readonly ILogger Logger = LogManager.GetLogger<ItemRosterInterface>();

    public ItemRoster GetItemRosterFromData(ItemRosterElement[] itemRosterData)
    {
        ItemRoster itemRoster = new();
        foreach (var element in itemRosterData ?? Array.Empty<ItemRosterElement>())
        {
            // Skip padding in caravan and villager loot before logging unresolved items.
            if (element.Amount == 0) continue;

            // An unresolved item would throw in OnRosterUpdated and abort the rest of the roster.
            if (element.EquipmentElement.Item == null)
            {
                Logger.Warning("Skipping unresolved item stack of {Amount}", element.Amount);
                continue;
            }

            itemRoster.Add(element);
        }

        return itemRoster;
    }

    public void OpenPartyLootScreen(MobileParty encounterParty, out bool partyHasItems, out ItemRosterElement[] itemRosterElements)
    {
        ItemRoster itemRoster = null;
        using (new AllowedThread())
        {
            itemRoster = new ItemRoster(encounterParty.ItemRoster);

            itemRosterElements = itemRoster._data;

            partyHasItems = false;
            for (int i = 0; i < itemRoster.Count; i++)
            {
                if (itemRoster.GetElementNumber(i) > 0)
                {
                    partyHasItems = true;
                    break;
                }
            }
            if (partyHasItems)
            {
                InventoryScreenHelper.OpenScreenAsLoot(new Dictionary<PartyBase, ItemRoster>
                {
                    { PartyBase.MainParty, itemRoster }
                });
            }
        }
    }
}
