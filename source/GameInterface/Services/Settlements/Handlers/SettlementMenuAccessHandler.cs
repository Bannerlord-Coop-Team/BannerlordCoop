using Common;
using Coop.Api.Messaging;
using Common.Network;
using Common.Network.Messages;
using GameInterface.Services.Clans.Messages;
using GameInterface.Services.Heroes.Messages;
using GameInterface.Services.MobileParties.Messages.Behavior;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Settlements.Messages;
using GameInterface.Services.Workshops.Interfaces;
using GameInterface.Services.Workshops.Messages;
using LiteNetLib;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;

namespace GameInterface.Services.Settlements.Handlers;

internal class SettlementMenuAccessHandler : IHandler
{
    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IPlayerManager playerManager;
    private readonly IObjectManager objectManager;
    private readonly ISettlementMenuAccess settlementMenuAccess;
    private readonly ISessionWorkshopPlayerDataInterface warehouseData;

    public SettlementMenuAccessHandler(
        IMessageBroker messageBroker,
        INetwork network,
        IPlayerManager playerManager,
        IObjectManager objectManager,
        ISettlementMenuAccess settlementMenuAccess,
        ISessionWorkshopPlayerDataInterface warehouseData)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.playerManager = playerManager;
        this.objectManager = objectManager;
        this.settlementMenuAccess = settlementMenuAccess;
        this.warehouseData = warehouseData;

        messageBroker.Subscribe<RequestSettlementMenuAccess>(Handle_RequestSettlementMenuAccess);
        messageBroker.Subscribe<NetworkSettlementMenuAccess>(Handle_NetworkSettlementMenuAccess);
        messageBroker.Subscribe<NetworkSettlementMenusChanged>(Handle_NetworkSettlementMenusChanged);

        messageBroker.Subscribe<PlayerConnectionStateChanged>(Handle_PlayerConnectionStateChanged);
        messageBroker.Subscribe<PartyOccupancyChanged>(Handle_AccessChanged);
        messageBroker.Subscribe<ClanManagementChanged>(Handle_AccessChanged);
        messageBroker.Subscribe<HeroStateChanged>(Handle_AccessChanged);
        messageBroker.Subscribe<SettlementOwnershipChanged>(Handle_AccessChanged);
        messageBroker.Subscribe<WorkshopOwnerChanged>(Handle_AccessChanged);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<RequestSettlementMenuAccess>(Handle_RequestSettlementMenuAccess);
        messageBroker.Unsubscribe<NetworkSettlementMenuAccess>(Handle_NetworkSettlementMenuAccess);
        messageBroker.Unsubscribe<NetworkSettlementMenusChanged>(Handle_NetworkSettlementMenusChanged);

