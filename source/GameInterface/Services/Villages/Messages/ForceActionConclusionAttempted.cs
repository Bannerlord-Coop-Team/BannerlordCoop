using Common.Messaging;
using TaleWorlds.CampaignSystem.MapEvents;

namespace GameInterface.Services.Villages.Messages;

public readonly struct ForceActionConclusionAttempted : IEvent
{
    public readonly MapEvent MapEvent;

    public ForceActionConclusionAttempted(MapEvent mapEvent)
    {
        MapEvent = mapEvent;
    }
}
