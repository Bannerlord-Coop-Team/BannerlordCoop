using Coop.Api.Messaging;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements.Workshops;

namespace GameInterface.Services.Actions.Messages;

internal readonly struct WorkshopPurchaseConfirmed : IEvent
{
    internal readonly Workshop Workshop;
    internal readonly int Cost;
    internal readonly Action<bool> Complete;

    internal WorkshopPurchaseConfirmed(Workshop workshop, int cost, Action<bool> complete)
    {
        Workshop = workshop;
        Cost = cost;
        Complete = complete;
    }
}

public readonly struct WorkshopOwnerChanged : IEvent
{
    public readonly Workshop Workshop;
    public readonly Hero ExpectedOwner;
    public readonly Hero NewOwner;
    public readonly WorkshopType WorkshopType;
    public readonly int Capital;
    public readonly int Cost;
    public readonly bool IsPurchase;

    public WorkshopOwnerChanged(Workshop workshop, Hero expectedOwner, Hero newOwner, WorkshopType workshopType, int capital, int cost,
        bool isPurchase = false)
    {
        Workshop = workshop;
        ExpectedOwner = expectedOwner;
        NewOwner = newOwner;
        WorkshopType = workshopType;
        Capital = capital;
        Cost = cost;
        IsPurchase = isPurchase;
    }
}
