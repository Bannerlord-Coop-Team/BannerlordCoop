using Coop.Api.Messaging;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;

namespace GameInterface.Services.SiegeEvents.Messages;

/// <summary>
/// Requests an assault on the walls or on the besieging army.
/// </summary>
public readonly struct AssaultSiegeAttempted : IEvent
{
    public readonly MobileParty Party;
    public readonly Settlement Settlement;
    public readonly bool AttackCamp;

    public AssaultSiegeAttempted(MobileParty party, Settlement settlement, bool attackCamp = false)
    {
        Party = party;
        Settlement = settlement;
        AttackCamp = attackCamp;
    }
}
