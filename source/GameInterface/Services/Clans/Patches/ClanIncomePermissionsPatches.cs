using HarmonyLib;
using GameInterface.Services.Workshops;
using TaleWorlds.CampaignSystem;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement;
using TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement.ClanFinance;
using TaleWorlds.Core.ViewModelCollection.Selector;

namespace GameInterface.Services.Clans.Patches;

[HarmonyPatch]
internal static class ClanIncomePermissionsPatches
{
    public static IEnumerable<MethodBase> TargetMethods()
    {
        foreach (var method in new[]
        {
            nameof(ClanFinanceWorkshopItemVM.OnManageWorkshopDone),
            nameof(ClanFinanceWorkshopItemVM.ExecuteToggleWarehouseUsage)
        }) yield return AccessTools.Method(typeof(ClanFinanceWorkshopItemVM), method);

        yield return AccessTools.Method(typeof(ClanFinanceAlleyItemVM), nameof(ClanFinanceAlleyItemVM.ExecuteManageAlley));
        yield return AccessTools.Method(typeof(ClanFinanceAlleyItemVM), nameof(ClanFinanceAlleyItemVM.OnMemberSelection));
    }

    [HarmonyPrefix]
    public static bool ManageAssetPrefix(ClanFinanceIncomeItemBaseVM __instance)
    {
        if (__instance is ClanFinanceWorkshopItemVM workshop)
            return ContainerProvider.TryResolve<IWorkshopManagement>(out var management) &&
                management.CanManage(Hero.MainHero, workshop.Workshop);

        return CoopClanPermissions.CanManageClan(((ClanFinanceAlleyItemVM)__instance).Alley.Owner?.Clan);
    }
}

[HarmonyPatch]
internal static class ClanWorkshopManagementPatches
{
    [HarmonyPatch(typeof(ClanFinanceWorkshopItemVM), nameof(ClanFinanceWorkshopItemVM.OnStoreOutputInWarehousePercentageUpdated))]
    [HarmonyPrefix]
    private static bool UpdateWarehousePercentagePrefix(ClanFinanceWorkshopItemVM __instance,
        SelectorVM<WorkshopPercentageSelectorItemVM> selector)
    {
        if (__instance.Workshop.Owner == Hero.MainHero) return true;

        // Vanilla also reads daily warehouse changes from the viewer's personal warehouse.
        if (selector.SelectedItem != null &&
            ContainerProvider.TryResolve<IWorkshopManagement>(out var management) &&
            management.CanManage(Hero.MainHero, __instance.Workshop))
        {
            var workshop = __instance.Workshop;
            var warehouse = __instance._workshopWarehouseBehavior;
            float percentage = selector.SelectedItem.Percentage;
            if (warehouse.GetStockProductionInWarehouseRatio(workshop) != percentage)
                warehouse.SetStockProductionInWarehouseRatio(workshop, percentage);
        }

        return false;
    }

    [HarmonyPatch(typeof(ClanFinanceWorkshopItemVM), nameof(ClanFinanceWorkshopItemVM.ExecuteSellWorkshop))]
    [HarmonyPrefix]
    public static bool SellWorkshopPrefix(ClanFinanceWorkshopItemVM __instance)
        => CoopClanPermissions.CanManageClan(__instance.Workshop.Owner?.Clan);

    [HarmonyPatch(typeof(ClanFinanceWorkshopItemVM), nameof(ClanFinanceWorkshopItemVM.ExecuteManageWorkshop))]
    [HarmonyPrefix]
    private static bool OpenWorkshopManagementPrefix(ClanFinanceWorkshopItemVM __instance)
    {
        if (!ContainerProvider.TryResolve<IWorkshopManagement>(out var management) ||
            !management.CanManage(Hero.MainHero, __instance.Workshop)) return false;

        if (__instance.Workshop.Owner == Hero.MainHero) return true;

        // Open the popup here rather than patching the inlinable vanilla iterator factory.
        __instance._openCardSelectionPopup?.Invoke(new ClanCardSelectionInfo(
            new TaleWorlds.Localization.TextObject("{=LxWVtDF0}Manage Workshop"),
            GetStewardWorkshopItems(__instance), __instance.OnManageWorkshopDone, isMultiSelection: false));
        return false;
    }

    private static IEnumerable<ClanCardSelectionItemInfo> GetStewardWorkshopItems(ClanFinanceWorkshopItemVM item)
    {
        var model = Campaign.Current.Models.WorkshopModel;
        foreach (var type in TaleWorlds.CampaignSystem.Settlements.Workshops.WorkshopType.All)
        {
            if (type.IsHidden || type == item.Workshop.WorkshopType) continue;
            int cost = model.GetConvertProductionCost(type);
            bool cannotAfford = item.Workshop.Owner.Gold < cost;
            yield return new ClanCardSelectionItemInfo(type, type.Name, null, CardSelectionItemSpriteType.Workshop,
                type.StringId, null, item.GetWorkshopItemProperties(type), cannotAfford,
                cannotAfford
                    ? new TaleWorlds.Localization.TextObject("{=str_coop_workshop_leader_cannot_afford_conversion}The clan leader needs at least {REQUIRED_AMOUNT} denars to change the production type.")
                        .SetTextVariable("REQUIRED_AMOUNT", cost)
                    : null,
                ClanCardSelectionItemPropertyInfo.CreateActionGoldChangeText(-cost));
        }
    }
}
