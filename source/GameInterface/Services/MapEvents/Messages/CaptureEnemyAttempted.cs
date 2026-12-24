using Coop.Api.Messaging;
using TaleWorlds.CampaignSystem.MapEvents;

namespace GameInterface.Services.MapEvents.Messages;

/// <summary>Published on the client when "Capture the enemy." is clicked in the encounter menu.</summary>
public readonly struct CaptureEnemyAttempted : IEvent
{
    public readonly MapEvent MapEvent;

    public CaptureEnemyAttempted(MapEvent mapEvent)
    {
        MapEvent = mapEvent;
    }
}
