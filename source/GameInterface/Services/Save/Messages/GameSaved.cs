using Coop.Api.Messaging;

namespace GameInterface.Services.Heroes.Messages;

public record GameSaved : IEvent
{
    public string SaveName { get; }
    public string CampaignId { get; }

    public GameSaved(string saveName, string campaignId = null)
    {
        SaveName = saveName;
        CampaignId = campaignId;
    }
}
