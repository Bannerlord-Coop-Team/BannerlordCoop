using Coop.Api.Messaging;
using TaleWorlds.CampaignSystem.MapEvents;

namespace GameInterface.Services.Villages.Messages;

/// <summary>Published on the client when Continue is clicked on an undefended village force action.</summary>
public readonly struct ForceActionConclusionAttempted : IEvent
{
    public readonly MapEvent MapEvent;

    public ForceActionConclusionAttempted(MapEvent mapEvent)
    {
        MapEvent = mapEvent;
    }
}