        messageBroker.Unsubscribe<PlayerConnectionStateChanged>(Handle_PlayerConnectionStateChanged);
        messageBroker.Unsubscribe<PartyOccupancyChanged>(Handle_AccessChanged);
        messageBroker.Unsubscribe<ClanManagementChanged>(Handle_AccessChanged);
        messageBroker.Unsubscribe<HeroStateChanged>(Handle_AccessChanged);
        messageBroker.Unsubscribe<SettlementOwnershipChanged>(Handle_AccessChanged);
        messageBroker.Unsubscribe<WorkshopOwnerChanged>(Handle_AccessChanged);
    }

    private void Handle_RequestSettlementMenuAccess(MessagePayload<RequestSettlementMenuAccess> obj)
    {
        if (ModInformation.IsClient) return;

        GameThread.RunSafe(() =>
        {
            var peer = (NetPeer)obj.Who;
            if (!playerManager.TryGetPlayer(peer, out var player)) return;
            var request = obj.What;
            if (!request.Open)
            {
                if (settlementMenuAccess.Release(player.HeroId, request.SettlementId, request.MenuId)) Broadcast();
                return;
            }

            bool warehouse = request.MenuId == SettlementMenuAccess.WarehouseMenuId;
            bool changed = warehouse && RemoveUnavailablePlayers();
            bool granted = false;
            string token = null;
            ItemRosterElement[] stock = null;

            if ((warehouse || SettlementMenuAccess.IsManagedMenu(request.MenuId)) &&
                TryResolveUse(player.HeroId, request.SettlementId, out var hero, out var settlement))
            {
                if (warehouse)
                {
                    if (settlementMenuAccess.TryGetWarehouseOwner(hero, settlement, out var ownerId))
                    {
                        warehouseData.AddNewWarehouseDataIfNeeded(ownerId, request.SettlementId);
                        if (warehouseData.TryGetWarehouseRoster(ownerId, request.SettlementId, out var currentStock) &&
                            settlementMenuAccess.TryAcquire(request.SettlementId, request.MenuId, player.HeroId, ownerId))
                        {
                            stock = currentStock;
                            token = settlementMenuAccess.SetWarehouseSnapshot(player.HeroId, stock);
                            granted = true;
                        }
                    }
                }
                else if (SettlementMenuAccess.CanUseSettlement(hero, settlement))
                {
                    granted = settlementMenuAccess.TryAcquire(request.SettlementId, request.MenuId, player.HeroId);
                }
            }

            if (changed || granted) Broadcast();
            network.Send(peer, new NetworkSettlementMenuAccess(request.SettlementId, request.MenuId, granted, token, stock));
        });
    }

    private void Handle_NetworkSettlementMenuAccess(MessagePayload<NetworkSettlementMenuAccess> obj)
    {
        if (ModInformation.IsServer) return;
        GameThread.RunSafe(() =>
        {
            settlementMenuAccess.OnAccessReceived(obj.What);
        });
    }

    private void Handle_NetworkSettlementMenusChanged(MessagePayload<NetworkSettlementMenusChanged> obj)
    {
        if (ModInformation.IsServer) return;
        GameThread.RunSafe(() =>
        {
            settlementMenuAccess.Update(obj.What.Menus);
        });
    }

    private void Handle_PlayerConnectionStateChanged(MessagePayload<PlayerConnectionStateChanged> obj)
    {
        if (ModInformation.IsClient) return;

        GameThread.RunSafe(() =>
        {
            RemoveUnavailablePlayers();
            // Joining clients also need the currently occupied menus.
            Broadcast();
        });
    }

    private void Handle_AccessChanged<T>(MessagePayload<T> obj) where T : IMessage
    {
        if (ModInformation.IsClient || settlementMenuAccess.GetOpenMenus().Length == 0) return;

        // Ownership notifications can arrive before the action changes the settlement.
        GameThread.EnqueueSafe(() =>
        {
            if (RemoveUnavailablePlayers()) Broadcast();
        });
    }

    private bool RemoveUnavailablePlayers()
    {
        var menus = settlementMenuAccess.GetOpenMenus();
        if (menus.Length == 0) return false;

        var connectedHeroes = playerManager.Players.Where(playerManager.IsConnected).Select(player => player.HeroId).ToArray();

        bool changed = false;
        foreach (var menu in menus)
        {
            if (!connectedHeroes.Contains(menu.HeroId) || !CanKeepReservation(menu))
            {
                changed |= settlementMenuAccess.Release(menu.HeroId);
            }
        }
        return changed;
    }

    private bool CanKeepReservation(SettlementMenuUse menu)
    {
        if (!TryResolveUse(menu.HeroId, menu.SettlementId, out var hero, out var settlement)) return false;
        if (menu.MenuId == SettlementMenuAccess.WarehouseMenuId)
            return settlementMenuAccess.TryGetWarehouseOwner(hero, settlement, out var ownerId) && ownerId == menu.WarehouseOwnerId;
        return SettlementMenuAccess.CanUseSettlement(hero, settlement);
    }

    private bool TryResolveUse(string heroId, string settlementId, out Hero hero, out Settlement settlement)
    {
        settlement = null;
        return objectManager.TryGetObjectWithLogging(heroId, out hero) &&
            objectManager.TryGetObjectWithLogging(settlementId, out settlement);
    }

    private void Broadcast()
    {
        network.SendAll(new NetworkSettlementMenusChanged(settlementMenuAccess.GetOpenMenus()));
    }
}
