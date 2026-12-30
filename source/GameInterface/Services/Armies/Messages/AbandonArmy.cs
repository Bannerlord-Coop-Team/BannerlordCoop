using Coop.Api.Messaging;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.Armies.Messages;

/// <summary>
/// Event for when a client requests its army to be abandoned 
/// </summary>
public readonly struct AbandonArmy : IEvent
{
    public readonly Army Army;
    public readonly MobileParty MobileParty;

    public AbandonArmy(Army army, MobileParty mobileParty)
    {
        Army = army;
        MobileParty = mobileParty;
    }
}
