using System;
using System.Linq;
using Common.Util;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.Localization;
using GameInterface.Services.Workshops;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements.Workshops;
using TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement;
using TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement.ClanFinance;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace GameInterface.Services.Clans;

public class CoopClanWorkshopItemVM : ClanFinanceWorkshopItemVM
{
    [DataSourceProperty]
    public bool CanManageAsset => ContainerProvider.TryResolve<IWorkshopManagement>(out var management) &&
        management.CanManage(Hero.MainHero, Workshop);

    [DataSourceProperty]
    public bool CanViewWarehouseStock => Workshop.Owner == Hero.MainHero;

    public CoopClanWorkshopItemVM(Workshop workshop, Action<ClanFinanceWorkshopItemVM> onSelection,
        Action onRefresh, Action<ClanCardSelectionInfo> openPopup)
        : base(workshop, onSelection, onRefresh, openPopup)
    {
    }

    public override void RefreshValues()
    {
        if (CanViewWarehouseStock)
        {
            base.RefreshValues();
        }
        else
        {
            // Warehouse rosters belong to the viewing client, so only read the shared workshop itself.
            Name = Workshop.WorkshopType.Name.ToString();
            WorkshopTypeId = Workshop.WorkshopType.StringId;
            Location = Workshop.Settlement.Name.ToString();
            Income = (int)(Workshop.ProfitMade / Campaign.Current.Models.ClanFinanceModel.RevenueSmoothenFraction());
            IncomeValueText = DetermineIncomeText(Income);
            InputsText = GameTexts.FindText("str_clan_workshop_inputs").ToString();
            OutputsText = GameTexts.FindText("str_clan_workshop_outputs").ToString();
            ManageWorkshopHint.HintText = CanManageAsset
                ? new TextObject("{=LxWVtDF0}Manage Workshop")
                : GameTexts.FindText("str_coop_clan_assets_leader_only");
            StoreOutputPercentageText = new TextObject("{=y6qCNFQj}Store Outputs in the Warehouse").ToString();
            UseWarehouseAsInputText = new TextObject("{=88WPmTKH}Get Input from the Warehouse").ToString();
            ItemProperties.Clear();
            PopulateStatsList();
        }

        var warehouse = Campaign.Current.GetCampaignBehavior<IWorkshopWarehouseCampaignBehavior>();
        ReceiveInputFromWarehouse = warehouse.IsGettingInputsFromWarehouse(Workshop);
        float ratio = warehouse.GetStockProductionInWarehouseRatio(Workshop);
        var selected = WarehousePercentageSelector.ItemList.FirstOrDefault(entry => entry.Percentage == ratio);
        if (selected != null && selected != WarehousePercentageSelector.SelectedItem)
        {
            using (new AllowedThread())
                WarehousePercentageSelector.SelectedIndex = WarehousePercentageSelector.ItemList.IndexOf(selected);
        }

        OnPropertyChanged(nameof(CanManageAsset));
        OnPropertyChanged(nameof(CanViewWarehouseStock));
    }
}
