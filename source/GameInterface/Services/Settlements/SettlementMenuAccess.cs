using Common.Network;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Workshops;
using Common.Util;
using SandBox.GauntletUI.Menu;
using SandBox.View.Map;
using GameInterface.Services.Settlements.Messages;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace GameInterface.Services.Settlements;

public interface ISettlementMenuAccess : IGameAbstraction
{
    SettlementMenuUse[] GetOpenMenus();
    bool TryAcquire(string settlementId, string menuId, string heroId, string warehouseOwnerId = null);
    string SetWarehouseSnapshot(string heroId, ItemRosterElement[] stock);
    bool TryTakeWarehouseSnapshot(string heroId, string settlementId, string ownerId, string token, out ItemRosterElement[] stock);
    bool TryGetWarehouseOwner(Hero hero, Settlement settlement, out string ownerId);
    bool TryOpenWarehouse(Action<ItemRoster> openScreen);
    bool TryGetActiveWarehouse(out string settlementId, out string token);
    bool Release(string heroId, string settlementId, string menuId);
    bool Release(string heroId);
    void Update(SettlementMenuUse[] menus);
    bool IsInUse(Settlement settlement, string menuId);
    bool TryOpen(GameMenuOption option, MenuContext context);
    void OnAccessReceived(NetworkSettlementMenuAccess response);
    void Close(string menuId);
}

internal class SettlementMenuAccess : ISettlementMenuAccess
{
    private readonly Dictionary<string, SettlementMenuUse> openMenus = new();
    public const string WarehouseMenuId = "manage_warehouse";

    private readonly Dictionary<string, (string Token, ItemRosterElement[] Stock)> warehouseSnapshots = new();
    private readonly IWorkshopManagement workshopManagement;
    private readonly INetwork network;
    private readonly IObjectManager objectManager;
    private GameMenuOption pendingOption;
    private MenuContext pendingContext;
    private string pendingSettlementId;
    private Action<ItemRoster> pendingWarehouse;
    private TaleWorlds.Core.GameState pendingWarehouseState;
    private string activeWarehouseToken;
    private SettlementMenuUse? activeMenu;
    private bool opening;

    public SettlementMenuAccess(INetwork network, IObjectManager objectManager, IWorkshopManagement workshopManagement)
    {
        this.network = network;
        this.objectManager = objectManager;
        this.workshopManagement = workshopManagement;
    }

    public static bool IsManagedMenu(string menuId)
        => menuId == "manage_garrison" || menuId == "town_prison_manage_prisoners" ||
            menuId == "open_stash" || menuId == "manage_production";

    public bool TryGetWarehouseOwner(Hero hero, Settlement settlement, out string ownerId)
    {
        ownerId = null;
        return hero != null && settlement?.Town != null && hero.IsAlive && !hero.IsPrisoner &&
            hero.CurrentSettlement == settlement &&
            workshopManagement.CanUseWarehouse(hero, settlement, out var owner) &&
            objectManager.TryGetId(owner, out ownerId);
    }

    public static bool CanUseSettlement(Hero hero, Settlement settlement)
        => hero != null && settlement != null && hero.IsAlive && !hero.IsPrisoner &&
            hero.CurrentSettlement == settlement && hero.Clan == settlement.OwnerClan;

    public SettlementMenuUse[] GetOpenMenus() => openMenus.Values.ToArray();

    public bool TryAcquire(string settlementId, string menuId, string heroId, string warehouseOwnerId = null)
    {
        if (IsInUse(settlementId, menuId, warehouseOwnerId)) return false;

        warehouseSnapshots.Remove(heroId);
        openMenus[heroId] = new SettlementMenuUse(settlementId, menuId, heroId, warehouseOwnerId);
        return true;
    }

    public string SetWarehouseSnapshot(string heroId, ItemRosterElement[] stock)
    {
        var token = Guid.NewGuid().ToString("N");
        warehouseSnapshots[heroId] = (token, stock);
        return token;
    }

    public bool TryTakeWarehouseSnapshot(string heroId, string settlementId, string ownerId, string token, out ItemRosterElement[] stock)
    {
        stock = null;
        if (!openMenus.TryGetValue(heroId, out var use) || use.MenuId != WarehouseMenuId ||
            use.SettlementId != settlementId || use.WarehouseOwnerId != ownerId ||
            !warehouseSnapshots.TryGetValue(heroId, out var snapshot) || snapshot.Token != token) return false;

        warehouseSnapshots.Remove(heroId);
        stock = snapshot.Stock;
        return true;
    }

    public bool Release(string heroId)
    {
        warehouseSnapshots.Remove(heroId);
        return openMenus.Remove(heroId);
    }

    public bool Release(string heroId, string settlementId, string menuId)
        => openMenus.TryGetValue(heroId, out var use) && use.SettlementId == settlementId &&
            use.MenuId == menuId && Release(heroId);

    public bool IsInUse(string settlementId, string menuId, string warehouseOwnerId = null)
        => openMenus.Values.Any(menu => menu.SettlementId == settlementId && menu.MenuId == menuId &&
            menu.WarehouseOwnerId == warehouseOwnerId);

    public bool IsInUse(Settlement settlement, string menuId)
    {
        if (opening || settlement == null || !objectManager.TryGetId(settlement, out var settlementId)) return false;
        string ownerId = null;
        if (menuId == WarehouseMenuId && !TryGetWarehouseOwner(Hero.MainHero, settlement, out ownerId)) return false;
        return IsInUse(settlementId, menuId, ownerId);
    }

