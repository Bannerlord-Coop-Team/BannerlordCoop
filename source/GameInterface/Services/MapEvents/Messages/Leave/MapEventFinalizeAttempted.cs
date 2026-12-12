using Common.Messaging;
using TaleWorlds.CampaignSystem.MapEvents;

namespace GameInterface.Services.MapEvents.Messages.Leave;

public readonly struct MapEventFinalizeAttempted : IEvent
{
    public readonly MapEvent MapEvent;

    public readonly bool OnlyIfSideEmpty;

    public MapEventFinalizeAttempted(MapEvent mapEvent, bool onlyIfSideEmpty = false)
    {
        MapEvent = mapEvent;
        OnlyIfSideEmpty = onlyIfSideEmpty;
    }
}
