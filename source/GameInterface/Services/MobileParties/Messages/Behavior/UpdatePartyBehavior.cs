using Coop.Api.Messaging;
using GameInterface.Services.MobileParties.Data;
using GameInterface.Services.MobileParties.Handlers;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MobileParties.Messages.Behavior;

/// <summary>
/// Updates <see cref="MobilePartyAi"/> behavior on the campaign map.
/// </summary>
/// <seealso cref="MobilePartyBehaviorHandler"/>
public struct UpdatePartyBehavior : ICommand
{
    public PartyBehaviorUpdateData BehaviorUpdateData;
    public bool AlreadyOnGameThread;

    public UpdatePartyBehavior(ref PartyBehaviorUpdateData behaviorUpdateData, bool alreadyOnGameThread = false)
    {
        BehaviorUpdateData = behaviorUpdateData;
        AlreadyOnGameThread = alreadyOnGameThread;
    }
}

/// <summary>
/// Notifies that PartyBehavior was updated
/// </summary>
/// <seealso cref="MobilePartyBehaviorHandler"/>
public struct PartyBehaviorUpdated : IEvent
{
    public PartyBehaviorUpdateData BehaviorUpdateData { get; }
    public PartyBehaviorUpdated(ref PartyBehaviorUpdateData behaviorUpdateData)
    {
        BehaviorUpdateData = behaviorUpdateData;
    }
}
