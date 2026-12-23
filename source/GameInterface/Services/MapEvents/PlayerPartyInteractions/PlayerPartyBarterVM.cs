using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.BarterSystem;
using TaleWorlds.CampaignSystem.ViewModelCollection.Barter;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace GameInterface.Services.MapEvents.PlayerPartyInteractions;

// The player trade barter screen, with lists for the Troops and Ships columns the barter prefab edits add.
internal class PlayerPartyBarterVM : BarterVM
{
    // Vanilla's BarterItemVisualBrushWidget only draws the portrait for a fixed set of native type ids, and this is one of them.
    internal const string PortraitBarterableType = "item_barterable";

    // Initialized before the base constructor fills the group lists, which the troop and ship groups map to.
    [DataSourceProperty]
    public MBBindingList<BarterItemVM> LeftTroopList { get; } = new MBBindingList<BarterItemVM>();

    [DataSourceProperty]
    public MBBindingList<BarterItemVM> RightTroopList { get; } = new MBBindingList<BarterItemVM>();

    [DataSourceProperty]
    public MBBindingList<BarterItemVM> LeftShipList { get; } = new MBBindingList<BarterItemVM>();

    [DataSourceProperty]
    public MBBindingList<BarterItemVM> RightShipList { get; } = new MBBindingList<BarterItemVM>();

    [DataSourceProperty]
    public string TroopLbl => new TextObject("{=5k4dxUEJ}Troops").ToString();

    [DataSourceProperty]
    public string ShipLbl => "Ships";

    private readonly IPlayerPartyTradeContext trade;

    public PlayerPartyBarterVM(BarterData args, IPlayerPartyTradeContext trade) : base(args)
    {
        this.trade = trade;
    }

    // Maps the player trade groups onto their columns. Runs inside the base constructor, before trade is set.
    public void AddGroupLists(BarterData barterData)
    {
        AddGroupLists(barterData.GetBarterGroup<PlayerPartyTroopBarterGroup>(), LeftTroopList, RightTroopList);
        AddGroupLists(barterData.GetBarterGroup<PlayerPartyShipBarterGroup>(), LeftShipList, RightShipList);
        // Vanilla never maps a group to the Diplomatic column, so marriages take it over as their own category.
        AddGroupLists(barterData.GetBarterGroup<PlayerPartyMarriageBarterGroup>(), LeftDiplomaticList, RightDiplomaticList);
    }

    private void AddGroupLists(BarterGroup group, MBBindingList<BarterItemVM> leftList, MBBindingList<BarterItemVM> rightList)
    {
        if (group == null) return;

        _leftList[group] = leftList;
        _rightList[group] = rightList;
    }

    public void ExecuteTransferAllLeftTroop()
    {
        if (!trade.CanOfferAny(LeftTroopList)) return;

        ExecuteTransferAll(_otherCharacter, _barterData.GetBarterGroup<PlayerPartyTroopBarterGroup>());
    }

    public void ExecuteTransferAllRightTroop()
    {
        if (!trade.CanOfferAny(RightTroopList)) return;

        ExecuteTransferAll(CharacterObject.PlayerCharacter, _barterData.GetBarterGroup<PlayerPartyTroopBarterGroup>());
    }

    public void ExecuteTransferAllLeftShip()
    {
        if (!trade.CanOfferAny(LeftShipList)) return;

        ExecuteTransferAll(_otherCharacter, _barterData.GetBarterGroup<PlayerPartyShipBarterGroup>());
    }

    public void ExecuteTransferAllRightShip()
    {
        if (!trade.CanOfferAny(RightShipList)) return;

        ExecuteTransferAll(CharacterObject.PlayerCharacter, _barterData.GetBarterGroup<PlayerPartyShipBarterGroup>());
    }
}
