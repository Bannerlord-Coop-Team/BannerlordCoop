using Coop.Naval.PortScreen.Data;
using GameInterface.Services;
using GameInterface.Services.AnchorPoints.Interfaces;
using GameInterface.Services.Players.Interfaces;
using NavalDLC.CampaignBehaviors;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Naval;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Localization;
using static NavalDLC.ViewModelCollection.Port.PortScreenHandlers.PortScreenHandler;

namespace Coop.Naval.PortScreen.Interfaces;

/// <summary>
/// Applies a player's confirmed port screen changes on the server.
/// </summary>
internal interface IPortScreenHandlerInterface : IGameAbstraction
{
    /// <summary>Applies the changes confirmed in the given port screen mode.</summary>
    bool TryConfirmChanges(PortScreenMode mode, PortScreenChanges changes);
}

/// <summary>
/// Applies confirmed port screen changes with patches live, refusing a trade the player can no longer afford.
/// </summary>
internal class PortScreenHandlerInterface : IPortScreenHandlerInterface
{
    private readonly IPlayerMessageInterface playerMessageInterface;
    private readonly IPortTransactionPricer portTransactionPricer;
    private readonly IAnchorPointInterface anchorPointInterface;
    private readonly IPortMooringInterface portMooringInterface;

    public PortScreenHandlerInterface(
        IPlayerMessageInterface playerMessageInterface,
        IPortTransactionPricer portTransactionPricer,
        IAnchorPointInterface anchorPointInterface,
        IPortMooringInterface portMooringInterface)
    {
        this.playerMessageInterface = playerMessageInterface;
        this.portTransactionPricer = portTransactionPricer;
        this.anchorPointInterface = anchorPointInterface;
        this.portMooringInterface = portMooringInterface;
    }

    public bool TryConfirmChanges(PortScreenMode mode, PortScreenChanges changes)
    {
        switch (mode)
        {
            case PortScreenMode.Trade: return TryConfirmTrade(changes);
            case PortScreenMode.Loot: ConfirmLoot(changes); break;
            case PortScreenMode.ManageFleet: ConfirmManageFleet(changes); break;
            case PortScreenMode.ManageOtherFleet: ConfirmManageOtherFleet(changes); break;
        }

        return true;
    }

    private bool TryConfirmTrade(PortScreenChanges changes)
    {
        NotifyUnavailableShips(changes);

        // GiveGoldAction caps a payment at the payer's gold, so a confirm made on a stale balance would hand ships over for less
        if (portTransactionPricer.GetTradeCost(changes) > changes.MainHero.Gold)
        {
            playerMessageInterface.SendInformationMessageToHero(changes.MainHero, "The trade was cancelled because you do not have enough gold.");
            return false;
        }

        // Sell before buying so the sale gold is there to pay for the bought ships, unlike vanilla
        foreach (Ship ship in changes.ShipsToSell)
        {
            if (!changes.RightOwner.Ships.Contains(ship)) continue;

            ChangeShipOwnerAction.ApplyByTrade(changes.LeftOwner, ship);
        }
        foreach (Ship ship in changes.ShipsToBuy)
        {
            if (!changes.LeftOwner.Ships.Contains(ship)) continue;

            ChangeShipOwnerAction.ApplyByTrade(changes.RightOwner, ship);
        }
        foreach (Ship ship in changes.ShipsToRetrieveFromStash)
        {
            if (portMooringInterface.TryRetrieveShip(changes.MainHero, changes.MainParty, changes.LeftOwner.Settlement, ship)) continue;

            playerMessageInterface.SendInformationMessageToHero(changes.MainHero, $"The {ship.Name} could not be taken back from {changes.LeftOwner.Settlement}.");
        }
        foreach (Ship ship in changes.ShipsToRepair)
        {
            if (ship.Owner != changes.RightOwner) continue;

            RepairShipAction.Apply(ship, changes.MainHero.CurrentSettlement);
        }
        RenameShips(changes, changes.RightOwner);
        foreach (ShipUpgradePieceInfo shipUpgradePieceInfo in changes.SelectedShipPieces)
        {
            if (shipUpgradePieceInfo.Ship.Owner != changes.RightOwner) continue;

            int cost = 0;
            if (shipUpgradePieceInfo.Piece != null)
            {
                cost += GetUpgradeCostOfShip(shipUpgradePieceInfo.Ship, shipUpgradePieceInfo.Piece, true, changes.RightOwner, changes.LeftOwner);
            }
            shipUpgradePieceInfo.Ship.EquipUpgradePiece(shipUpgradePieceInfo.ShipSlotTag, shipUpgradePieceInfo.Piece);
            if (cost > 0)
            {
                GiveGoldAction.ApplyForCharacterToSettlement(changes.MainHero, changes.LeftOwner.Settlement, cost, false);
            }
            else
            {
                GiveGoldAction.ApplyForSettlementToCharacter(changes.LeftOwner.Settlement, changes.MainHero, -cost, false);
            }
        }
        foreach (ShipFigureheadInfo shipFigureheadInfo in changes.SelectedFigureheads)
        {
            if (shipFigureheadInfo.Ship.Owner != changes.RightOwner) continue;

            shipFigureheadInfo.Ship.ChangeFigurehead(shipFigureheadInfo.Figurehead);
        }
        SendShipsToClan(changes, changes.RightOwner);
        foreach (Ship ship in changes.ShipsToStash)
        {
            if (portMooringInterface.TryMoorShip(changes.MainHero, changes.MainParty, changes.LeftOwner.Settlement, ship)) continue;

            playerMessageInterface.SendInformationMessageToHero(changes.MainHero, $"The {ship.Name} could not be moored at {changes.LeftOwner.Settlement}.");
        }
        anchorPointInterface.ResetAnchorIfNoShips(changes.MainParty);
        if (changes.LeftOwner.IsSettlement)
        {
            anchorPointInterface.AnchorUnanchoredFleet(changes.MainParty, changes.LeftOwner.Settlement);
        }

        return true;
    }
    
