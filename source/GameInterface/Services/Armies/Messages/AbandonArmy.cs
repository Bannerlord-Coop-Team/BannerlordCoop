using Common.Messaging;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.Armies.Messages;

/// <summary>
/// Event for when an army is abandoned
/// </summary>
public readonly struct AbandonArmy : IEvent
{
    public readonly Army Army;
    public readonly MobileParty MobileParty;
    public readonly MobileParty ClientMobileParty;

    public AbandonArmy(Army army, MobileParty mobileParty, MobileParty clientMobileParty)
    {
        Army = army;
        MobileParty = mobileParty;
        ClientMobileParty = clientMobileParty;
    }
}
