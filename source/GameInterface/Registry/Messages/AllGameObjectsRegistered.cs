using Coop.Api.Messaging;

namespace GameInterface.Registry.Messages;

public readonly struct AllGameObjectsRegistered : IEvent
{
    // Null when no campaign is loaded or the publisher doesn't know it.
    public string CampaignId { get; }

    public AllGameObjectsRegistered(string campaignId)
    {
        CampaignId = campaignId;
    }
}