    // Tells the player which ships were sold or moved on the server before their confirm arrived
    private void NotifyUnavailableShips(PortScreenChanges changes)
    {
        foreach (Ship ship in changes.ShipsToBuy)
        {
            if (changes.LeftOwner.Ships.Contains(ship)) continue;

            playerMessageInterface.SendInformationMessageToHero(changes.MainHero, $"The {ship.Name} was not bought because it is no longer available at {changes.MainHero.CurrentSettlement}");
        }
        foreach (Ship ship in changes.ShipsToSell)
        {
            if (changes.RightOwner.Ships.Contains(ship)) continue;

            playerMessageInterface.SendInformationMessageToHero(changes.MainHero, $"The {ship.Name} was not sold because it is no longer available in {changes.MainHero}'s party.");
        }
    }

    private void ConfirmLoot(PortScreenChanges changes)
    {
        foreach (Ship ship in changes.ShipsToBuy)
        {
            ChangeShipOwnerAction.ApplyByLooting(changes.MainParty.Party, ship);
        }
        foreach (Ship ship in changes.ShipsToSell)
        {
            // Skip ships that changed owner since the screen opened
            if (ship.Owner != changes.MainParty.Party) continue;

            DestroyShipAction.ApplyByDiscard(ship);
        }
        SendShipsToClan(changes);
        RenameShips(changes);
        anchorPointInterface.ResetAnchorIfNoShips(changes.MainParty);
    }

    private void ConfirmManageFleet(PortScreenChanges changes)
    {
        // Vanilla opens this screen with no left side ships, so every change is to the player's own ships
        var mainParty = changes.MainParty.Party;
        foreach (Ship ship in changes.ShipsToSell)
        {
            if (ship.Owner != mainParty) continue;

            DestroyShipAction.ApplyByDiscard(ship);
        }
        foreach (Ship ship in changes.ShipsToBuy)
        {
            if (ship.Owner != mainParty) continue;

            ChangeShipOwnerAction.ApplyByTransferring(mainParty, ship);
        }
        RenameShips(changes, mainParty);
        SendShipsToClan(changes, mainParty);
        anchorPointInterface.ResetAnchorIfNoShips(changes.MainParty);
    }

    private void ConfirmManageOtherFleet(PortScreenChanges changes)
    {
        // Skip ships that changed owner since the screen opened
        foreach (Ship ship in changes.ShipsToBuy)
        {
            if (ship.Owner != changes.RightOwner) continue;

            ChangeShipOwnerAction.ApplyByTransferring(changes.MainParty.Party, ship);
        }
        foreach (Ship ship in changes.ShipsToSell)
        {
            if (ship.Owner != changes.MainParty.Party) continue;

            ChangeShipOwnerAction.ApplyByTransferring(changes.RightOwner, ship);
        }
        anchorPointInterface.ResetAnchorIfNoShips(changes.MainParty);
        if (changes.RightOwner.IsMobile)
        {
            anchorPointInterface.ResetAnchorIfNoShips(changes.RightOwner.MobileParty);
        }
        RenameShips(changes);
    }

    private static void RenameShips(PortScreenChanges changes, PartyBase owner = null)
    {
        foreach (ShipRenameInfo shipRenameInfo in changes.ShipsToRename)
        {
            // Renaming ships without an owner is legitimate
            if (owner != null && shipRenameInfo.Ship.Owner != owner) continue;

            shipRenameInfo.Ship.SetName(new TextObject("{=!}" + shipRenameInfo.NewName, null));
        }
    }

    private static void SendShipsToClan(PortScreenChanges changes, PartyBase owner = null)
    {
        IFleetManagementCampaignBehavior campaignBehavior = Campaign.Current.GetCampaignBehavior<IFleetManagementCampaignBehavior>();
        foreach (Ship shipToSend in changes.ShipsToSend)
        {
            // Renaming ships without an owner is legitimate
            if (owner != null && shipToSend.Owner != owner) continue;

            campaignBehavior.SendShipToClan(shipToSend, changes.PlayerClan);
        }
    }

    private int GetUpgradeCostOfShip(Ship ship, ShipUpgradePiece piece, bool isRightSideUpgrading, PartyBase rightOwner, PartyBase leftOwner)
    {
        PartyBase owner = isRightSideUpgrading ? rightOwner : leftOwner;
        return Campaign.Current.Models.ShipCostModel.GetShipUpgradePieceCost(ship, piece, owner);
    }
}