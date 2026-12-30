using Coop.Api.Messaging;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;

namespace GameInterface.Services.SiegeEvents.Messages;

/// <summary>
/// Requests an assault on the walls.
/// </summary>
public readonly struct AssaultSiegeAttempted : IEvent
{
    public readonly MobileParty Party;
    public readonly Settlement Settlement;

    public AssaultSiegeAttempted(MobileParty party, Settlement settlement)
    {
        Party = party;
        Settlement = settlement;
    }
}
