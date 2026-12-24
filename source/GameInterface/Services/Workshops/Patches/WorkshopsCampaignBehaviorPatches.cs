using Common;
using Common.Messaging;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.Settlements;
using GameInterface.Services.Workshops.Interfaces;
using GameInterface.Services.Workshops.Messages;
using HarmonyLib;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Workshops;
using TaleWorlds.Core;

namespace GameInterface.Services.Workshops.Patches;

[HarmonyPatch(typeof(WorkshopsCampaignBehavior))]
internal class WorkshopsCampaignBehaviorPatches
{
    [HarmonyPatch(nameof(WorkshopsCampaignBehavior.RegisterEvents))]
    [HarmonyPrefix]
    static bool RegisterEventsPrefix(ref WorkshopsCampaignBehavior __instance)
    {
        // Only want to allow this event on the client
        // OnAfterSessionLaunched initialises game menu options related to managing workshops
        if (ModInformation.IsClient)
        {
            CampaignEvents.OnAfterSessionLaunchedEvent.AddNonSerializedListener(__instance, new Action<CampaignGameStarter>(__instance.OnAfterSessionLaunched));
            return false;
        }

        return true;
    }

    [HarmonyPatch("warehouse_manage_on_condition")]
    [HarmonyPrefix]
    public static bool WarehouseManageConditionPrefix(MenuCallbackArgs args, ref bool __result)
    {
        args.optionLeaveType = GameMenuOption.LeaveType.Warehouse;
        __result = ContainerProvider.TryResolve<ISettlementMenuAccess>(out var access) &&
            access.TryGetWarehouseOwner(Hero.MainHero, Settlement.CurrentSettlement, out _);
        return false;
    }

    // Replace static properties to handle any player hero generically
    // Also has calls to manage warehouse rosters in the CoopSession and updating for clients
    [HarmonyPatch(nameof(WorkshopsCampaignBehavior.OnWorkshopOwnerChanged))]
    [HarmonyPrefix]
    public static bool OnWorkshopOwnerChangedPrefix(ref WorkshopsCampaignBehavior __instance, Workshop workshop, Hero oldOwner)
    {
        var message = new WorkshopOwnerChanged(workshop, oldOwner);
        MessageBroker.Instance.Publish(__instance, message);

        return false;
    }

    [HarmonyPatch(nameof(WorkshopsCampaignBehavior.OnWorkshopTypeChanged))]
    [HarmonyPrefix]
    public static bool OnWorkshopTypeChangedPrefix(ref WorkshopsCampaignBehavior __instance, Workshop workshop)
    {
        if (workshop.Owner.IsPlayerHero())
        {
            __instance.RemoveWorkshopData(workshop);
            __instance.AddNewWorkshopData(workshop);
        }

        return false;
    }

    [HarmonyPatch(nameof(WorkshopsCampaignBehavior.ProduceAnOutputToWarehouse))]
    [HarmonyPrefix]
    public static bool ProduceAnOutputToWarehousePrefix(ref WorkshopsCampaignBehavior __instance, EquipmentElement outputItem, Workshop workshop)
    {
        var message = new OutputProducedToWarehouse(workshop, outputItem);
        MessageBroker.Instance.Publish(__instance, message);

        // Can't manage data in server's warehouse roster. Need to manage with CoopSession for all players
        return false;
    }

    [HarmonyPatch(nameof(WorkshopsCampaignBehavior.ConsumeInputFromWarehouse))]
    [HarmonyPrefix]
    public static bool ConsumeInputFromWarehousePrefix(ref WorkshopsCampaignBehavior __instance, ItemCategory productionInput, int inputCount, Workshop workshop)
    {
        var message = new InputConsumedFromWarehouse(workshop, productionInput, inputCount);
        MessageBroker.Instance.Publish(__instance, message);

        // Can't manage data in server's warehouse roster. Need to manage with CoopSession for all players
        return false;
    }

    [HarmonyPatch(nameof(WorkshopsCampaignBehavior.TickOneProductionCycleForPlayerWorkshop))]
    [HarmonyPrefix]
    public static bool TickOneProductionCycleForPlayerWorkshopPrefix(ref WorkshopsCampaignBehavior __instance, ref bool __result, WorkshopType.Production production, Workshop workshop, bool effectCapital)
    {
        // Entirely manage this function in WorkshopsCampaignBehaviorInterface instead, called from RunTownWorkshopInternal
        __result = false;
        return false;
    }

    // Possibly replace with transpiler for replacing the one line Hero.MainHero with IsPlayerHero()
    [HarmonyPatch(nameof(WorkshopsCampaignBehavior.RunTownWorkshop))]
    [HarmonyPrefix]
    public static bool RunTownWorkshopPrefix(ref WorkshopsCampaignBehavior __instance, Town townComponent, Workshop workshop)
    {
        var message = new TownWorkshopRun(townComponent, workshop);
        MessageBroker.Instance.Publish(__instance, message);

        return false;
    }

    [HarmonyPatch(nameof(WorkshopsCampaignBehavior.HandleDailyExpense))]
    [HarmonyPrefix]
    public static bool HandleDailyExpensePrefix(WorkshopsCampaignBehavior __instance, Workshop shop)
    {
        if (!shop.WorkshopType.IsHidden)
        {
            if (!shop.Owner.IsPlayerHero())
            {
                __instance.HandleNotableWorkshopExpense(shop);
                return false;
            }
            __instance.HandlePlayerWorkshopExpense(shop);
        }

        return false;
    }

    [HarmonyPatch(nameof(WorkshopsCampaignBehavior.TransferPlayerWorkshopsIfNeeded))]
    [HarmonyPrefix]
    public static bool TransferPlayerWorkshopsIfNeededPrefix(WorkshopsCampaignBehavior __instance)
    {
        if (!ContainerProvider.TryResolve<IWorkshopsCampaignBehaviorInterface>(out var workshopsCampaignBehaviorInterface)) return false;

        workshopsCampaignBehaviorInterface.TransferPlayerWorkshopsIfNeeded(__instance);

        return false;
    }
}