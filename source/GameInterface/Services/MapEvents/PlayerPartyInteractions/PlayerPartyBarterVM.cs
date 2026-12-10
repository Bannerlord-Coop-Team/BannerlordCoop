using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.BarterSystem;
using TaleWorlds.CampaignSystem.ViewModelCollection.Barter;
using TaleWorlds.Library;

namespace GameInterface.Services.MapEvents.PlayerPartyInteractions;

// The player trade barter screen, with lists for the Ships column the barter prefab edit adds.
internal class PlayerPartyBarterVM : BarterVM
{
    // Initialized before the base constructor fills the group lists, which the ship group maps to.
    [DataSourceProperty]
    public MBBindingList<BarterItemVM> LeftShipList { get; } = new MBBindingList<BarterItemVM>();

    [DataSourceProperty]
    public MBBindingList<BarterItemVM> RightShipList { get; } = new MBBindingList<BarterItemVM>();

    [DataSourceProperty]
    public string ShipLbl => "Ships";

    public PlayerPartyBarterVM(BarterData args) : base(args)
    {
    }

    public void ExecuteTransferAllLeftShip()
        => ExecuteTransferAll(_otherCharacter, _barterData.GetBarterGroup<PlayerPartyShipBarterGroup>());

    public void ExecuteTransferAllRightShip()
        => ExecuteTransferAll(CharacterObject.PlayerCharacter, _barterData.GetBarterGroup<PlayerPartyShipBarterGroup>());
}