    public void Update(SettlementMenuUse[] menus)
    {
        openMenus.Clear();
        foreach (var menu in menus ?? Array.Empty<SettlementMenuUse>()) openMenus[menu.HeroId] = menu;

        RefreshMenu();
    }

    public bool TryOpen(GameMenuOption option, MenuContext context)
    {
        if (opening) return true;
        if (pendingOption != null || pendingWarehouse != null || activeMenu != null) return false;
        if (!objectManager.TryGetIdWithLogging(Settlement.CurrentSettlement, out var settlementId)) return false;

        pendingOption = option;
        pendingContext = context;
        pendingSettlementId = settlementId;
        network.SendAll(new RequestSettlementMenuAccess(settlementId, option.IdString, true));
        return false;
    }

    public bool TryOpenWarehouse(Action<ItemRoster> openScreen)
    {
        if (pendingOption != null || pendingWarehouse != null || activeMenu != null) return false;
        var settlement = Settlement.CurrentSettlement;
        if (!TryGetWarehouseOwner(Hero.MainHero, settlement, out _) ||
            !objectManager.TryGetIdWithLogging(settlement, out var settlementId)) return false;

        pendingWarehouse = openScreen;
        pendingWarehouseState = Game.Current.GameStateManager.ActiveState;
        pendingSettlementId = settlementId;
        network.SendAll(new RequestSettlementMenuAccess(settlementId, WarehouseMenuId, true));
        return true;
    }

    public bool TryGetActiveWarehouse(out string settlementId, out string token)
    {
        settlementId = activeMenu?.SettlementId;
        token = activeWarehouseToken;
        return token != null;
    }

    public void OnAccessReceived(NetworkSettlementMenuAccess response)
    {
        if (response.MenuId == WarehouseMenuId)
        {
            OnWarehouseAccessReceived(response);
            return;
        }

        if (pendingOption?.IdString != response.MenuId || pendingSettlementId != response.SettlementId) return;

        var option = pendingOption;
        var context = pendingContext;
        pendingOption = null;
        pendingContext = null;
        pendingSettlementId = null;
        if (!response.Granted)
        {
            InformationManager.DisplayMessage(new InformationMessage(GameTexts.FindText("str_coop_clan_settlement_menu_in_use").ToString()));
            return;
        }

        bool opened = false;
        try
        {
            if (Campaign.Current?.CurrentMenuContext != context ||
                !(Game.Current.GameStateManager.ActiveState is MapState) ||
                !objectManager.TryGetObjectWithLogging<Settlement>(response.SettlementId, out var settlement) ||
                Settlement.CurrentSettlement != settlement) return;

            // Recheck access without treating this client's own reservation as a blocker.
            opening = true;
            if (!option.GetConditionsHold(Game.Current, context) || !option.IsEnabled) return;

            activeMenu = new SettlementMenuUse(response.SettlementId, response.MenuId, null);
            option.RunConsequence(context);
            opened = true;
        }
        finally
        {
            opening = false;
            if (!opened)
            {
                activeMenu = null;
                network.SendAll(new RequestSettlementMenuAccess(response.SettlementId, response.MenuId, false));
            }
        }
    }

    private void OnWarehouseAccessReceived(NetworkSettlementMenuAccess response)
    {
        if (pendingWarehouse == null || response.SettlementId != pendingSettlementId) return;
        var openScreen = pendingWarehouse;
        var state = pendingWarehouseState;
        pendingWarehouse = null;
        pendingWarehouseState = null;
        pendingSettlementId = null;
        if (!response.Granted)
        {
            InformationManager.DisplayMessage(new InformationMessage(GameTexts.FindText("str_coop_clan_settlement_menu_in_use").ToString()));
            return;
        }

        bool opened = false;
        try
        {
            if (response.WarehouseToken == null || state != Game.Current.GameStateManager.ActiveState ||
                !objectManager.TryGetObjectWithLogging<Settlement>(response.SettlementId, out var settlement) ||
                settlement != Settlement.CurrentSettlement || !TryGetWarehouseOwner(Hero.MainHero, settlement, out _)) return;

            var stock = new ItemRoster();
            using (new AllowedThread())
            {
                stock.Add(response.WarehouseStock ?? Array.Empty<ItemRosterElement>());
            }
            activeMenu = new SettlementMenuUse(response.SettlementId, WarehouseMenuId, null);
            activeWarehouseToken = response.WarehouseToken;
            openScreen(stock);
            opened = Game.Current.GameStateManager.ActiveState is InventoryState;
        }
        finally
        {
            if (!opened)
            {
                activeMenu = null;
                activeWarehouseToken = null;
                network.SendAll(new RequestSettlementMenuAccess(response.SettlementId, WarehouseMenuId, false));
            }
        }
    }

    public void Close(string menuId)
    {
        if (activeMenu?.MenuId != menuId) return;

        network.SendAll(new RequestSettlementMenuAccess(activeMenu.Value.SettlementId, activeMenu.Value.MenuId, false));
        activeMenu = null;
        activeWarehouseToken = null;
        RefreshMenu();
    }

    private static void RefreshMenu()
    {
        var context = Campaign.Current?.CurrentMenuContext;
        if (context?.GameMenu == null) return;

        Campaign.Current.GameMenuManager.RefreshMenuOptionConditions(context);
        MapScreen.Instance?._menuViewContext?.GetMenuView<GauntletMenuBaseView>()?.GameMenuDataSource.Refresh(true);
    }
}
