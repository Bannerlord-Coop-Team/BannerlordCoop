using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.BarterSystem.Barterables;
using TaleWorlds.CampaignSystem.Naval;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Core.ImageIdentifiers;
using TaleWorlds.Localization;
using TaleWorlds.ObjectSystem;

namespace GameInterface.Services.MapEvents.PlayerPartyInteractions;

internal class PlayerPartyShipBarterable : Barterable
{
    private readonly Hero otherHero;
    private readonly PartyBase otherParty;

    public Ship Ship { get; }

    public override int MaxAmount => 1;
    public override TextObject Name => Ship.Name;
    // BarterItemVisualBrushWidget only enables ImageIdentifierWidget for known native barterable type ids.
    public override string StringID => "item_barterable";

    public PlayerPartyShipBarterable(
        Hero ownerHero,
        Hero otherHero,
        PartyBase ownerParty,
        PartyBase otherParty,
        Ship ship) : base(ownerHero, ownerParty)
    {
        this.otherHero = otherHero;
        this.otherParty = otherParty;
        Ship = ship;
    }

    public override void Apply()
    {
    }

    public override int GetUnitValueForFaction(IFaction faction)
    {
        if (faction == otherHero?.MapFaction || faction == otherParty?.MapFaction)
            return Ship.ShipHull.Value;

        return -Ship.ShipHull.Value;
    }

    // The ship thumbnail the barter item prefab adds takes the place of the image, which stays empty.
    public override ImageIdentifier GetVisualIdentifier() => null;

    // The sprite layer of the hull in the Naval.ShipThumbnails brush, the same id War Sails' own ship lists use.
    public string GetThumbnailPrefabId()
        => MBObjectManager.Instance.GetObject<MissionShipObject>(Ship.ShipHull.MissionShipObjectId)?.Prefab ?? string.Empty;

    public static bool CanOfferShip(Ship ship)
        => ship.IsTradeable && !ship.IsUsedByQuest;

    // A party at sea sails on its own ships, so it has to end the trade with at least one, which may be a ship it receives.
    public static bool KeepsShipAtSea(PartyBase party, int givenShipCount, int receivedShipCount)
    {
        var isAtSea = party.MobileParty?.IsCurrentlyAtSea == true;
        if (givenShipCount == 0 || !isAtSea) return true;

        return party.Ships.Count - givenShipCount + receivedShipCount > 0;
    }

    // The party at sea that the offered ships would leave without one, or null. A trade has two parties, so one party's ships are the other's to receive.
    public static PartyBase FindPartyLeftWithoutShipAtSea(PartyBase localParty, IReadOnlyCollection<PlayerPartyShipBarterable> offeredShips)
    {
        var otherShips = offeredShips.Where(ship => ship.OriginalParty != localParty).ToArray();
        var localGivenCount = offeredShips.Count - otherShips.Length;
        if (!KeepsShipAtSea(localParty, localGivenCount, otherShips.Length)) return localParty;
        var otherParty = otherShips.FirstOrDefault()?.OriginalParty;
        if (otherParty != null && !KeepsShipAtSea(otherParty, otherShips.Length, localGivenCount)) return otherParty;

        return null;
    }
}
