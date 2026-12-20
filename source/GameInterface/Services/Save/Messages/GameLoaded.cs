using Coop.Api.Messaging;

namespace GameInterface.Services.Heroes.Messages;

public record GameLoaded : IEvent
{
    public string SaveName { get; }
    // The loaded campaign's UniqueGameId; null when the publisher doesn't know it.
    public string CampaignId { get; }

    public GameLoaded(string saveName, string campaignId = null)
    {
        SaveName = saveName;
        CampaignId = campaignId;
    }
}
