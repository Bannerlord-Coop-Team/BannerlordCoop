using Coop.Api.Messaging;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;

namespace GameInterface.Services.SiegeEvents.Messages;

/// <summary>
/// Requests an assault on the besieging army.
/// </summary>
public readonly struct CampAssaultAttempted : IEvent
{
    public readonly MobileParty Party;
    public readonly Settlement Settlement;

    public CampAssaultAttempted(MobileParty party, Settlement settlement)
    {
        Party = party;
        Settlement = settlement;
    }
}
