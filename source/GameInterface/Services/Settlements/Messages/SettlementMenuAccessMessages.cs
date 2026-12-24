using Coop.Api.Messaging;
using ProtoBuf;
using TaleWorlds.Core;

namespace GameInterface.Services.Settlements.Messages;

[ProtoContract(SkipConstructor = true)]
public readonly struct SettlementMenuUse
{
    [ProtoMember(1)]
    public readonly string SettlementId;

    [ProtoMember(2)]
    public readonly string MenuId;

    [ProtoMember(3)]
    public readonly string HeroId;

    [ProtoMember(4)]
    public readonly string WarehouseOwnerId;

    public SettlementMenuUse(string settlementId, string menuId, string heroId, string warehouseOwnerId = null)
    {
        SettlementId = settlementId;
        MenuId = menuId;
        HeroId = heroId;
        WarehouseOwnerId = warehouseOwnerId;
    }
}

[ProtoContract(SkipConstructor = true)]
public readonly struct RequestSettlementMenuAccess : ICommand
{
    [ProtoMember(1)]
    public readonly string SettlementId;

    [ProtoMember(2)]
    public readonly string MenuId;

    [ProtoMember(3)]
    public readonly bool Open;

    public RequestSettlementMenuAccess(string settlementId, string menuId, bool open)
    {
        SettlementId = settlementId;
        MenuId = menuId;
        Open = open;
    }
}

[ProtoContract(SkipConstructor = true)]
public readonly struct NetworkSettlementMenuAccess : IEvent
{
    [ProtoMember(1)]
    public readonly string SettlementId;

    [ProtoMember(2)]
    public readonly string MenuId;

    [ProtoMember(3)]
    public readonly bool Granted;

    [ProtoMember(4)]
    public readonly string WarehouseToken;

    [ProtoMember(5)]
    public readonly ItemRosterElement[] WarehouseStock;

    public NetworkSettlementMenuAccess(string settlementId, string menuId, bool granted,
        string warehouseToken = null, ItemRosterElement[] warehouseStock = null)
    {
        SettlementId = settlementId;
        MenuId = menuId;
        Granted = granted;
        WarehouseToken = warehouseToken;
        WarehouseStock = warehouseStock;
    }
}

[ProtoContract(SkipConstructor = true)]
public readonly struct NetworkSettlementMenusChanged : IEvent
{
    [ProtoMember(1)]
    public readonly SettlementMenuUse[] Menus;

    public NetworkSettlementMenusChanged(SettlementMenuUse[] menus)
    {
        Menus = menus;
    }
}
