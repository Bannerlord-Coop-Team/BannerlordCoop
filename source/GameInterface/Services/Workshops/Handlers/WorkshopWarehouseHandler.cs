using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using Common.Util;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Workshops.Interfaces;
using GameInterface.Services.Workshops.Messages;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Workshops;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace GameInterface.Services.Workshops.Handlers;

internal class WorkshopWarehouseHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<WorkshopWarehouseHandler>();

    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;
    private readonly INetwork network;
    private readonly IPlayerManager playerManager;
    private readonly ISessionWorkshopPlayerDataInterface sessionWorkshopPlayerDataInterface;
    private readonly IWorkshopsCampaignBehaviorInterface workshopsCampaignBehaviorInterface;

    public WorkshopWarehouseHandler(
        IMessageBroker messageBroker,
        IObjectManager objectManager,
        INetwork network,
        IPlayerManager playerManager,
        ISessionWorkshopPlayerDataInterface sessionWorkshopPlayerDataInterface,
        IWorkshopsCampaignBehaviorInterface workshopsCampaignBehaviorInterface)
    {
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;
        this.network = network;
        this.playerManager = playerManager;
        this.sessionWorkshopPlayerDataInterface = sessionWorkshopPlayerDataInterface;
        this.workshopsCampaignBehaviorInterface = workshopsCampaignBehaviorInterface;
        messageBroker.Subscribe<WorkshopOwnerChanged>(Handle_WorkshopOwnerChanged);
        messageBroker.Subscribe<ChangeWorkshopOwner>(Handle_ChangeWorkshopOwner);
        messageBroker.Subscribe<OutputProducedToWarehouse>(Handle_OutputProducedToWarehouse);
        messageBroker.Subscribe<InputConsumedFromWarehouse>(Handle_InputConsumedFromWarehouse);
        messageBroker.Subscribe<WarehouseStockChanged>(Handle_WarehouseStockChanged);
        messageBroker.Subscribe<ManageWarehouseRoster>(Handle_ManageWarehouseRoster);
        messageBroker.Subscribe<TransferWarehouseRoster>(Handle_TransferWarehouseRoster);

        messageBroker.Subscribe<TownWorkshopRun>(Handle_TownWorkshopRun);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<WorkshopOwnerChanged>(Handle_WorkshopOwnerChanged);
        messageBroker.Unsubscribe<ChangeWorkshopOwner>(Handle_ChangeWorkshopOwner);
        messageBroker.Unsubscribe<OutputProducedToWarehouse>(Handle_OutputProducedToWarehouse);
        messageBroker.Unsubscribe<InputConsumedFromWarehouse>(Handle_InputConsumedFromWarehouse);
        messageBroker.Unsubscribe<WarehouseStockChanged>(Handle_WarehouseStockChanged);
        messageBroker.Unsubscribe<ManageWarehouseRoster>(Handle_ManageWarehouseRoster);
        messageBroker.Unsubscribe<TransferWarehouseRoster>(Handle_TransferWarehouseRoster);

        messageBroker.Unsubscribe<TownWorkshopRun>(Handle_TownWorkshopRun);
    }

    private void Handle_WorkshopOwnerChanged(MessagePayload<WorkshopOwnerChanged> obj)
    {
        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetIdWithLogging(obj.What.Workshop, out var workshopId)) return;
            if (!objectManager.TryGetIdWithLogging(obj.What.OldOwner, out var oldOwnerId)) return;
            if (!objectManager.TryGetIdWithLogging(obj.What.Workshop.Owner, out var ownerId)) return;
            if (!objectManager.TryGetIdWithLogging(obj.What.Workshop.Settlement, out var settlementId)) return;

            WorkshopsCampaignBehavior workshopsBehavior = GetWorkshopsBehavior();
            Workshop workshop = obj.What.Workshop;
            Hero owner = workshop.Owner;
            Hero oldOwner = obj.What.OldOwner;

            if (owner.IsPlayerHero())
            {
                sessionWorkshopPlayerDataInterface.AddNewWarehouseDataIfNeeded(ownerId, settlementId);
                if (workshopsBehavior.GetDataOfWorkshop(workshop) == null)
                {
                    workshopsBehavior.AddNewWorkshopData(workshop);
                }
            }
            else if (oldOwner.IsPlayerHero())
            {
                if (oldOwner.OwnedWorkshops.All((Workshop x) => x.Settlement != workshop.Settlement))
                {
                    if (oldOwner.CurrentSettlement != null && oldOwner.CurrentSettlement == workshop.Settlement)
                    {
                        foreach (ItemRosterElement itemRosterElement in sessionWorkshopPlayerDataInterface.GetWarehouseRoster(oldOwnerId, settlementId))
                        {
                            oldOwner.PartyBelongedTo.ItemRoster.AddToCounts(itemRosterElement.EquipmentElement, itemRosterElement.Amount);
                        }
                        sessionWorkshopPlayerDataInterface.RemoveWarehouseData(oldOwnerId, settlementId);
                    }
                    sessionWorkshopPlayerDataInterface.RemoveWarehouseData(oldOwnerId, settlementId);
                }
                workshopsBehavior.RemoveWorkshopData(workshop);
            }

            network.SendAll(new ChangeWorkshopOwner(workshopId, oldOwnerId));
        }, context: nameof(WorkshopWarehouseHandler));
    }

    private void Handle_ChangeWorkshopOwner(MessagePayload<ChangeWorkshopOwner> obj)
    {
        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObjectWithLogging<Workshop>(obj.What.WorkshopId, out var workshop)) return;
            if (!objectManager.TryGetObjectWithLogging<Hero>(obj.What.OldOwnerId, out var oldOwner)) return;

            WorkshopsCampaignBehavior workshopsBehavior = GetWorkshopsBehavior();
            Hero owner = workshop.Owner;

            // Only update roster for target client. Warehouse data is client specific
            if (owner == Hero.MainHero)
            {
                using (new AllowedThread())
                {
                    workshopsBehavior.EnsureBehaviorDataSize();
                    if (workshopsBehavior.GetDataOfWorkshop(workshop) == null)
                    {
                        workshopsBehavior.AddNewWorkshopData(workshop);
                    }
                    workshopsBehavior.AddNewWarehouseDataIfNeeded(workshop.Settlement);
                }
                return;
            }
            if (oldOwner == Hero.MainHero && !owner.IsPlayerHero())
            {
                if (oldOwner.OwnedWorkshops.All((Workshop x) => x.Settlement != workshop.Settlement))
                {
                    if (oldOwner.CurrentSettlement != null && oldOwner.CurrentSettlement == workshop.Settlement)
                    {
                        workshopsBehavior.RemoveWarehouseData(oldOwner.CurrentSettlement);
                    }
                    workshopsBehavior.RemoveWarehouseData(workshop.Settlement);
                }
            }
        }, context: nameof(WorkshopWarehouseHandler));
    }

    private void Handle_OutputProducedToWarehouse(MessagePayload<OutputProducedToWarehouse> obj)
    {
        if (ModInformation.IsClient) return;
        GameThread.RunSafe(() =>
        {
            if (!TryResolveWarehouseKey(obj.What.Workshop, out var ownerId, out var settlementId)) return;
            sessionWorkshopPlayerDataInterface.AddToWarehouse(ownerId, settlementId, obj.What.OutputItem);
            SendStockChange(ownerId, settlementId, obj.What.OutputItem, 1);
        }, context: nameof(WorkshopWarehouseHandler));
    }

    private void Handle_InputConsumedFromWarehouse(MessagePayload<InputConsumedFromWarehouse> obj)
    {
        if (ModInformation.IsClient) return;
        GameThread.RunSafe(() =>
        {
            if (!TryResolveWarehouseKey(obj.What.Workshop, out var ownerId, out var settlementId)) return;

            int remaining = obj.What.InputCount;
            foreach (var entry in sessionWorkshopPlayerDataInterface.GetWarehouseRoster(ownerId, settlementId))
            {
                if (remaining == 0) break;
                var element = entry.EquipmentElement;
                if (entry.Amount <= 0 || element.Item.ItemCategory != obj.What.ProductionInput) continue;

                int consumed = MathF.Min(remaining, entry.Amount);
                sessionWorkshopPlayerDataInterface.RemoveFromWarehouse(ownerId, settlementId, element, consumed);
                SendStockChange(ownerId, settlementId, element, -consumed);
                CampaignEventDispatcher.Instance.OnItemConsumed(element.Item, obj.What.Workshop.Settlement, consumed);
                remaining -= consumed;
            }
        }, context: nameof(WorkshopWarehouseHandler));
    }

    private bool TryResolveWarehouseKey(Workshop workshop, out string ownerId, out string settlementId)
    {
        ownerId = settlementId = null;
        return workshop.Owner.IsPlayerHero() &&
            objectManager.TryGetIdWithLogging(workshop.Owner, out ownerId) &&
            objectManager.TryGetIdWithLogging(workshop.Settlement, out settlementId);
    }

    private void SendStockChange(string ownerId, string settlementId, EquipmentElement element, int amount)
    {
        if (playerManager.TryGetPlayerByHeroId(ownerId, out var player) &&
            playerManager.TryGetPeer(player.ControllerId, out var peer))
            network.Send(peer, new WarehouseStockChanged(ownerId, settlementId, element, amount));
    }

    private void Handle_WarehouseStockChanged(MessagePayload<WarehouseStockChanged> obj)
    {
        if (ModInformation.IsServer) return;
        GameThread.RunSafe(() =>
        {
            var roster = GetLocalOwnerRoster(obj.What.OwnerId, obj.What.SettlementId);
            if (roster == null) return;

            using (new AllowedThread())
                roster.AddToCounts(obj.What.Element, obj.What.Amount);
        }, context: nameof(WorkshopWarehouseHandler));
    }

    private void Handle_ManageWarehouseRoster(MessagePayload<ManageWarehouseRoster> obj)
    {
        if (ModInformation.IsServer) return;
        GameThread.RunSafe(() =>
        {
            var roster = GetLocalOwnerRoster(obj.What.OwnerId, obj.What.SettlementId);
            if (roster == null) return;

            using (new AllowedThread())
            {
                roster.Clear();
                if (obj.What.NewWarehouseRosterData != null) roster.Add(obj.What.NewWarehouseRosterData);
            }
        }, context: nameof(WorkshopWarehouseHandler));
    }

    private ItemRoster GetLocalOwnerRoster(string ownerId, string settlementId)
    {
        if (!objectManager.TryGetId(Hero.MainHero, out var localHeroId) || ownerId != localHeroId ||
            !objectManager.TryGetObjectWithLogging<Settlement>(settlementId, out var settlement)) return null;

        return GetWorkshopsBehavior().GetWarehouseRoster(settlement);
    }

    private void Handle_TransferWarehouseRoster(MessagePayload<TransferWarehouseRoster> obj)
    {
        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObjectWithLogging<Hero>(obj.What.OldOwnerId, out var oldOwner)) return;
            if (!objectManager.TryGetObjectWithLogging<Hero>(obj.What.NewOwnerId, out var newOwner)) return;
            if (!objectManager.TryGetObjectWithLogging<Settlement>(obj.What.SettlementId, out var settlement)) return;

            if (oldOwner != Hero.MainHero && newOwner != Hero.MainHero) return;

            var transferedElements = obj.What.WarehouseRoster?.Select(sessionWorkshopPlayerDataInterface.GetItemRosterElementFromData)
                .Where(item => item.EquipmentElement.Item != null).ToArray() ?? Array.Empty<ItemRosterElement>();

            using (new AllowedThread())
            {
                var behavior = GetWorkshopsBehavior();
                if (oldOwner == Hero.MainHero)
                {
                    behavior.RemoveWarehouseData(settlement);
                }
                else if (newOwner == Hero.MainHero)
                {
                    behavior.EnsureBehaviorDataSize();
                    behavior.AddNewWarehouseDataIfNeeded(settlement);
                    var localRoster = behavior.GetWarehouseRoster(settlement);
                    localRoster.Clear();
                    localRoster.Add(transferedElements);
                }
            }
        }, context: nameof(WorkshopWarehouseHandler));
    }

    private void Handle_TownWorkshopRun(MessagePayload<TownWorkshopRun> obj)
    {
        GameThread.RunSafe(() =>
        {
            workshopsCampaignBehaviorInterface.RunTownWorkshop(obj.What.Town, obj.What.Workshop);
        });
    }

    private WorkshopsCampaignBehavior GetWorkshopsBehavior()
    {
        return Campaign.Current.GetCampaignBehavior<WorkshopsCampaignBehavior>();
    }
}
