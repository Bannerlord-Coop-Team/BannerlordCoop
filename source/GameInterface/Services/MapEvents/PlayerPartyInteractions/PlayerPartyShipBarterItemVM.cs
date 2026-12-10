using System;
using TaleWorlds.CampaignSystem.ViewModelCollection.Barter;
using TaleWorlds.Library;

namespace GameInterface.Services.MapEvents.PlayerPartyInteractions;

// Adds the ship thumbnail that the barter item prefab shows in place of the image.
internal class PlayerPartyShipBarterItemVM : BarterItemVM
{
    // Other barter items have no IsShip, which binds as false and keeps their thumbnail hidden.
    [DataSourceProperty]
    public bool IsShip => true;

    [DataSourceProperty]
    public string ShipPrefabId { get; }

    public PlayerPartyShipBarterItemVM(
        PlayerPartyShipBarterable barterable,
        BarterTransferEventDelegate onTransfer,
        Action onAmountChange) : base(barterable, onTransfer, onAmountChange)
    {
        ShipPrefabId = barterable.GetThumbnailPrefabId();
    }
}
