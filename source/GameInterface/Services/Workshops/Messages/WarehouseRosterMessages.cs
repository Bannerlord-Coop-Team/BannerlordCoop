using Coop.Api.Messaging;
using GameInterface.Services.Inventory.Data;
using ProtoBuf;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Workshops;
using TaleWorlds.Core;

namespace GameInterface.Services.Workshops.Messages;

public readonly struct WorkshopOwnerChanged : IEvent
{
    public readonly Workshop Workshop;
    public readonly Hero OldOwner;

    public WorkshopOwnerChanged(Workshop workshop, Hero oldOwner)
    {
        Workshop = workshop;
        OldOwner = oldOwner;
    }
}

public readonly struct OutputProducedToWarehouse : IEvent
{
    public readonly Workshop Workshop;
    public readonly EquipmentElement OutputItem;

    public OutputProducedToWarehouse(Workshop workshop, EquipmentElement outputItem)
    {
        Workshop = workshop;
        OutputItem = outputItem;
    }
}

public readonly struct InputConsumedFromWarehouse : IEvent
{
    public readonly Workshop Workshop;
    public readonly ItemCategory ProductionInput;
    public readonly int InputCount;

    public InputConsumedFromWarehouse(Workshop workshop, ItemCategory productionInput, int inputCount)
    {
        Workshop = workshop;
        ProductionInput = productionInput;
        InputCount = inputCount;
    }
}

[ProtoContract(SkipConstructor = true)]
internal readonly struct ChangeWorkshopOwner : ICommand
{
    [ProtoMember(1)]
    public readonly string WorkshopId;

    [ProtoMember(2)]
    public readonly string OldOwnerId;

    public ChangeWorkshopOwner(string workshopId, string oldOwnerId)
    {
        WorkshopId = workshopId;
        OldOwnerId = oldOwnerId;
    }
}

[ProtoContract(SkipConstructor = true)]
public readonly struct WarehouseStockChanged : ICommand
{
    [ProtoMember(1)]
    public readonly string OwnerId;

    [ProtoMember(2)]
    public readonly string SettlementId;

    [ProtoMember(3)]
    public readonly EquipmentElement Element;

    [ProtoMember(4)]
    public readonly int Amount;

    public WarehouseStockChanged(string ownerId, string settlementId, EquipmentElement element, int amount)
    {
        OwnerId = ownerId;
        SettlementId = settlementId;
        Element = element;
        Amount = amount;
    }
}

[ProtoContract(SkipConstructor = true)]
public readonly struct ManageWarehouseRoster : ICommand
{
    [ProtoMember(1)]
    public readonly string SettlementId;

    [ProtoMember(2)]
    public readonly ItemRosterElement[] NewWarehouseRosterData;

    [ProtoMember(3)]
    public readonly string OwnerId;

    public ManageWarehouseRoster(string ownerId, string settlementId, ItemRosterElement[] newWarehouseRosterData)
    {
        OwnerId = ownerId;
        SettlementId = settlementId;
        NewWarehouseRosterData = newWarehouseRosterData;
    }
}

[ProtoContract(SkipConstructor = true)]
public readonly struct TransferWarehouseRoster : ICommand
{
    [ProtoMember(1)]
    public readonly string OldOwnerId;

    [ProtoMember(2)]
    public readonly string NewOwnerId;

    [ProtoMember(3)]
    public readonly string SettlementId;

    [ProtoMember(4)]
    public readonly ItemRosterElementData[] WarehouseRoster;

    public TransferWarehouseRoster(string oldOwnerId, string newOwnerId, string settlementId, ItemRosterElementData[] warehouseRoster)
    {
        OldOwnerId = oldOwnerId;
        NewOwnerId = newOwnerId;
        SettlementId = settlementId;
        WarehouseRoster = warehouseRoster;
    }
}
