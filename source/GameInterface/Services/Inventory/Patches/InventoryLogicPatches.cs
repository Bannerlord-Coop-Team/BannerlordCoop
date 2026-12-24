using Common.Logging;
using GameInterface.Services.Inventory.Interfaces;
using Common.Messaging;
using Common.Util;
using GameInterface.Services.Inventory.Messages;
using GameInterface.Services.Villages;
using Helpers;
using TaleWorlds.Library;
using HarmonyLib;
using Serilog;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem.Inventory;
using TaleWorlds.Core;

namespace GameInterface.Services.Inventory.Patches;

[HarmonyPatch(typeof(InventoryLogic))]
internal class InventoryLogicPatches
{
    private static readonly ILogger logger = LogManager.GetLogger<InventoryLogicPatches>();

    [HarmonyPatch(nameof(InventoryLogic.InitializeRosters))]
    [HarmonyPostfix]
    static void InitializeRostersPostfix(InventoryLogic __instance)
    {
        if (ContainerProvider.TryResolve<IInventoryScreenRosterRefresher>(out var inventory))
            inventory.CaptureInventoryBaseline(__instance);
    }

    [HarmonyPatch(nameof(InventoryLogic.OtherSideCurrentWeight), MethodType.Getter)]
    [HarmonyPrefix]
    static bool WarehouseWeightPrefix(InventoryLogic __instance, ref int __result)
    {
        if (__instance._inventoryMode != InventoryScreenHelper.InventoryMode.Warehouse) return true;

        float weight = 0;
        foreach (var item in __instance._rosters[0]) weight += item.GetRosterElementWeight();
        __result = MathF.Ceiling(weight);
        return false;
    }

    [HarmonyPatch(nameof(InventoryLogic.DoneLogic))]
    [HarmonyPrefix]
    static bool DoneLogicPrefix(InventoryLogic __instance, ref bool __result)
    {
        if (__instance.IsPreviewingItem)
        {
            __result = false;
            return false;
        }

        if (__instance.InventoryListener != null && __instance.IsTrading && __instance.OwnerCharacter.HeroObject.Gold - __instance.TotalAmount < 0)
        {
            MBInformationManager.AddQuickInformation(GameTexts.FindText("str_warning_you_dont_have_enough_money", null), 0, null, null, "");
            __result = false;
            return false;
        }

        if (__instance._playerAcceptsTraderOffer)
        {
            __instance._playerAcceptsTraderOffer = false;
            if (__instance.InventoryListener != null)
            {
                int gold = __instance.InventoryListener.GetGold();
                __instance.TransactionDebt = -gold;
            }
        }

        if (!ContainerProvider.TryResolve<IInventoryScreenRosterRefresher>(out var screenInventory))
        {
            logger.Error("Unable to resolve inventory services while closing the inventory screen.");
            __result = false;
            return false;
        }

        // Send rosters and equipment slots to server to manage
        ForceTransferScreenTracker.TryClaimForceTransferId(__instance._rosters[0], out var forceTransferId);
        var message = new TradeAttempted(
            __instance._rosters[0],
            __instance._rosters[1],
            __instance.IsTrading,
            __instance.CanGainXpFromDiscarding,
            __instance._inventoryMode,
            __instance.OwnerParty.LeaderHero,
            __instance.InitialEquipmentCharacter,
            __instance.TotalAmount,
            __instance.InventoryListener.GetGold(),
            __instance.OwnerParty,
            __instance._inventoryMode == InventoryScreenHelper.InventoryMode.Warehouse ? null : __instance.CurrentMobileParty,
            __instance.CurrentSettlementComponent,
            __instance.GetBoughtItems(),
            __instance.GetSoldItems(),
            forceTransferId,
            screenInventory.GetInventoryBaseline(__instance)
        );

        MessageBroker.Instance.Publish(__instance, message);

        // Reset rosters so they are set on the server side
        using (new AllowedThread())
        {
            screenInventory.RestoreInventoryBackup(__instance);
            __instance.Reset(true);
        }

        __result = true;
        return false;
    }
}
