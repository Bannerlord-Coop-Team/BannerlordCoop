using Common;
using Common.Logging;
using System;
using LiteNetLib;
using Coop.Api.Messaging;
using Common.Network;
using GameInterface.Services.Actions.Messages;
using GameInterface.Services.Actions.Patches;
using GameInterface.Services.Clans.Messages;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.Players;
using GameInterface.Services.Workshops;
using TaleWorlds.CampaignSystem.Actions;
using Serilog;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements.Workshops;

namespace GameInterface.Services.Actions.Handlers;

internal class ChangeOwnerOfWorkshopHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<ChangeOwnerOfWorkshopHandler>();

    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;
    private readonly INetwork network;

    private readonly IPlayerManager playerManager;
    private readonly IWorkshopManagement management;
    private string pendingPurchaseId;
    private Action<bool> completePurchase;

    public ChangeOwnerOfWorkshopHandler(
        IMessageBroker messageBroker,
        IObjectManager objectManager,
        INetwork network,
        IPlayerManager playerManager,
        IWorkshopManagement management)
    {
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;
        this.network = network;
        this.playerManager = playerManager;
        this.management = management;

        messageBroker.Subscribe<WorkshopOwnerChanged>(Handle_WorkshopOwnerChanged);
        messageBroker.Subscribe<ChangeWorkshopOwner>(Handle_ChangeWorkshopOwner);
        messageBroker.Subscribe<WorkshopPurchaseConfirmed>(Handle_WorkshopPurchaseConfirmed);
        messageBroker.Subscribe<WorkshopPurchaseResult>(Handle_WorkshopPurchaseResult);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<WorkshopOwnerChanged>(Handle_WorkshopOwnerChanged);
        messageBroker.Unsubscribe<ChangeWorkshopOwner>(Handle_ChangeWorkshopOwner);
        messageBroker.Unsubscribe<WorkshopPurchaseConfirmed>(Handle_WorkshopPurchaseConfirmed);
        messageBroker.Unsubscribe<WorkshopPurchaseResult>(Handle_WorkshopPurchaseResult);
    }

    private void Handle_WorkshopOwnerChanged(MessagePayload<WorkshopOwnerChanged> obj)
    {
        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetIdWithLogging(obj.What.Workshop, out var workshopId)) return;
            if (!objectManager.TryGetIdWithLogging(obj.What.ExpectedOwner, out var expectedOwnerId)) return;
            if (!objectManager.TryGetIdWithLogging(obj.What.NewOwner, out var newOwnerId)) return;
            if (!objectManager.TryGetIdWithLogging(obj.What.WorkshopType, out var workshopTypeId)) return;

            var message = new ChangeWorkshopOwner(workshopId, expectedOwnerId, newOwnerId, workshopTypeId,
                obj.What.Capital, obj.What.Cost, obj.What.IsPurchase);
            network.SendAll(message);
        }, context: nameof(ChangeOwnerOfWorkshopHandler));
    }

    private void Handle_WorkshopPurchaseConfirmed(MessagePayload<WorkshopPurchaseConfirmed> obj)
    {
        if (pendingPurchaseId != null) return;

        var request = obj.What;
        var workshop = request.Workshop;
        if (!objectManager.TryGetIdWithLogging(workshop, out var workshopId) ||
            !objectManager.TryGetIdWithLogging(workshop.Owner, out var sellerId) ||
            !objectManager.TryGetIdWithLogging(Hero.MainHero, out var buyerId) ||
            !objectManager.TryGetIdWithLogging(workshop.WorkshopType, out var typeId))
        {
            request.Complete(false);
            return;
        }

        pendingPurchaseId = Guid.NewGuid().ToString("N");
        completePurchase = request.Complete;
        network.SendAll(new ChangeWorkshopOwner(workshopId, sellerId, buyerId, typeId, 0,
            request.Cost, isPurchase: true, purchaseId: pendingPurchaseId));
    }

    private void Handle_WorkshopPurchaseResult(MessagePayload<WorkshopPurchaseResult> obj)
    {
        GameThread.RunSafe(() =>
        {
            if (pendingPurchaseId == null || pendingPurchaseId != obj.What.PurchaseId) return;

            var complete = completePurchase;
            pendingPurchaseId = null;
            completePurchase = null;
            complete(obj.What.Purchased);
        }, context: nameof(ChangeOwnerOfWorkshopHandler));
    }

    private void Handle_ChangeWorkshopOwner(MessagePayload<ChangeWorkshopOwner> obj)
    {
        var data = obj.What;

        GameThread.RunSafe(() =>
        {
            if (data.IsPurchase)
            {
                bool purchased = false;
                try
                {
                    purchased = TryPurchaseWorkshop(data, obj.Who);
                }
                finally
                {
                    if (data.PurchaseId != null && obj.Who is NetPeer peer)
                        network.Send(peer, new WorkshopPurchaseResult(data.PurchaseId, purchased));
                }
                return;
            }

            if (!objectManager.TryGetObjectWithLogging<Workshop>(data.WorkshopId, out var workshop)) return;
            if (!objectManager.TryGetObjectWithLogging<Hero>(data.NewOwnerId, out var newOwner)) return;
            if (!objectManager.TryGetObjectWithLogging<WorkshopType>(data.WorkshopTypeId, out var workshopType)) return;

            var currentOwner = workshop.Owner;
            if (currentOwner == newOwner)
            {
                SendWorkshopRefresh(workshop.Owner);
                return;
            }

            if (!objectManager.TryGetIdWithLogging(currentOwner, out var currentOwnerId) || currentOwnerId != data.ExpectedOwnerId)
            {
                Logger.Debug(
                    "Rejected workshop owner change because owner changed before apply. WorkshopId={WorkshopId}, ExpectedOwnerId={ExpectedOwnerId}, CurrentOwnerId={CurrentOwnerId}, NewOwnerId={NewOwnerId}",
                    data.WorkshopId,
                    data.ExpectedOwnerId,
                    currentOwnerId,
                    data.NewOwnerId);
                SendWorkshopRefresh(currentOwner);
                SendWorkshopRefresh(newOwner);
                return;
            }

            ChangeOwnerOfWorkshopActionPatches.ApplyInternalOverride(workshop, newOwner, workshopType, data.Capital, data.Cost);
        }, context: nameof(ChangeOwnerOfWorkshopHandler));
    }

    private bool TryPurchaseWorkshop(ChangeWorkshopOwner data, object sender)
    {
        if (!objectManager.TryGetObjectWithLogging<Workshop>(data.WorkshopId, out var workshop) ||
            !playerManager.TryGetSenderHero(sender, out var buyer) ||
            !objectManager.TryGetIdWithLogging(buyer, out var buyerId) || buyerId != data.NewOwnerId ||
            buyer.CurrentSettlement != workshop.Settlement || !management.CanBuy(buyer)) return false;

        var seller = workshop.Owner;
        if (seller == buyer || seller.IsPlayerHero() ||
            !objectManager.TryGetIdWithLogging(seller, out var sellerId) || sellerId != data.ExpectedOwnerId ||
            !objectManager.TryGetIdWithLogging(workshop.WorkshopType, out var typeId) || typeId != data.WorkshopTypeId)
            return false;

        var owner = buyer.Clan.Leader;
        var model = Campaign.Current.Models.WorkshopModel;
        int cost = model.GetCostForPlayer(workshop);
        if (owner.OwnedWorkshops.Count >= model.GetMaxWorkshopCountForClanTier(buyer.Clan.Tier) ||
            buyer.Gold < cost || data.Cost != cost) return false;

        workshop.ChangeOwnerOfWorkshop(owner, workshop.WorkshopType, model.InitialCapital);
        GiveGoldAction.ApplyBetweenCharacters(buyer, seller, cost, false);
        if (buyer != owner) management.AssignPurchased(buyer, workshop);
        CampaignEventDispatcher.Instance.OnWorkshopOwnerChanged(workshop, seller);
        return true;
    }

    private void SendWorkshopRefresh(Hero owner)
    {
        if (owner.Clan == null) return;
        messageBroker.Publish(this, new ClanManagementChanged(owner.Clan, ClanManagementRefresh.Income));
    }
}
