using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Util;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Smithing.Interfaces;
using GameInterface.Services.Smithing.Messages;
using GameInterface.Services.Smithing.Patches;
using Serilog;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.ViewModelCollection.WeaponCrafting.Smelting;
using TaleWorlds.CampaignSystem.ViewModelCollection.WeaponCrafting.WeaponDesign.Order;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace GameInterface.Services.Smithing.Handlers;

internal class SmithingVMsHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<SmithingVMsHandler>();

    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;
    private readonly ISmithingVMsProvider smithingVMsProvider;

    public SmithingVMsHandler(
        IMessageBroker messageBroker,
        IObjectManager objectManager,
        ISmithingVMsProvider smithingVMsProvider)
    {
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;
        this.smithingVMsProvider = smithingVMsProvider;

        messageBroker.Subscribe<CraftingVMCreated>(Handle_CraftingVMCreated);

        messageBroker.Subscribe<CraftingVMFinalized>(Handle_CraftingVMFinalized);
        messageBroker.Subscribe<RefreshWeaponDesignVM>(Handle_RefreshWeaponDesignVM);
        messageBroker.Subscribe<NetworkRefreshSmelting>(Handle_NetworkRefreshSmelting);
        messageBroker.Subscribe<NetworkRefreshRefinement>(Handle_NetworkRefreshRefinement);
        messageBroker.Subscribe<RefreshCraftingVM>(Handle_RefreshCraftingVM);

        messageBroker.Subscribe<CreateCraftingResultPopup>(Handle_CreateCraftingResultPopup);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<CraftingVMCreated>(Handle_CraftingVMCreated);

        messageBroker.Unsubscribe<CraftingVMFinalized>(Handle_CraftingVMFinalized);
        messageBroker.Unsubscribe<RefreshWeaponDesignVM>(Handle_RefreshWeaponDesignVM);
        messageBroker.Unsubscribe<NetworkRefreshSmelting>(Handle_NetworkRefreshSmelting);
        messageBroker.Unsubscribe<NetworkRefreshRefinement>(Handle_NetworkRefreshRefinement);
        messageBroker.Unsubscribe<RefreshCraftingVM>(Handle_RefreshCraftingVM);

        messageBroker.Unsubscribe<CreateCraftingResultPopup>(Handle_CreateCraftingResultPopup);
    }

    private void Handle_CraftingVMCreated(MessagePayload<CraftingVMCreated> obj)
    {
        smithingVMsProvider.SetCurrentCraftingVM(obj.What.CraftingVM);
    }

    private void Handle_CraftingVMFinalized(MessagePayload<CraftingVMFinalized> obj)
    {
        smithingVMsProvider.ClearCurrentCraftingVM(obj.What.CraftingVM);
    }

    private void Handle_RefreshWeaponDesignVM(MessagePayload<RefreshWeaponDesignVM> obj)
    {
        RefreshWeaponDesignVM(obj.What.Town);
    }

    private void Handle_NetworkRefreshSmelting(MessagePayload<NetworkRefreshSmelting> obj)
    {
        GameThread.RunSafe(() =>
        {
            var currentSmeltingVM = smithingVMsProvider.GetCurrentSmeltingVM();

            currentSmeltingVM?.RefreshValues();
            currentSmeltingVM?.RefreshList();

            if (currentSmeltingVM?.CurrentSelectedItem != null)
            {
                int num = (int)(currentSmeltingVM?.SmeltableItemList.FindIndex((SmeltingItemVM i) => i.EquipmentElement.Item == currentSmeltingVM?.CurrentSelectedItem.EquipmentElement.Item));
                SmeltingItemVM newItem = (num != -1) ? currentSmeltingVM?.SmeltableItemList[num] : currentSmeltingVM?.SmeltableItemList.FirstOrDefault<SmeltingItemVM>();
                currentSmeltingVM?.OnItemSelection(newItem);
            }

            RefreshCraftingVM();
        });
    }

    private void Handle_NetworkRefreshRefinement(MessagePayload<NetworkRefreshRefinement> obj)
    {
        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObjectWithLogging(obj.What.CraftingHeroId, out Hero craftingHero)) return;

            var currentRefinementVM = smithingVMsProvider.GetCurrentRefinementVM();
            var currentCraftingVM = smithingVMsProvider.GetCurrentCraftingVM();

            currentRefinementVM?.RefreshRefinementActionsList(craftingHero);
            currentCraftingVM?.OnRefinementSelectionChange();

            RefreshCraftingVM();
        });
    }

    private void Handle_RefreshCraftingVM(MessagePayload<RefreshCraftingVM> obj)
    {
        GameThread.RunSafe(() =>
        {
            RefreshCraftingVM();
        });
    }

    // Updates crafting state and presents results only for the active window's pending request.
    private void Handle_CreateCraftingResultPopup(MessagePayload<CreateCraftingResultPopup> obj)
    {
        GameThread.RunSafe(() =>
        {
            var currentWeaponDesignVM = smithingVMsProvider.GetCurrentWeaponDesignVM();
            var currentCraftingVM = smithingVMsProvider.GetCurrentCraftingVM();
            if (currentWeaponDesignVM == null || currentCraftingVM == null) return;
            if (!CreateCraftedWeaponInternalPatch.ClearPendingCraftedItem(currentWeaponDesignVM, obj.What.ClientRequestId)) return;

            if (obj.What.Success)
            {
                if (GameStateManager.Current.ActiveState is not CraftingState craftingState) return;

                craftingState.CraftingLogic._craftedItemObject = obj.What.CraftedItem;

                currentWeaponDesignVM.CraftedItemObject = obj.What.CraftedItem;
                currentWeaponDesignVM.IsInFinalCraftingStage = true;
                var activeCraftingOrder = currentWeaponDesignVM.ActiveCraftingOrder;
                var isInOrderMode = currentWeaponDesignVM.IsInOrderMode;

                try
                {
                    currentWeaponDesignVM.ActiveCraftingOrder = currentWeaponDesignVM.CraftingOrderPopup.CraftingOrders.FirstOrDefault(x => x.CraftingOrder == obj.What.CraftingOrder);
                    currentWeaponDesignVM.IsInOrderMode = obj.What.CraftingOrder != null;

                    currentWeaponDesignVM.CreateCraftingResultPopup();
                }
                finally
                {
                    currentWeaponDesignVM.ActiveCraftingOrder = activeCraftingOrder;
                    currentWeaponDesignVM.IsInOrderMode = isInOrderMode;
                }
                
                currentCraftingVM._onWeaponCrafted?.Invoke();
            }
            else
            {
                RefreshCraftingVM();
            }
        });
    }

    private void RefreshCraftingVM()
    {
        var currentCraftingVM = smithingVMsProvider.GetCurrentCraftingVM();

        currentCraftingVM?.RefreshValues();
        currentCraftingVM?.UpdateAll();
    }

    private void RefreshWeaponDesignVM(Town town)
    {
        GameThread.RunSafe(() =>
        {
            // Read on the game thread, otherwise a screen closed before this runs still gets refreshed
            var currentCraftingVM = smithingVMsProvider.GetCurrentCraftingVM();
            var currentWeaponDesignVM = smithingVMsProvider.GetCurrentWeaponDesignVM();

            if (Settlement.CurrentSettlement?.Town != town || currentCraftingVM == null || currentCraftingVM.IsInCraftingMode == false) return;

            using (new AllowedThread())
            {
                currentWeaponDesignVM?.CraftingOrderPopup?.RefreshOrders();
                if (currentWeaponDesignVM?.IsInFinalCraftingStage == true) return;

                if (!(bool)(currentWeaponDesignVM?.IsInOrderMode))
                {
                    currentWeaponDesignVM?.RefreshValues();
                    return;
                }

                // Keep the player on the order they picked. Selecting a different order switches the crafting template
                var craftingOrders = currentWeaponDesignVM?.CraftingOrderPopup?.CraftingOrders;
                var activeOrder = currentWeaponDesignVM?.ActiveCraftingOrder?.CraftingOrder;

                if (activeOrder != null && craftingOrders?.Any(x => x.CraftingOrder == activeOrder && x.IsEnabled) == true)
                {
                    // Current order survived change, don't change current selection
                    currentWeaponDesignVM?.RefreshValues();
                    return;
                }

                // Unavoidable switch because the order is no longer available
                CraftingOrderItemVM craftingOrderItemVM = craftingOrders?.FirstOrDefault((CraftingOrderItemVM x) => x.IsEnabled);
                if (craftingOrderItemVM != null)
                {
                    currentWeaponDesignVM?.CraftingOrderPopup?.SelectOrder(craftingOrderItemVM);
                }
                else
                {
                    currentWeaponDesignVM?.ExecuteOpenFreeBuildTab();
                }
            }
        });
    }
}
